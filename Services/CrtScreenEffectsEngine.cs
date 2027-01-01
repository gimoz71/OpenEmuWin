using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenEmuWin.Services;

/// <summary>
/// Real-time CRT phosphor bloom/halation and static curved glass ambient glare renderer.
/// Uses premultiplied additive Pbgra32 surfaces (A = 0) so dark blacks remain untouched
/// and bright phosphors emit a smooth, hardware-composited glow over any CRT shader.
/// </summary>
public sealed class CrtScreenEffectsEngine
{
    private const int BloomW = 96;
    private const int BloomH = 72;
    private const int BloomCount = BloomW * BloomH;

    private static BitmapSource? _sharedGlassGlareBitmap;

    private readonly WriteableBitmap _bloomBitmap;
    private readonly byte[] _bloomPixels = new byte[BloomCount * 4];
    private readonly float[] _edgeMask = new float[BloomCount];

    // Reusable scratch buffers for zero-GC updates
    private readonly float[] _rawBright = new float[BloomCount * 3];
    private readonly float[] _smoothBright = new float[BloomCount * 3];
    private readonly float[] _blurTmp = new float[BloomCount * 3];
    private readonly float[] _blurTight = new float[BloomCount * 3];
    private readonly float[] _blurWide = new float[BloomCount * 3];

    private bool _hasSmoothedFrame;
    private int _frameDivider;

    public WriteableBitmap BloomBitmap => _bloomBitmap;

    public CrtScreenEffectsEngine()
    {
        _bloomBitmap = new WriteableBitmap(BloomW, BloomH, 96.0, 96.0, PixelFormats.Pbgra32, null);
        BuildCurvedEdgeMask();
    }

    /// <summary>
    /// Returns a shared, frozen 512x384 premultiplied additive (A=0) curved CRT glass reflection texture
    /// simulating subtle ambient room glare on the convex glass tube (strongest along the right curve).
    /// </summary>
    public static BitmapSource GetGlassGlareBitmap()
    {
        if (_sharedGlassGlareBitmap != null)
            return _sharedGlassGlareBitmap;

        const int w = 512;
        const int h = 384;
        byte[] buf = new byte[w * h * 4];

        for (int y = 0; y < h; y++)
        {
            float v = (y + 0.5f) / h;
            float ny = v * 2f - 1f;
            int rowOff = y * w * 4;

            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w;
                float nx = u * 2f - 1f;

                // Match CrtLottes.fx barrel warp so glare stays strictly inside the curved CRT glass
                float wx = nx * (1f + (ny * ny) * (1f / 48f));
                float wy = ny * (1f + (nx * nx) * (1f / 36f));
                float wu = wx * 0.5f + 0.5f;
                float wv = wy * 0.5f + 0.5f;

                float edgeX = MathF.Min(wu, 1f - wu);
                float edgeY = MathF.Min(wv, 1f - wv);
                float tubeMask = SmoothStep(0.0f, 0.045f, edgeX) * SmoothStep(0.0f, 0.055f, edgeY);
                if (tubeMask <= 0.001f) continue;

                // 1. Primary soft room-light reflection on the right convex curve (Denise / 1084S feel)
                // Curves subtly inward near top and bottom to follow the glass dome
                float curveBend = (ny * ny) * 0.14f;
                float dxRight = (nx - (0.72f - curveBend)) / 0.42f;
                float dyRight = (ny + 0.06f) / 0.78f;
                float rightGlare = MathF.Exp(-(dxRight * dxRight * 1.35f + dyRight * dyRight * 0.95f));

                // 2. Subtle broader diagonal window sheen across upper-right quadrant
                float dxDiag = (nx - 0.36f) / 0.68f;
                float dyDiag = (ny + 0.28f) / 0.62f;
                float diagSheen = MathF.Exp(-(dxDiag * dxDiag + dyDiag * dyDiag)) * 0.32f;

                // 3. Very gentle counter-glare on upper-left curved shoulder for 3D tube depth
                float dxLeft = (nx + 0.78f - curveBend * 0.7f) / 0.38f;
                float dyLeft = (ny + 0.22f) / 0.72f;
                float leftSheen = MathF.Exp(-(dxLeft * dxLeft * 1.6f + dyLeft * dyLeft * 1.2f)) * 0.26f;

                // 4. Subtle convex Fresnel glass dome rim (brightest near curved glass edges, dark in center)
                float r2 = nx * nx * 0.85f + ny * ny * 0.85f;
                float fresnel = MathF.Pow(Math.Clamp(r2, 0f, 1f), 2.2f) * 0.16f;

                // Combine & gently attenuate top/bottom extremes
                float glare = (rightGlare * 0.78f + diagSheen + leftSheen + fresnel) * tubeMask;
                glare = Math.Clamp(glare, 0f, 1f);

                // Peak additive brightness at 100% slider is subtle (~56/255) so glass looks realistic, never milky
                float lum = glare * 56f;
                int off = rowOff + x * 4;
                buf[off]     = (byte)Math.Clamp((int)(lum * 1.05f + 0.5f), 0, 255); // B (cool neutral glass)
                buf[off + 1] = (byte)Math.Clamp((int)(lum * 0.99f + 0.5f), 0, 255); // G
                buf[off + 2] = (byte)Math.Clamp((int)(lum * 0.95f + 0.5f), 0, 255); // R
                buf[off + 3] = 0; // A = 0 in Pbgra32 => pure hardware additive glass sheen
            }
        }

        var bmp = BitmapSource.Create(w, h, 96.0, 96.0, PixelFormats.Pbgra32, null, buf, w * 4);
        bmp.Freeze();
        _sharedGlassGlareBitmap = bmp;
        return bmp;
    }

    public void Reset()
    {
        _hasSmoothedFrame = false;
        _frameDivider = 0;
        Array.Clear(_smoothBright, 0, _smoothBright.Length);
        ClearBloom();
    }

    public void ClearBloom()
    {
        Array.Clear(_bloomPixels, 0, _bloomPixels.Length);
        _bloomBitmap.WritePixels(new Int32Rect(0, 0, BloomW, BloomH), _bloomPixels, BloomW * 4, 0);
    }

    /// <summary>
    /// Updates the additive phosphor bloom/halation layer from the live BGRA game frame (~30 Hz).
    /// </summary>
    public void UpdateBloomFromFrame(byte[] bgraFrame, int srcWidth, int srcHeight, double intensity, double spread = 0.50, bool forceUpdate = false)
    {
        if (intensity <= 0.005)
        {
            if (_hasSmoothedFrame)
            {
                _hasSmoothedFrame = false;
                ClearBloom();
            }
            return;
        }

        if (srcWidth < 4 || srcHeight < 4 || bgraFrame.Length < srcWidth * srcHeight * 4)
            return;

        // Throttle to ~30 Hz for negligible CPU overhead
        _frameDivider++;
        if (!forceUpdate && _hasSmoothedFrame && (_frameDivider & 1) == 0)
            return;

        // 1. Sample live frame into 96x72 linear-light bright-pass buffer (blacks stay 0, bright pixels glow)
        int srcStride = srcWidth * 4;
        for (int sy = 0; sy < BloomH; sy++)
        {
            int y = (int)((sy + 0.5f) * srcHeight / BloomH);
            if (y >= srcHeight) y = srcHeight - 1;
            int rowOff = y * srcStride;
            int dstRow = sy * BloomW;

            for (int sx = 0; sx < BloomW; sx++)
            {
                int x = (int)((sx + 0.5f) * srcWidth / BloomW);
                if (x >= srcWidth) x = srcWidth - 1;
                int p = rowOff + x * 4;

                float r = bgraFrame[p + 2] * (1f / 255f);
                float g = bgraFrame[p + 1] * (1f / 255f);
                float b = bgraFrame[p]     * (1f / 255f);

                // Luminance soft threshold: keep dark backgrounds completely black, glow bright phosphors
                float lum = r * 0.299f + g * 0.587f + b * 0.114f;
                float gate = SmoothStep(0.14f, 0.72f, lum);

                // Linear-light response preserves rich phosphor color saturation
                float weight = gate * (0.45f + 0.55f * lum);
                int d = (dstRow + sx) * 3;
                _rawBright[d]     = r * r * weight;
                _rawBright[d + 1] = g * g * weight;
                _rawBright[d + 2] = b * b * weight;
            }
        }

        // 2. Smooth temporal EMA
        if (!_hasSmoothedFrame)
        {
            Buffer.BlockCopy(_rawBright, 0, _smoothBright, 0, _rawBright.Length * sizeof(float));
            _hasSmoothedFrame = true;
        }
        else
        {
            const float ema = 0.45f;
            const float inv = 1f - ema;
            for (int i = 0; i < _smoothBright.Length; i++)
                _smoothBright[i] = _smoothBright[i] * inv + _rawBright[i] * ema;
        }

        // 3. Two-tier phosphor bloom tuned by spread (0.0 = tight halo, 1.0 = wide CRT glass halation)
        double sp = Math.Clamp(spread, 0.0, 1.0);
        int tightRadius = sp < 0.35 ? 1 : (sp < 0.78 ? 2 : 3);
        int wideRadius = Math.Clamp((int)Math.Round(3.0 + sp * 8.0), 3, 11);
        float wideMix = (float)(0.15 + sp * 0.70);
        float tightMix = 1f - wideMix;
        SeparableBoxBlur(_smoothBright, _blurTmp, _blurTight, BloomW, BloomH, radius: tightRadius);
        SeparableBoxBlur(_blurTight,    _blurTmp, _blurWide,  BloomW, BloomH, radius: wideRadius);

        // 4. Composite into Pbgra32 additive bitmap (A = 0) masked to curved CRT glass
        float gain = (float)(Math.Clamp(intensity, 0.0, 1.0) * 0.95);
        byte[] dst = _bloomPixels;

        for (int i = 0; i < BloomCount; i++)
        {
            float mask = _edgeMask[i] * gain;
            int off = i * 4;
            if (mask <= 0.001f)
            {
                dst[off] = 0;
                dst[off + 1] = 0;
                dst[off + 2] = 0;
                dst[off + 3] = 0;
                continue;
            }

            int s = i * 3;
            float r = (_blurTight[s]     * tightMix + _blurWide[s]     * wideMix) * mask;
            float g = (_blurTight[s + 1] * tightMix + _blurWide[s + 1] * wideMix) * mask;
            float b = (_blurTight[s + 2] * tightMix + _blurWide[s + 2] * wideMix) * mask;

            // Gentle highlight compression + gamma lift so faint halation reads naturally on dark screens
            r = MathF.Sqrt(r / (1f + r * 0.55f)) * 0.82f;
            g = MathF.Sqrt(g / (1f + g * 0.55f)) * 0.82f;
            b = MathF.Sqrt(b / (1f + b * 0.55f)) * 0.82f;

            dst[off]     = (byte)Math.Clamp((int)(b * 255f + 0.5f), 0, 255);
            dst[off + 1] = (byte)Math.Clamp((int)(g * 255f + 0.5f), 0, 255);
            dst[off + 2] = (byte)Math.Clamp((int)(r * 255f + 0.5f), 0, 255);
            dst[off + 3] = 0; // A = 0 in Pbgra32 => pure hardware additive glow
        }

        _bloomBitmap.WritePixels(new Int32Rect(0, 0, BloomW, BloomH), dst, BloomW * 4, 0);
    }

    private void BuildCurvedEdgeMask()
    {
        for (int y = 0; y < BloomH; y++)
        {
            float v = (y + 0.5f) / BloomH;
            float ny = v * 2f - 1f;
            int row = y * BloomW;
            for (int x = 0; x < BloomW; x++)
            {
                float u = (x + 0.5f) / BloomW;
                float nx = u * 2f - 1f;
                float wx = nx * (1f + (ny * ny) * (1f / 48f));
                float wy = ny * (1f + (nx * nx) * (1f / 36f));
                float wu = wx * 0.5f + 0.5f;
                float wv = wy * 0.5f + 0.5f;
                float edgeX = MathF.Min(wu, 1f - wu);
                float edgeY = MathF.Min(wv, 1f - wv);
                _edgeMask[row + x] = SmoothStep(0.0f, 0.03f, edgeX) * SmoothStep(0.0f, 0.035f, edgeY);
            }
        }
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static void SeparableBoxBlur(float[] src, float[] tmp, float[] dst, int w, int h, int radius)
    {
        float invSpan = 1f / (radius * 2 + 1);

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
