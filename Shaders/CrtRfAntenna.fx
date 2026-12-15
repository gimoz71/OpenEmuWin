// RF Coaxial Antenna TV CRT Shader (NTSC/PAL RF modulator: YIQ chroma bleed, dot crawl, multipath ghost, RF snow, tuning drift + CRT scanlines)
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);
float3 BeamSettings : register(c3); // x = TuningDrift [0..1], y = RfNoise [0..1], z = ChromaGhost [0..1]
float FlickerPhase : register(c4);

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

float3 SampleRfLine(float2 uv, float rowIdx, float scanH, float srcW, float tuning, float chromaGhost, float phase)
{
    float y = saturate((rowIdx + 0.5) / scanH);
    float2 p = float2(uv.x, y);

    float3 cCenter = tex2D(input, p).rgb;
    float3 yiq = RgbToYiq(cCenter);

    // 1. Chroma bleed (limited RF chroma bandwidth) + subtle dot-crawl modulation
    float bleedSpan = (1.35 + chromaGhost * 2.40 + tuning * 1.40) / srcW;
    float3 yiqL = RgbToYiq(tex2D(input, float2(saturate(p.x - bleedSpan), p.y)).rgb);
    float3 yiqR = RgbToYiq(tex2D(input, float2(saturate(p.x + bleedSpan), p.y)).rgb);

    float chromaMix = saturate(0.25 + chromaGhost * 0.65);
    yiq.yz = lerp(yiq.yz, (yiqL.yz + yiq.yz * 2.0 + yiqR.yz) * 0.25, chromaMix);

    // Luma/chroma crosstalk ("dot crawl" / rainbow fringe on sharp horizontal edges)
    float edgeH = abs(yiqL.x - yiqR.x);
    float crawlOsc = sin(p.x * srcW * 3.14159 + rowIdx * 2.094 + phase * 5.2);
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
        float3 gCol = tex2D(input, float2(saturate(p.x - ghostOffset), p.y)).rgb;
        rgb = lerp(rgb, rgb + gCol * 0.55, ghostAmt);
    }

    return saturate(rgb);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 outSz = max(OutputSize, float2(1.0, 1.0));
    float scanH = (src.y >= 440.0 && src.x >= src.y) ? src.y * 0.5 : src.y;

    float tuning = saturate(BeamSettings.x);
    float rfNoise = saturate(BeamSettings.y);
    float chromaGhost = saturate(BeamSettings.z);
    float phase = FlickerPhase;

    float2 pos = Warp(uv);
    float2 edgeDist = min(pos, 1.0 - pos);
    float maskEdge = smoothstep(0.0, 0.006, edgeDist.x) * smoothstep(0.0, 0.008, edgeDist.y);

    // Horizontal sync jitter & subtle RF hum-bar when mistuned
    float lineSeed = floor(pos.y * scanH);
    float lineHash = Hash12(float2(lineSeed, floor(phase * 12.0)));
    float hJitter = ((lineHash - 0.5) * 2.0) * (tuning * tuning * 2.4 / src.x);
    float humWave = sin(pos.y * 12.566 - phase * 2.3) * 0.5 + 0.5;
    float humBar = (humWave * humWave) * (tuning * 0.11 + rfNoise * 0.03);

    float2 rfPos = float2(saturate(pos.x + hJitter), pos.y);
    float py = rfPos.y * scanH;
    float row = floor(py);
    float dstY = -(frac(py) - 0.5);

    // 3-tap vertical CRT scanline integration with full RF modulation on center row
    float3 b = SampleRfLine(rfPos, row, scanH, src.x, tuning, chromaGhost, phase);
    float3 a = tex2D(input, float2(rfPos.x, saturate((row - 0.5) / scanH))).rgb;
    float3 c = tex2D(input, float2(rfPos.x, saturate((row + 1.5) / scanH))).rgb;

    a *= a;
    b *= b;
    c *= c;

    float yScale = outSz.y / scanH;
    float scanStrength = saturate((yScale - 1.2) / 1.5);
    float lumB = dot(b, float3(0.299, 0.587, 0.114));
    float scanHardness = lerp(-1.8, lerp(-8.2, -5.6, saturate(lumB)), scanStrength);

    float wa = exp2(scanHardness * (dstY - 1.0) * (dstY - 1.0));
    float wb = exp2(scanHardness * dstY * dstY);
    float wc = exp2(scanHardness * (dstY + 1.0) * (dstY + 1.0));
    float norm = max(wa + wb + wc, 0.001);
    float3 col = (a * wa + b * wb + c * wc) / lerp(norm, 1.0, scanStrength * 0.35);

    // Aperture Grille RGB triad
    float gx = fmod(uv.x * outSz.x, 3.0);
    float3 mask = float3(0.78, 0.78, 0.78);
    if (gx < 1.0)      mask.r = 1.14;
    else if (gx < 2.0) mask.g = 1.14;
    else               mask.b = 1.14;
    col *= lerp(float3(1.0, 1.0, 1.0), mask, scanStrength);

    float2 vig = saturate(pos * (1.0 - pos) * 4.0);
    float vignette = sqrt(sqrt(max(vig.x * vig.y, 0.001)));
    col = sqrt(saturate(col * vignette * lerp(1.04, 1.18, scanStrength)));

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
