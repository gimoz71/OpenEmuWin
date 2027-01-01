using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

/// <summary>
/// Real-time physically-inspired screen-to-bezel reflection renderer for 4K PNG bezels.
/// Pre-computes a smoothed sub-pixel Euclidean distance field, continuous outward normals,
/// 45° mitered corner creases, and plastic luminance modulation at 768px width once per bezel load,
/// then updates a premultiplied additive (Pbgra32, A=0) reflection layer with bilinear sampling at ~30 Hz.
/// </summary>
public sealed class BezelReflectionEngine
{
    private const int SampleW = 64;
    private const int SampleH = 48;
    private const int SampleCount = SampleW * SampleH;

    public static int GetMapWidthForQuality(int quality) => quality switch
    {
        0 => 384,
        1 => 576,
        3 => 1024,
        _ => 768
    };

    private struct ActivePixel
    {
        public int DstOffset;
        // Pre-baked bilinear sample coordinates for near (inner bevel) and far (outer ambient) buffers
        public int N00, N10, N01, N11;
        public float Nw00, Nw10, Nw01, Nw11;
        public int F00, F10, F01, F11;
        public float Fw00, Fw10, Fw01, Fw11;
        public float BlendWide;
        public float Gain;
    }

    private int _mapW;
    private int _mapH;
    private WriteableBitmap? _reflectionBitmap;
    private byte[]? _pixelBuffer;
    private ActivePixel[] _activePixels = Array.Empty<ActivePixel>();

    // Reusable scratch buffers for zero-GC per-frame updates
    private readonly float[] _rawRgb = new float[SampleCount * 3];
    private readonly float[] _smoothRgb = new float[SampleCount * 3];
    private readonly float[] _blurTemp = new float[SampleCount * 3];
    private readonly float[] _blurNear = new float[SampleCount * 3];
    private readonly float[] _blurFar = new float[SampleCount * 3];
    private bool _hasSmoothedFrame;
    private int _frameDivider;

    public WriteableBitmap? ReflectionBitmap => _reflectionBitmap;
    public bool IsReady => _reflectionBitmap != null && _activePixels.Length > 0;

    /// <summary>
    /// Releases the current bezel reflection map and resets temporal smoothing.
    /// </summary>
    public void Reset()
    {
        _reflectionBitmap = null;
        _pixelBuffer = null;
        _activePixels = Array.Empty<ActivePixel>();
        _mapW = 0;
        _mapH = 0;
        _hasSmoothedFrame = false;
        _frameDivider = 0;
        Array.Clear(_smoothRgb, 0, _smoothRgb.Length);
    }

    /// <summary>
    /// Clears the visible reflection layer to transparent (used when intensity is 0%).
    /// </summary>
    public void ClearOutput()
    {
        if (_reflectionBitmap == null || _pixelBuffer == null) return;
        Array.Clear(_pixelBuffer, 0, _pixelBuffer.Length);
        _reflectionBitmap.WritePixels(new Int32Rect(0, 0, _mapW, _mapH), _pixelBuffer, _mapW * 4, 0);
    }

    /// <summary>
    /// Builds the smoothed Euclidean distance field, continuous outward normals, 45° mitered corner crease shading,
    /// and bezel luminance modulation from a loaded bezel PNG and its screen cutout rectangle.
    /// </summary>
    public bool PrepareForBezel(BitmapSource bezelSource, NormalizedRect screenRect, int quality = 2, double spread = 1.0)
    {
        Reset();
        if (bezelSource == null || bezelSource.PixelWidth < 16 || bezelSource.PixelHeight < 16)
            return false;

        double aspect = (double)bezelSource.PixelWidth / bezelSource.PixelHeight;
        int w = GetMapWidthForQuality(quality);
        int h = Math.Clamp((int)Math.Round(w / aspect), 180, w);

        // Downsample bezel PNG once to w x h in Bgra32 to inspect exact alpha contour & plastic luminance
        double scaleX = (double)w / bezelSource.PixelWidth;
        double scaleY = (double)h / bezelSource.PixelHeight;
        var scaled = new TransformedBitmap(bezelSource, new ScaleTransform(scaleX, scaleY));
        var bgra = scaled.Format == PixelFormats.Bgra32
            ? (BitmapSource)scaled
            : new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);

        int actualW = bgra.PixelWidth;
        int actualH = bgra.PixelHeight;
        if (actualW < 16 || actualH < 16) return false;

        byte[] bezelPixels = new byte[actualW * actualH * 4];
        bgra.CopyPixels(bezelPixels, actualW * 4, 0);

        // Screen cutout bounding box in map coordinates
        int rectX0 = Math.Clamp((int)Math.Floor(screenRect.X * actualW), 0, actualW - 1);
        int rectY0 = Math.Clamp((int)Math.Floor(screenRect.Y * actualH), 0, actualH - 1);
        int rectX1 = Math.Clamp((int)Math.Ceiling((screenRect.X + screenRect.Width) * actualW), rectX0 + 1, actualW);
        int rectY1 = Math.Clamp((int)Math.Ceiling((screenRect.Y + screenRect.Height) * actualH), rectY0 + 1, actualH);

        int rectW = Math.Max(4, rectX1 - rectX0);
        int rectH = Math.Max(4, rectY1 - rectY0);

        int padX = Math.Max(6, rectW / 18);
        int padY = Math.Max(6, rectH / 18);
        int searchX0 = Math.Max(0, rectX0 - padX);
        int searchY0 = Math.Max(0, rectY0 - padY);
        int searchX1 = Math.Min(actualW, rectX1 + padX);
        int searchY1 = Math.Min(actualH, rectY1 + padY);

        int total = actualW * actualH;
        bool[] isHole = new bool[total];
        int holePixels = 0;

        for (int y = searchY0; y < searchY1; y++)
        {
            int row = y * actualW;
            for (int x = searchX0; x < searchX1; x++)
            {
                byte a = bezelPixels[(row + x) * 4 + 3];
                if (a < 145)
                {
                    isHole[row + x] = true;
                    holePixels++;
                }
            }
        }

        // Fallback for bezels with semi-opaque inner screen film (e.g. Vectrex)
        if (holePixels < (rectW * rectH) / 5)
        {
            Array.Clear(isHole, 0, total);
            for (int y = rectY0; y < rectY1; y++)
            {
                int row = y * actualW;
                for (int x = rectX0; x < rectX1; x++)
                    isHole[row + x] = true;
            }
        }

        // Measure actual hole bounds (for accurate UV mapping back into the screen)
        int holeMinX = actualW, holeMinY = actualH, holeMaxX = 0, holeMaxY = 0;
        for (int y = 0; y < actualH; y++)
        {
            int row = y * actualW;
            for (int x = 0; x < actualW; x++)
            {
                if (!isHole[row + x]) continue;
                if (x < holeMinX) holeMinX = x;
                if (x > holeMaxX) holeMaxX = x;
                if (y < holeMinY) holeMinY = y;
                if (y > holeMaxY) holeMaxY = y;
            }
        }

        if (holeMaxX <= holeMinX + 4 || holeMaxY <= holeMinY + 4)
            return false;

        float holeW = Math.Max(4f, holeMaxX - holeMinX);
        float holeH = Math.Max(4f, holeMaxY - holeMinY);
        float minDim = Math.Min(holeW, holeH);

        // Two-pass Dead Reckoning Euclidean distance transform
        int[] nearX = new int[total];
        int[] nearY = new int[total];
        float[] distSq = new float[total];
        const float Inf = 1e9f;

        for (int y = 0; y < actualH; y++)
        {
            int row = y * actualW;
            for (int x = 0; x < actualW; x++)
            {
                int idx = row + x;
                if (isHole[idx])
                {
                    nearX[idx] = x;
                    nearY[idx] = y;
                    distSq[idx] = 0f;
                }
                else
                {
                    nearX[idx] = -1;
                    nearY[idx] = -1;
                    distSq[idx] = Inf;
                }
            }
        }

        static void Relax(int x, int y, int idx, int nIdx, int[] nearX, int[] nearY, float[] distSq)
        {
            int nx = nearX[nIdx];
            if (nx < 0) return;
            int ny = nearY[nIdx];
            float dx = x - nx;
            float dy = y - ny;
            float d2 = dx * dx + dy * dy;
            if (d2 < distSq[idx])
            {
                distSq[idx] = d2;
                nearX[idx] = nx;
                nearY[idx] = ny;
            }
        }

        for (int y = 0; y < actualH; y++)
        {
            int row = y * actualW;
            for (int x = 0; x < actualW; x++)
            {
                int idx = row + x;
                if (distSq[idx] == 0f) continue;
                if (x > 0) Relax(x, y, idx, idx - 1, nearX, nearY, distSq);
                if (y > 0)
                {
                    int up = idx - actualW;
                    Relax(x, y, idx, up, nearX, nearY, distSq);
                    if (x > 0) Relax(x, y, idx, up - 1, nearX, nearY, distSq);
                    if (x < actualW - 1) Relax(x, y, idx, up + 1, nearX, nearY, distSq);
                }
            }
        }

        for (int y = actualH - 1; y >= 0; y--)
        {
            int row = y * actualW;
            for (int x = actualW - 1; x >= 0; x--)
            {
                int idx = row + x;
                if (distSq[idx] == 0f) continue;
                if (x < actualW - 1) Relax(x, y, idx, idx + 1, nearX, nearY, distSq);
                if (y < actualH - 1)
                {
                    int dn = idx + actualW;
                    Relax(x, y, idx, dn, nearX, nearY, distSq);
                    if (x > 0) Relax(x, y, idx, dn - 1, nearX, nearY, distSq);
                    if (x < actualW - 1) Relax(x, y, idx, dn + 1, nearX, nearY, distSq);
                }
            }
        }

        // Convert to scalar distance field and apply a smooth separable Gaussian blur (radius 3)
        // to completely eliminate 1-pixel stair-stepping along gently curved CRT edges.
        float[] distRaw = new float[total];
        float[] distTmp = new float[total];
        float[] distSmooth = new float[total];
        for (int i = 0; i < total; i++)
            distRaw[i] = distSq[i] >= Inf * 0.5f ? 256f : MathF.Sqrt(distSq[i]);

        int distBlurRadius = actualW >= 900 ? 4 : (actualW >= 640 ? 3 : 2);
        BlurScalarField(distRaw, distTmp, distSmooth, actualW, actualH, radius: distBlurRadius);

        // Reflection geometry zones relative to screen size and user spread factor (0.50..1.50)
        float spreadScale = (float)Math.Clamp(spread, 0.50, 1.50);
        float resScale = actualW / 768f;
        float bevelWidth = Math.Clamp(minDim * 0.088f * spreadScale, 8f * resScale, 76f * resScale);
        float maxRadius = Math.Clamp(minDim * 0.25f * spreadScale, 20f * resScale, 200f * resScale);

        var activeList = new System.Collections.Generic.List<ActivePixel>(total / 5);

        for (int y = 1; y < actualH - 1; y++)
        {
            int row = y * actualW;
            for (int x = 1; x < actualW - 1; x++)
            {
                int idx = row + x;
                if (isHole[idx]) continue;

                float d = distSmooth[idx];
                if (d <= 0.25f || d > maxRadius) continue;

                int pOff = idx * 4;
                byte aByte = bezelPixels[pOff + 3];
                if (aByte < 30) continue;

                // Continuous, stair-step-free outward normal from the gradient of the smoothed distance field
                float gx = distSmooth[idx + 1] - distSmooth[idx - 1];
                float gy = distSmooth[idx + actualW] - distSmooth[idx - actualW];
                float gLen = MathF.Sqrt(gx * gx + gy * gy);
                float dirX, dirY;
                if (gLen > 0.001f)
                {
                    dirX = gx / gLen;
                    dirY = gy / gLen;
                }
                else
                {
                    float fdx = x - nearX[idx];
                    float fdy = y - nearY[idx];
                    float fl = MathF.Sqrt(fdx * fdx + fdy * fdy);
                    dirX = fl > 0.001f ? fdx / fl : 0f;
                    dirY = fl > 0.001f ? fdy / fl : 0f;
                }

                // Project smoothly onto the curved glass boundary, then mirror inward into the live screen
                float edgeX = x - dirX * d;
                float edgeY = y - dirY * d;

                float mirrorNear = d <= bevelWidth ? 1.35f : 1.75f;
                float rx0 = edgeX - dirX * (d * mirrorNear);
                float ry0 = edgeY - dirY * (d * mirrorNear);
                float u0 = Math.Clamp((rx0 - holeMinX) / holeW, 0.005f, 0.995f);
                float v0 = Math.Clamp((ry0 - holeMinY) / holeH, 0.005f, 0.995f);

                float rx1 = edgeX - dirX * (d * mirrorNear * 1.65f);
                float ry1 = edgeY - dirY * (d * mirrorNear * 1.65f);
                float u1 = Math.Clamp((rx1 - holeMinX) / holeW, 0.01f, 0.99f);
                float v1 = Math.Clamp((ry1 - holeMinY) / holeH, 0.01f, 0.99f);

                // Inner bevel + outer ambient falloff
                float tInner = Math.Clamp(d / bevelWidth, 0f, 1f);
                float tOuter = Math.Clamp(d / maxRadius, 0f, 1f);

                float innerLip = d < bevelWidth
                    ? MathF.Pow(1f - tInner, 1.45f) * 0.72f
                    : 0f;

                // Smooth sub-pixel entry right at the curved glass-to-plastic gasket
                float edgeEntry = Math.Clamp((d - 0.35f) / 2.6f, 0.12f, 1f);
                edgeEntry = edgeEntry * edgeEntry * (3f - 2f * edgeEntry);

                float ambientSpill = MathF.Pow(1f - tOuter, 2.35f) * 0.24f;

                // 45° mitered corner crease shading (Denise / Mega Bezel inner bezel seam)
                float ox = x < holeMinX ? (holeMinX - x) : (x > holeMaxX ? (x - holeMaxX) : 0f);
                float oy = y < holeMinY ? (holeMinY - y) : (y > holeMaxY ? (y - holeMaxY) : 0f);
                float creaseMod = 1.0f;
                if (ox > 1.0f && oy > 1.0f && d < bevelWidth * 1.35f)
                {
                    float diagDist = MathF.Abs(ox - oy);
                    float seamDip = MathF.Exp(-(diagDist * diagDist) / 7.5f);
                    float ridge = MathF.Exp(-((diagDist - 4.5f) * (diagDist - 4.5f)) / 18.0f);
                    creaseMod = 1.0f - 0.40f * seamDip + 0.11f * ridge;
                }

                // Modulate by bezel pixel luminance: dark plastic catches crisp reflection,
                // bright logos / light beige plastics stay natural without washing out to white
                float bLum = (bezelPixels[pOff + 2] * 0.299f + bezelPixels[pOff + 1] * 0.587f + bezelPixels[pOff] * 0.114f) / 255f;
                float matT = Math.Clamp((bLum - 0.18f) / 0.55f, 0f, 1f);
                float smoothMat = matT * matT * (3f - 2f * matT);
                float materialWeight = 1.0f - smoothMat * 0.62f;

                float alphaMask = aByte / 255f;
                float gain = (innerLip + ambientSpill) * edgeEntry * creaseMod * materialWeight * alphaMask;

                if (gain < 0.004f) continue;

                ComputeBilinearTap(u0, v0, out int n00, out int n10, out int n01, out int n11,
                    out float nw00, out float nw10, out float nw01, out float nw11);
                ComputeBilinearTap(u1, v1, out int f00, out int f10, out int f01, out int f11,
                    out float fw00, out float fw10, out float fw01, out float fw11);

                activeList.Add(new ActivePixel
                {
                    DstOffset = pOff,
                    N00 = n00, N10 = n10, N01 = n01, N11 = n11,
                    Nw00 = nw00, Nw10 = nw10, Nw01 = nw01, Nw11 = nw11,
                    F00 = f00, F10 = f10, F01 = f01, F11 = f11,
                    Fw00 = fw00, Fw10 = fw10, Fw01 = fw01, Fw11 = fw11,
                    BlendWide = Math.Clamp((d / bevelWidth) * 0.65f, 0f, 1f),
                    Gain = gain
                });
            }
        }

        if (activeList.Count == 0) return false;

        _mapW = actualW;
        _mapH = actualH;
        _activePixels = activeList.ToArray();
        _pixelBuffer = new byte[actualW * actualH * 4];
        _reflectionBitmap = new WriteableBitmap(actualW, actualH, 96.0, 96.0, PixelFormats.Pbgra32, null);
        _hasSmoothedFrame = false;
        _frameDivider = 0;
        return true;
    }

    private static void ComputeBilinearTap(
        float u, float v,
        out int i00, out int i10, out int i01, out int i11,
        out float w00, out float w10, out float w01, out float w11)
    {
        float fx = Math.Clamp(u * (SampleW - 1), 0f, SampleW - 1.0001f);
        float fy = Math.Clamp(v * (SampleH - 1), 0f, SampleH - 1.0001f);
        int x0 = (int)fx;
        int y0 = (int)fy;
        int x1 = Math.Min(x0 + 1, SampleW - 1);
        int y1 = Math.Min(y0 + 1, SampleH - 1);
        float tx = fx - x0;
        float ty = fy - y0;
        float itx = 1f - tx;
        float ity = 1f - ty;

        i00 = (y0 * SampleW + x0) * 3;
        i10 = (y0 * SampleW + x1) * 3;
        i01 = (y1 * SampleW + x0) * 3;
        i11 = (y1 * SampleW + x1) * 3;

        w00 = itx * ity;
        w10 = tx * ity;
        w01 = itx * ty;
        w11 = tx * ty;
    }

    /// <summary>
    /// Updates the additive Pbgra32 reflection layer from the current live BGRA game frame.
    /// Automatically throttles to ~30 Hz (every 2nd frame) with smooth temporal EMA filtering.
    /// </summary>
    public void UpdateFromFrame(byte[] bgraFrame, int srcWidth, int srcHeight, double intensity, double softness = 0.50, bool forceUpdate = false)
    {
        if (!IsReady || _reflectionBitmap == null || _pixelBuffer == null)
            return;

        if (intensity <= 0.005)
        {
            if (_hasSmoothedFrame)
            {
                _hasSmoothedFrame = false;
                ClearOutput();
            }
            return;
        }

        if (srcWidth < 4 || srcHeight < 4 || bgraFrame.Length < srcWidth * srcHeight * 4)
            return;

        // Throttle to ~30 Hz for near-zero CPU/GPU overhead (still silky smooth with EMA)
        _frameDivider++;
        if (!forceUpdate && _hasSmoothedFrame && (_frameDivider & 1) == 0)
            return;

        // 1. Strided downsample of live game frame into 64x48 RGB
        int srcStride = srcWidth * 4;
        for (int sy = 0; sy < SampleH; sy++)
        {
            int y = (int)((sy + 0.5f) * srcHeight / SampleH);
            if (y >= srcHeight) y = srcHeight - 1;
            int rowOff = y * srcStride;
            int dstRow = sy * SampleW;

            for (int sx = 0; sx < SampleW; sx++)
            {
                int x = (int)((sx + 0.5f) * srcWidth / SampleW);
                if (x >= srcWidth) x = srcWidth - 1;
                int p = rowOff + x * 4;
                int d = (dstRow + sx) * 3;
                _rawRgb[d]     = bgraFrame[p + 2] * (1f / 255f); // R
                _rawRgb[d + 1] = bgraFrame[p + 1] * (1f / 255f); // G
                _rawRgb[d + 2] = bgraFrame[p]     * (1f / 255f); // B
            }
        }

        // 2. Temporal exponential moving average (prevents harsh flicker on 60Hz strobes)
        if (!_hasSmoothedFrame)
        {
            Buffer.BlockCopy(_rawRgb, 0, _smoothRgb, 0, _rawRgb.Length * sizeof(float));
            _hasSmoothedFrame = true;
        }
        else
        {
            const float ema = 0.38f;
            const float inv = 1f - ema;
            for (int i = 0; i < _smoothRgb.Length; i++)
                _smoothRgb[i] = _smoothRgb[i] * inv + _rawRgb[i] * ema;
        }

        // 3. Two separable box blurs on 64x48 tuned by plastic softness (0.0 = glossy, 1.0 = matte/diffuse)
        double soft = Math.Clamp(softness, 0.0, 1.0);
        int nearRadius = soft < 0.25 ? 1 : (soft < 0.72 ? 2 : 3);
        int farRadius = Math.Clamp((int)Math.Round(3.0 + soft * 6.0), 3, 9);
        SeparableBoxBlur(_smoothRgb, _blurTemp, _blurNear, SampleW, SampleH, radius: nearRadius);
        SeparableBoxBlur(_blurNear,  _blurTemp, _blurFar,  SampleW, SampleH, radius: farRadius);

        // 4. Write premultiplied additive pixels (A = 0, RGB = reflected light) with smooth bilinear taps
        float intensityScale = (float)(Math.Clamp(intensity, 0.0, 1.0) * 1.45);
        float softBias = (float)((soft - 0.50) * 0.65);
        byte[] dst = _pixelBuffer;
        ActivePixel[] active = _activePixels;
        float[] nearBuf = _blurNear;
        float[] farBuf = _blurFar;

        for (int i = 0; i < active.Length; i++)
        {
            ref readonly ActivePixel px = ref active[i];

            float nr = nearBuf[px.N00]     * px.Nw00 + nearBuf[px.N10]     * px.Nw10 + nearBuf[px.N01]     * px.Nw01 + nearBuf[px.N11]     * px.Nw11;
            float ng = nearBuf[px.N00 + 1] * px.Nw00 + nearBuf[px.N10 + 1] * px.Nw10 + nearBuf[px.N01 + 1] * px.Nw01 + nearBuf[px.N11 + 1] * px.Nw11;
            float nb = nearBuf[px.N00 + 2] * px.Nw00 + nearBuf[px.N10 + 2] * px.Nw10 + nearBuf[px.N01 + 2] * px.Nw01 + nearBuf[px.N11 + 2] * px.Nw11;

            float fr = farBuf[px.F00]     * px.Fw00 + farBuf[px.F10]     * px.Fw10 + farBuf[px.F01]     * px.Fw01 + farBuf[px.F11]     * px.Fw11;
            float fg = farBuf[px.F00 + 1] * px.Fw00 + farBuf[px.F10 + 1] * px.Fw10 + farBuf[px.F01 + 1] * px.Fw01 + farBuf[px.F11 + 1] * px.Fw11;
            float fb = farBuf[px.F00 + 2] * px.Fw00 + farBuf[px.F10 + 2] * px.Fw10 + farBuf[px.F01 + 2] * px.Fw01 + farBuf[px.F11 + 2] * px.Fw11;

            float bw = Math.Clamp(px.BlendWide + softBias, 0f, 1f);
            float invBw = 1f - bw;

            float scale = px.Gain * intensityScale;
            float r = (nr * invBw + fr * bw) * scale;
            float g = (ng * invBw + fg * bw) * scale;
            float b = (nb * invBw + fb * bw) * scale;

            // Soft Reinhard-like knee keeps saturated colors vivid without clipping to white
            r = r / (1f + r * 0.55f);
            g = g / (1f + g * 0.55f);
            b = b / (1f + b * 0.55f);

            int off = px.DstOffset;
            dst[off]     = (byte)Math.Clamp((int)(b * 255f + 0.5f), 0, 255); // B
            dst[off + 1] = (byte)Math.Clamp((int)(g * 255f + 0.5f), 0, 255); // G
            dst[off + 2] = (byte)Math.Clamp((int)(r * 255f + 0.5f), 0, 255); // R
            dst[off + 3] = 0; // A = 0 in Pbgra32 => pure hardware additive light over the 4K bezel
        }

        _reflectionBitmap.WritePixels(new Int32Rect(0, 0, _mapW, _mapH), dst, _mapW * 4, 0);
    }

    private static void BlurScalarField(float[] src, float[] tmp, float[] dst, int w, int h, int radius)
    {
        // Two passes of separable box blur approximate a smooth Gaussian with zero stair-step artifacts
        SeparableBoxBlur1D(src, tmp, dst, w, h, radius);
        SeparableBoxBlur1D(dst, tmp, dst, w, h, Math.Max(1, radius - 1));
    }

    private static void SeparableBoxBlur1D(float[] src, float[] tmp, float[] dst, int w, int h, int radius)
    {
        float invSpan = 1f / (radius * 2 + 1);

        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                float sum = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = x + k;
                    if (sx < 0) sx = 0;
                    else if (sx >= w) sx = w - 1;
                    sum += src[row + sx];
                }
                tmp[row + x] = sum * invSpan;
            }
        }

        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                float sum = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = y + k;
                    if (sy < 0) sy = 0;
                    else if (sy >= h) sy = h - 1;
                    sum += tmp[sy * w + x];
                }
                dst[row + x] = sum * invSpan;
            }
        }
    }

    private static void SeparableBoxBlur(float[] src, float[] tmp, float[] dst, int w, int h, int radius)
    {
        float invSpan = 1f / (radius * 2 + 1);

        // Horizontal pass
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                float r = 0f, g = 0f, b = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = x + k;
                    if (sx < 0) sx = 0;
                    else if (sx >= w) sx = w - 1;
                    int idx = (row + sx) * 3;
                    r += src[idx];
                    g += src[idx + 1];
                    b += src[idx + 2];
                }
                int d = (row + x) * 3;
                tmp[d]     = r * invSpan;
                tmp[d + 1] = g * invSpan;
                tmp[d + 2] = b * invSpan;
            }
        }

        // Vertical pass
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                float r = 0f, g = 0f, b = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = y + k;
                    if (sy < 0) sy = 0;
                    else if (sy >= h) sy = h - 1;
                    int idx = (sy * w + x) * 3;
                    r += tmp[idx];
                    g += tmp[idx + 1];
                    b += tmp[idx + 2];
                }
                int d = (row + x) * 3;
                dst[d]     = r * invSpan;
                dst[d + 1] = g * invSpan;
                dst[d + 2] = b * invSpan;
            }
        }
    }
}
