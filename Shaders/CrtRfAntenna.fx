// RF Coaxial Antenna TV CRT Shader (NTSC/PAL RF modulator: YIQ chroma bleed, dot crawl, multipath ghost, RF snow, tuning drift + Nyquist scanlines)
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);
float3 BeamSettings : register(c3); // x = TuningDrift [0..1], y = RfNoise [0..1], z = ChromaGhost [0..1]
float FlickerPhase : register(c4);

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

float Hash12(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float3 RgbToYiq(float3 c)
{
    return float3(
        dot(c, float3(0.299, 0.587, 0.114)),
        dot(c, float3(0.596, -0.274, -0.322)),
        dot(c, float3(0.211, -0.523, 0.312))
    );
}

float3 YiqToRgb(float3 yiq)
{
    return float3(
        dot(yiq, float3(1.0,  0.956,  0.621)),
        dot(yiq, float3(1.0, -0.272, -0.647)),
        dot(yiq, float3(1.0, -1.106,  1.703))
    );
}

float3 FetchRowGamma(float uX, float rowIdx, float srcW, float srcH, float scanDiv)
{
    float px = saturate(uX) * srcW - 0.5;
    float i0 = floor(px);
    float f = px - i0;
    float u0 = (clamp(i0,       0.0, srcW - 1.0) + 0.5) / srcW;
    float u1 = (clamp(i0 + 1.0, 0.0, srcW - 1.0) + 0.5) / srcW;

    if (scanDiv > 2.5)
    {
        float y0 = (clamp(rowIdx * 3.0,       0.0, srcH - 1.0) + 0.5) / srcH;
        float y1 = (clamp(rowIdx * 3.0 + 1.0, 0.0, srcH - 1.0) + 0.5) / srcH;
        float y2 = (clamp(rowIdx * 3.0 + 2.0, 0.0, srcH - 1.0) + 0.5) / srcH;
        float3 c0 = lerp(tex2D(input, float2(u0, y0)).rgb, tex2D(input, float2(u1, y0)).rgb, f);
        float3 c1 = lerp(tex2D(input, float2(u0, y1)).rgb, tex2D(input, float2(u1, y1)).rgb, f);
        float3 c2 = lerp(tex2D(input, float2(u0, y2)).rgb, tex2D(input, float2(u1, y2)).rgb, f);
        return (c0 + c1 + c2) * (1.0 / 3.0);
    }
    if (scanDiv > 1.5)
    {
        float y0 = (clamp(rowIdx * 2.0,       0.0, srcH - 1.0) + 0.5) / srcH;
        float y1 = (clamp(rowIdx * 2.0 + 1.0, 0.0, srcH - 1.0) + 0.5) / srcH;
        float3 c0 = lerp(tex2D(input, float2(u0, y0)).rgb, tex2D(input, float2(u1, y0)).rgb, f);
        float3 c1 = lerp(tex2D(input, float2(u0, y1)).rgb, tex2D(input, float2(u1, y1)).rgb, f);
        return (c0 + c1) * 0.5;
    }
    float v = (clamp(rowIdx, 0.0, srcH - 1.0) + 0.5) / srcH;
    return lerp(tex2D(input, float2(u0, v)).rgb, tex2D(input, float2(u1, v)).rgb, f);
}

float3 SampleRfLine(float uX, float rowIdx, float srcW, float srcH, float scanDiv, float tuning, float chromaGhost, float phase)
{
    float3 cCenter = FetchRowGamma(uX, rowIdx, srcW, srcH, scanDiv);
    float3 yiq = RgbToYiq(cCenter);

    // 1. Chroma bleed (limited RF chroma bandwidth) + subtle dot-crawl modulation
    float bleedSpan = (1.35 + chromaGhost * 2.40 + tuning * 1.40) / srcW;
    float3 yiqL = RgbToYiq(FetchRowGamma(uX - bleedSpan, rowIdx, srcW, srcH, scanDiv));
    float3 yiqR = RgbToYiq(FetchRowGamma(uX + bleedSpan, rowIdx, srcW, srcH, scanDiv));

    float chromaMix = saturate(0.25 + chromaGhost * 0.65);
    yiq.yz = lerp(yiq.yz, (yiqL.yz + yiq.yz * 2.0 + yiqR.yz) * 0.25, chromaMix);

    // Luma/chroma crosstalk ("dot crawl" / rainbow fringe on sharp horizontal edges)
    float edgeH = abs(yiqL.x - yiqR.x);
    float crawlOsc = sin(saturate(uX) * srcW * 3.14159 + rowIdx * 2.094 + phase * 5.2);
    float crawlAmt = (0.04 + 0.18 * chromaGhost + 0.14 * tuning) * edgeH;
    yiq.y += crawlOsc * crawlAmt;
    yiq.z -= crawlOsc * crawlAmt * 0.7;

    // 2. Fine-tuning carrier drift: shifts hue slightly & drops chroma lock at high mistuning
    float chromaGain = 1.0 - saturate((tuning - 0.55) / 0.45) * 0.68;
    yiq.yz *= chromaGain;

    float3 rgb = YiqToRgb(yiq);

    // 3. RF coaxial multipath ghosting (attenuated reflection shifted right)
    float ghostAmt = chromaGhost * (0.10 + tuning * 0.18);
    if (ghostAmt > 0.005)
    {
        float ghostOffset = (3.4 + tuning * 4.2) / srcW;
        float3 gCol = FetchRowGamma(uX - ghostOffset, rowIdx, srcW, srcH, scanDiv);
        rgb = lerp(rgb, rgb + gCol * 0.55, ghostAmt);
    }

    return saturate(rgb);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 outSz = max(OutputSize, float2(1.0, 1.0));
    float scanDiv = (src.y >= 640.0 && src.x < src.y) ? 3.0
                  : ((src.y >= 440.0 && (src.x >= src.y || src.y >= 480.0)) ? 2.0 : 1.0);
    float scanH = src.y / scanDiv;

    float tuning = saturate(BeamSettings.x);
    float rfNoise = saturate(BeamSettings.y);
    float chromaGhost = saturate(BeamSettings.z);
    float phase = FlickerPhase;

    float2 pos = Warp(uv);
    float2 edgeDist = min(pos, 1.0 - pos);
    float maskEdge = smoothstep(0.0, 0.006, edgeDist.x) * smoothstep(0.0, 0.008, edgeDist.y);

    float py = pos.y * scanH;
    float rowCenter = floor(py - 0.5);
    float fy = (py - 0.5) - rowCenter;
    float fwY = clamp(max(abs(ddy(py)), scanH / outSz.y), 0.04, 0.95);
    float yScale = 1.0 / fwY;

    // Horizontal sync jitter & subtle RF hum-bar when mistuned
    float lineSeed = floor(py);
    float lineHash = Hash12(float2(lineSeed, floor(phase * 12.0)));
    float hJitter = ((lineHash - 0.5) * 2.0) * (tuning * tuning * 2.4 / src.x);
    float humWave = sin(pos.y * 12.566 - phase * 2.3) * 0.5 + 0.5;
    float humBar = (humWave * humWave) * (tuning * 0.11 + rfNoise * 0.03);

    float rfX = saturate(pos.x + hJitter);
    float3 r0 = SampleRfLine(rfX, rowCenter,       src.x, src.y, scanDiv, tuning, chromaGhost, phase);
    float3 r1 = FetchRowGamma(rfX, rowCenter + 1.0, src.x, src.y, scanDiv);
    float3 col = lerp(r0 * r0, r1 * r1, smoothstep(0.15, 0.85, fy));

    // Nyquist pixel-box-integrated scanline carrier (eliminates curved Moire rings)
    float scanStrength = smoothstep(1.8, 4.0, yScale);
    float lum = dot(col, float3(0.299, 0.587, 0.114));
    float bloom = lerp(0.42, 0.20, saturate(sqrt(lum)));
    float scanPhase = 6.2831853 * (py - 0.5);
    float s1 = Sinc(fwY);
    float s2 = Sinc(2.0 * fwY) * smoothstep(3.4, 5.5, yScale);
    float scanWave = 1.0 + scanStrength * bloom * (s1 * cos(scanPhase) + 0.18 * s2 * cos(2.0 * scanPhase));
    col *= max(scanWave, 0.22);

    // Physical-pixel-locked Aperture Grille RGB triad
    float pxCol = floor(uv.x * outSz.x + 0.001);
    float gx = fmod(pxCol, 3.0);
    float3 mask = float3(0.86, 0.86, 0.86);
    if (gx < 0.5)      mask.r = 1.12;
    else if (gx < 1.5) mask.g = 1.12;
    else               mask.b = 1.12;
    col *= lerp(float3(1.0, 1.0, 1.0), mask, smoothstep(1.6, 3.2, yScale) * 0.85);

    float2 vig = saturate(pos * (1.0 - pos) * 4.0);
    float vignette = sqrt(sqrt(max(vig.x * vig.y, 0.001)));
    col = sqrt(saturate(col * vignette * lerp(1.01, 1.06, scanStrength)));

    // RF static snow & impulse streaks (applied in gamma space like analog TV noise)
    float totalNoise = saturate(rfNoise * 0.75 + tuning * tuning * 0.45);
    if (totalNoise > 0.005)
    {
        float2 snowCoord = floor(uv * float2(src.x * 1.8, scanH * 1.4));
        float snow = Hash12(snowCoord + float2(phase * 17.3, phase * 9.7)) - 0.5;
        float streak = step(0.985 - totalNoise * 0.035, lineHash) * (Hash12(float2(snowCoord.x * 0.25, lineSeed + phase)) - 0.3);
        col += (snow * (0.14 * totalNoise) + streak * (0.16 * totalNoise));
    }

    col = saturate(col + humBar * 0.12 - (humBar * 0.06)) * maskEdge;
    return float4(col, 1.0);
}
