// CRT Arcade PVM Shader (4-Tap Linear-Light Cubic X + Nyquist Anti-Moire Scanlines + Halation + Staggered Slot Mask) for WPF ps_3_0
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);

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
    p *= float2(1.0 + (p.y * p.y) * (1.0 / 32.0), 1.0 + (p.x * p.x) * (1.0 / 24.0));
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

float3 SampleCubicRow(float posX, float rowIdx, float srcW, float srcH, float scanDiv)
{
    float px = posX * srcW - 0.5;
    float baseX = floor(px);
    float t = px - baseX;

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
    return clamp(col, mn * 0.95, mx + (mx - mn) * 0.05);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 outSz = max(OutputSize, float2(1.0, 1.0));
    float scanDiv = (src.y >= 640.0 && src.x < src.y) ? 3.0
                  : ((src.y >= 440.0 && (src.x >= src.y || src.y >= 480.0)) ? 2.0 : 1.0);
    float scanH = src.y / scanDiv;

    float2 pos = Warp(uv);
    float2 edgeDist = min(pos, 1.0 - pos);
    float maskEdge = smoothstep(0.0, 0.010, edgeDist.x) * smoothstep(0.0, 0.012, edgeDist.y);

    float py = pos.y * scanH;
    float rowCenter = floor(py - 0.5);
    float fy = (py - 0.5) - rowCenter;
    float fwY = clamp(max(abs(ddy(py)), scanH / outSz.y), 0.04, 0.95);
    float yScale = 1.0 / fwY;

    float scanStrength = smoothstep(1.8, 3.8, yScale);

    float vy = smoothstep(0.18, 0.82, fy);
    float3 r0 = SampleCubicRow(pos.x, rowCenter,       src.x, src.y, scanDiv);
    float3 r1 = SampleCubicRow(pos.x, rowCenter + 1.0, src.x, src.y, scanDiv);
    float3 col = lerp(r0, r1, vy);

    // Nyquist pixel-integrated scanlines + subtle PVM phosphor halation
    float lum = dot(col, float3(0.299, 0.587, 0.114));
    float bloom = lerp(0.50, 0.25, saturate(sqrt(lum)));
    float phase = 6.2831853 * (py - 0.5);
    float s1 = Sinc(fwY);
    float s2 = Sinc(2.0 * fwY) * smoothstep(3.4, 5.5, yScale);
    float scanWave = 1.0 + scanStrength * bloom * (s1 * cos(phase) + 0.18 * s2 * cos(2.0 * phase));
    float3 shaded = col * max(scanWave, 0.18) + col * (0.045 * scanStrength);

    // Physical-pixel-locked Staggered 2D Arcade Slot Mask (balanced RGB triads + staggered brick dividers)
    float pxCol = floor(uv.x * outSz.x + 0.001);
    float pxRow = floor(uv.y * outSz.y + 0.001);
    float gx = fmod(pxCol, 3.0);
    float triad = floor(pxCol / 3.0);
    float rowMod = fmod(pxRow, 4.0);
    bool isBridge = (fmod(triad, 2.0) < 0.5) ? (rowMod >= 2.5) : (abs(rowMod - 1.0) < 0.5);

    float3 mask = float3(0.84, 0.84, 0.84);
    if (gx < 0.5)      mask.r = 1.12;
    else if (gx < 1.5) mask.g = 1.12;
    else               mask.b = 1.12;
    if (isBridge) mask *= 0.88;
    shaded *= lerp(float3(1.0, 1.0, 1.0), mask, smoothstep(1.6, 3.2, yScale) * 0.85);

    float2 vig = saturate(pos * (1.0 - pos) * 4.0);
    float vignette = sqrt(sqrt(max(vig.x * vig.y, 0.001)));
    shaded *= vignette * lerp(1.01, 1.08, scanStrength) * maskEdge;

    return float4(sqrt(saturate(shaded)), 1.0);
}
