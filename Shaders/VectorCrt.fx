// Vector X-Y CRT Shader (Vectrex + MAME Vector Arcade: Color RGB & Monochrome Phosphor)
// Supports Subpixel-to-Wide Beam Width, Adjustable Electron-Beam Glow, Organic Flicker & Curvature.
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);
float4 TintColor : register(c2);     // rgb = phosphor tint, a >= 0.5 => Full Color RGB X-Y mode
float3 BeamSettings : register(c3);  // x = BeamWidth [0.35..2.50], y = Glow [0..2], z = Flicker [0..1]
float FlickerPhase : register(c4);   // frame phase in radians

float2 Warp(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    p *= float2(1.0 + (p.y * p.y) * (1.0 / 40.0), 1.0 + (p.x * p.x) * (1.0 / 36.0));
    return p * 0.5 + 0.5;
}

float4 SampleVec(float2 uv)
{
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return float4(0.0, 0.0, 0.0, 0.0);
    // Black-floor clamp: eliminate 8-bit core/backdrop residue (<= 4/255) before Glow/Bloom to prevent dark banding
    float3 c = max(0.0, tex2D(input, uv).rgb - (4.0 / 255.0)) * (255.0 / 251.0);
    float l = max(c.r, max(c.g, c.b));
    return float4(c, l);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 outSz = max(OutputSize, float2(1.0, 1.0));
    float2 pos = Warp(uv);

    float beamW = clamp(BeamSettings.x, 0.35, 2.50);
    float beamGlow = clamp(BeamSettings.y, 0.0, 2.0);
    float beamFlicker = clamp(BeamSettings.z, 0.0, 1.0);
    float phase = FlickerPhase;
    bool isColor = TintColor.a >= 0.5;

    // Anti-aliased rounded CRT bezel mask
    float2 edgeDist = min(pos, 1.0 - pos);
    float maskEdge = smoothstep(0.0, 0.008, edgeDist.x) * smoothstep(0.0, 0.008, edgeDist.y);

    // Analog deflection-coil micro-jitter along X-Y beam path (un-jittered pos preserved for bezel/vignette)
    float2 jitter = float2(sin(phase * 7.1 + pos.y * 17.0), cos(phase * 6.3 + pos.x * 19.0)) * (0.35 * beamFlicker / outSz);
    float2 beamPos = pos + jitter;

    float4 center = SampleVec(beamPos);
    float2 srcSz = max(SourceSize, float2(1.0, 1.0));
    float2 step1 = max((1.15 + max(0.0, beamW - 1.0) * 1.15) / outSz, 0.70 / srcSz);
    float4 nT = SampleVec(beamPos + float2(0.0, -step1.y));
    float4 nB = SampleVec(beamPos + float2(0.0,  step1.y));
    float4 nL = SampleVec(beamPos + float2(-step1.x, 0.0));
    float4 nR = SampleVec(beamPos + float2( step1.x, 0.0));

    // Continuous Beam Width:
    //  < 1.0: tightens Gaussian cross-section into crisp subpixel-thin filament
    //  > 1.0: smoothly widens electron beam via radial dilation
    float wideBlend = saturate((beamW - 1.0) / 1.50);
    float wideLuma = max(max(nT.w, nB.w), max(nL.w, nR.w));
    float3 wideRgb = max(max(nT.rgb, nB.rgb), max(nL.rgb, nR.rgb));

    float narrowFactor = saturate((1.0 - beamW) / 0.65);
    float sharpPow = lerp(1.0, 2.60, narrowFactor);
    float baseLuma = lerp(center.w, max(center.w, wideLuma), wideBlend * 0.90);
    float coreLuma = pow(max(baseLuma, 0.0001), sharpPow);
    if (narrowFactor > 0.01)
    {
        float nAvg = (nT.w + nB.w + nL.w + nR.w) * 0.25;
        coreLuma = saturate(coreLuma * lerp(1.0, 1.32, narrowFactor) - max(0.0, nAvg - center.w) * 0.42 * narrowFactor);
    }
    float3 baseRgb = lerp(center.rgb, max(center.rgb, wideRgb), wideBlend * 0.90);
    float3 coreRgb = pow(max(baseRgb, 0.0001), sharpPow) * lerp(1.0, 1.28, narrowFactor);

    // Tight 4-tap inner glow + wide 8-tap electron-beam halation scaled by BeamGlow
    float glowSpread = lerp(0.85, 1.45, saturate(beamGlow * 0.5));
    float2 rInner = (2.0 * glowSpread) / outSz;
    float4 ig1 = SampleVec(beamPos + float2( rInner.x, 0.0));
    float4 ig2 = SampleVec(beamPos + float2(-rInner.x, 0.0));
    float4 ig3 = SampleVec(beamPos + float2(0.0,  rInner.y));
    float4 ig4 = SampleVec(beamPos + float2(0.0, -rInner.y));
    float4 innerAvg = (ig1 + ig2 + ig3 + ig4) * 0.25;

    float2 rOuter = (5.2 * glowSpread) / outSz;
    float2 rOuterD = rOuter * 0.7071;
    float4 og = (SampleVec(beamPos + float2( rOuter.x,  0.0)) +
                 SampleVec(beamPos + float2(-rOuter.x,  0.0)) +
                 SampleVec(beamPos + float2( 0.0,   rOuter.y)) +
                 SampleVec(beamPos + float2( 0.0,  -rOuter.y)) +
                 SampleVec(beamPos + float2( rOuterD.x,  rOuterD.y)) +
                 SampleVec(beamPos + float2(-rOuterD.x,  rOuterD.y)) +
                 SampleVec(beamPos + float2( rOuterD.x, -rOuterD.y)) +
                 SampleVec(beamPos + float2(-rOuterD.x, -rOuterD.y))) * 0.125;

    // Asynchronous X-Y electron-beam redraw flicker (smooth continuous waves, no sawtooth edges or block grid):
    float tourOrder = pos.x * 1.37 + pos.y * 2.19 + 0.25 * sin(pos.x * 8.0 - pos.y * 6.0);
    float age = 0.5 - 0.5 * cos(6.28318 * (tourOrder - phase * 0.618034));
    float segShimmer = sin(phase * 5.73 + pos.x * 13.7 + pos.y * 19.3) * 0.5
                     + cos(phase * 4.11 - pos.x * 11.3 + pos.y * 15.1) * 0.5;
    float beamEnergy = 1.0 + beamFlicker * ((0.18 - 0.36 * age) + 0.12 * segShimmer);

    // Detect flat MAME artwork/backdrop pixels (surroundings lit AND no local vector luminance spike):
    // Vector beams spike sharply above their surroundings even on grey/olive roads, keeping full glow & flicker!
    float flatLit = smoothstep(0.12, 0.28, min(center.w, og.w));
    float vectorSpike = smoothstep(0.05, 0.16, center.w - og.w);
    float backdropMask = flatLit * (1.0 - vectorSpike);
    float effEnergy = lerp(beamEnergy, 1.0, backdropMask);

    float2 vig = pos * (1.0 - pos);
    float vignette = pow(saturate(vig.x * vig.y * 16.0), 0.14);

    float3 col;
    if (isColor)
    {
        float3 normCoreTint = coreRgb / max(max(coreRgb.r, max(coreRgb.g, coreRgb.b)), 0.001);
        float3 hotCoreColor = lerp(normCoreTint, float3(1.0, 1.0, 1.0), 0.56 * saturate(coreLuma));
        float3 scaledCore = hotCoreColor * (coreLuma * lerp(1.12, 1.32, saturate(beamW - 0.5)));
        float3 halo = (innerAvg.rgb * 0.85 + og.rgb * 0.72) * beamGlow;
        col = (scaledCore + halo) * effEnergy + float3(0.010, 0.012, 0.016) * vignette;
        float3 rawBackdrop = SampleVec(pos).rgb;
        col = lerp(col, rawBackdrop, backdropMask * 0.94);
    }
    else
    {
        float3 tint = TintColor.rgb;
        float3 hotCoreColor = lerp(tint, float3(1.0, 1.0, 1.0), 0.68);
        float3 scaledCore = hotCoreColor * (coreLuma * lerp(1.12, 1.30, saturate(beamW - 0.5)));
        float3 halo = tint * ((innerAvg.w * 0.80 + og.w * 0.68) * beamGlow);
        col = (scaledCore + halo) * effEnergy + tint * (0.014 * vignette);
        float3 rawBackdrop = SampleVec(pos).rgb;
        col = lerp(col, rawBackdrop, backdropMask * 0.94);
    }

    col *= maskEdge * lerp(lerp(0.84, 1.0, vignette), 1.0, backdropMask * 0.6);
    float outGamma = lerp(0.92, 1.0, backdropMask);
    return float4(saturate(pow(max(col, 0.0001), outGamma)), 1.0);
}
