// CRT Trinitron Shader (4-Tap Linear-Light Cubic X + Nyquist Anti-Moire Scanlines + Aperture Grille) for WPF ps_3_0
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);
float NativeRowsMode : register(c4);
float2 InterlaceParams : register(c5);

float Sinc(float x)
{
    float ax = abs(x);
    if (ax < 0.001) return 1.0;
    float px = 3.14159265 * ax;
    return sin(px) / px;
}

float2 Warp(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    p *= float2(1.0 + (p.y * p.y) * (1.0 / 48.0), 1.0 + (p.x * p.x) * (1.0 / 36.0));
    return p * 0.5 + 0.5;
}

float3 FetchLinear(float xIdx, float rowIdx, float srcW, float srcH, float scanDiv)
{
    float u = (clamp(xIdx, 0.0, srcW - 1.0) + 0.5) / srcW;
    if (scanDiv > 2.5)
    {
        float y0 = (clamp(rowIdx * 3.0, 0.0, srcH - 1.0) + 0.5) / srcH;
        float y1 = (clamp(rowIdx * 3.0 + 1.0, 0.0, srcH - 1.0) + 0.5) / srcH;
        float y2 = (clamp(rowIdx * 3.0 + 2.0, 0.0, srcH - 1.0) + 0.5) / srcH;
        float3 c0 = tex2D(input, float2(u, y0)).rgb;
        float3 c1 = tex2D(input, float2(u, y1)).rgb;
        float3 c2 = tex2D(input, float2(u, y2)).rgb;
        return (c0 * c0 + c1 * c1 + c2 * c2) * (1.0 / 3.0);
    }
    if (scanDiv > 1.5)
    {
        float y0 = (clamp(rowIdx * 2.0, 0.0, srcH - 1.0) + 0.5) / srcH;
        float y1 = (clamp(rowIdx * 2.0 + 1.0, 0.0, srcH - 1.0) + 0.5) / srcH;
        float3 c0 = tex2D(input, float2(u, y0)).rgb;
        float3 c1 = tex2D(input, float2(u, y1)).rgb;
        return (c0 * c0 + c1 * c1) * 0.5;
    }
    float v = (clamp(rowIdx, 0.0, srcH - 1.0) + 0.5) / srcH;
    float3 c = tex2D(input, float2(u, v)).rgb;
    return c * c;
}

float3 SampleCubicRow(float posX, float rowIdx, float srcW, float srcH, float scanDiv, float outW)
{
    float px = posX * srcW - 0.5;
    float baseX = floor(px);
    float t = px - baseX;

    // High-res computer desktop/text modes (>= 520px, e.g. Atari ST 640px, Amiga Hi-Res, DOS, X68000):
    // physical-pixel-exact box antialiasing (fwX = srcW / outW) gives uniform stroke width on non-integer scaling
    if (srcW >= 520.0)
    {
        float3 c1 = FetchLinear(baseX,       rowIdx, srcW, srcH, scanDiv);
        float3 c2 = FetchLinear(baseX + 1.0, rowIdx, srcW, srcH, scanDiv);
        float fwX = clamp(srcW / max(outW, 1.0), 0.05, 0.95);
        float sx = saturate((t - 0.5) / fwX + 0.5);
        float3 s1 = sqrt(max(c1, 0.0));
        float3 s2 = sqrt(max(c2, 0.0));
        float3 sb = lerp(s1, s2, sx);
        return sb * sb;
    }

    float3 c0 = FetchLinear(baseX - 1.0, rowIdx, srcW, srcH, scanDiv);
    float3 c1 = FetchLinear(baseX,       rowIdx, srcW, srcH, scanDiv);
    float3 c2 = FetchLinear(baseX + 1.0, rowIdx, srcW, srcH, scanDiv);
    float3 c3 = FetchLinear(baseX + 2.0, rowIdx, srcW, srcH, scanDiv);

    float t2 = t * t;
    float t3 = t2 * t;
    float w0 = -0.5 * t + t2 - 0.5 * t3;
    float w1 =  1.0 - 2.5 * t2 + 1.5 * t3;
    float w2 =  0.5 * t + 2.0 * t2 - 1.5 * t3;
    float w3 = -0.5 * t2 + 0.5 * t3;

    float3 col = c0 * w0 + c1 * w1 + c2 * w2 + c3 * w3;
    float3 mn = min(c1, c2);
    float3 mx = max(c1, c2);
    return clamp(col, mn * 0.96, mx + (mx - mn) * 0.04);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 outSz = max(OutputSize, float2(1.0, 1.0));
    float scanDiv = (NativeRowsMode > 0.5) ? 1.0
                  : ((src.y >= 640.0 && src.x < src.y) ? 3.0
                  : ((src.y >= 440.0 && (src.x >= src.y || src.y >= 480.0)) ? 2.0 : 1.0));
    float scanH = src.y / scanDiv;

    float2 pos = Warp(uv);
    float2 edgeDist = min(pos, 1.0 - pos);
    float maskEdge = smoothstep(0.0, 0.006, edgeDist.x) * smoothstep(0.0, 0.008, edgeDist.y);

    float isInterlaced = (NativeRowsMode > 0.5 && src.y >= 440.0 && InterlaceParams.y > 0.005) ? InterlaceParams.y : 0.0;
    float py = pos.y * scanH + (InterlaceParams.x * 0.34 * isInterlaced);
    float rowCenter = floor(py - 0.5);
    float fy = (py - 0.5) - rowCenter;
    float fwY = clamp(max(abs(ddy(py)), scanH / outSz.y), 0.04, 0.95);
    float yScale = 1.0 / fwY;

    float scanStrength = (NativeRowsMode > 0.5)
                       ? smoothstep(1.45, 2.5, yScale)
                       : smoothstep(1.8, 4.0, yScale);

    float vy = (src.x >= 520.0)
             ? smoothstep(0.24, 0.76, fy)
             : smoothstep(0.15, 0.85, fy);
    float3 r0 = SampleCubicRow(pos.x, rowCenter,       src.x, src.y, scanDiv, outSz.x);
    float3 r1 = SampleCubicRow(pos.x, rowCenter + 1.0, src.x, src.y, scanDiv, outSz.x);
    float3 col;
    if (src.x >= 520.0)
    {
        float3 sb = lerp(sqrt(max(r0, 0.0)), sqrt(max(r1, 0.0)), vy);
        col = sb * sb;
    }
    else
    {
        col = lerp(r0, r1, vy);
    }

    // Nyquist pixel-box-integrated CRT scanline carrier eliminates curved Moire rings
    float lum = dot(col, float3(0.299, 0.587, 0.114));
    float brightBloom = (NativeRowsMode > 0.5) ? 0.28 : 0.20;
    float bloom = lerp(0.42, brightBloom, saturate(sqrt(lum)));
    float phase = 6.2831853 * (py - 0.5);
    float s1 = Sinc(fwY);
    float s2 = Sinc(2.0 * fwY) * smoothstep(3.4, 5.5, yScale);
    float scanWave = 1.0 + scanStrength * bloom * (s1 * cos(phase) + 0.18 * s2 * cos(2.0 * phase));
    col *= max(scanWave, 0.22);

    // Subtle 50Hz alternating even/odd field shimmer on true interlaced Amiga screens (1084S feel)
    if (isInterlaced > 0.005)
    {
        float fieldSign = (fmod(max(floor(py), 0.0), 2.0) < 0.5) ? 1.0 : -1.0;
        col *= 1.0 + fieldSign * InterlaceParams.x * 0.20 * isInterlaced;
    }

    // Physical-pixel-locked Aperture Grille RGB triad (OutputSize passed in physical device pixels)
    float pxCol = floor(uv.x * outSz.x + 0.001);
    float gx = fmod(pxCol, 3.0);
    float3 mask = float3(0.86, 0.86, 0.86);
    if (gx < 0.5)      mask.r = 1.12;
    else if (gx < 1.5) mask.g = 1.12;
    else               mask.b = 1.12;
    float maskAmount = (src.x >= 520.0) ? 0.50 : 0.85;
    col *= lerp(float3(1.0, 1.0, 1.0), mask, smoothstep(1.6, 3.2, yScale) * maskAmount);

    float2 vig = saturate(pos * (1.0 - pos) * 4.0);
    float vignette = sqrt(sqrt(max(vig.x * vig.y, 0.001)));
    col *= vignette * lerp(1.01, 1.06, scanStrength) * maskEdge;

    return float4(sqrt(saturate(col)), 1.0);
}
