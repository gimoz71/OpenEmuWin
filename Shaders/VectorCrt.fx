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
    float3 c = tex2D(input, uv).rgb;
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

    float4 center = SampleVec(pos);
    float2 step1 = (1.15 + max(0.0, beamW - 1.0) * 1.15) / outSz;
    float4 nT = SampleVec(pos + float2(0.0, -step1.y));
    float4 nB = SampleVec(pos + float2(0.0,  step1.y));
    float4 nL = SampleVec(pos + float2(-step1.x, 0.0));
    float4 nR = SampleVec(pos + float2( step1.x, 0.0));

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
    float4 ig1 = SampleVec(pos + float2( rInner.x, 0.0));
    float4 ig2 = SampleVec(pos + float2(-rInner.x, 0.0));
    float4 ig3 = SampleVec(pos + float2(0.0,  rInner.y));
    float4 ig4 = SampleVec(pos + float2(0.0, -rInner.y));
    float4 innerAvg = (ig1 + ig2 + ig3 + ig4) * 0.25;

    float2 rOuter = (5.2 * glowSpread) / outSz;
    float2 rOuterD = rOuter * 0.7071;
    float4 og = (SampleVec(pos + float2( rOuter.x,  0.0)) +
                 SampleVec(pos + float2(-rOuter.x,  0.0)) +
                 SampleVec(pos + float2( 0.0,   rOuter.y)) +
                 SampleVec(pos + float2( 0.0,  -rOuter.y)) +
                 SampleVec(pos + float2( rOuterD.x,  rOuterD.y)) +
                 SampleVec(pos + float2(-rOuterD.x,  rOuterD.y)) +
                 SampleVec(pos + float2( rOuterD.x, -rOuterD.y)) +
                 SampleVec(pos + float2(-rOuterD.x, -rOuterD.y))) * 0.125;

    // Organic X-Y phosphor redraw flicker (global refresh beat + subtle beam-travel ripple)
    float fGlobal = 0.52 * sin(phase * 2.13) + 0.33 * sin(phase * 3.47 + 1.1) + 0.15 * sin(phase * 5.21 + 2.3);
    float fSpatial = 0.35 * sin(pos.y * 19.0 + pos.x * 13.0 + phase * 4.3);
    float flickerMul = 1.0 - beamFlicker * (0.21 * saturate(0.5 + 0.5 * (fGlobal + fSpatial)));

    float2 vig = pos * (1.0 - pos);
    float vignette = pow(saturate(vig.x * vig.y * 16.0), 0.14);

    float3 col;
    if (isColor)
    {
        float3 normCoreTint = coreRgb / max(max(coreRgb.r, max(coreRgb.g, coreRgb.b)), 0.001);
        float3 hotCoreColor = lerp(normCoreTint, float3(1.0, 1.0, 1.0), 0.56 * saturate(coreLuma));
        float3 scaledCore = hotCoreColor * (coreLuma * lerp(1.12, 1.32, saturate(beamW - 0.5)));
        float3 halo = (innerAvg.rgb * 0.85 + og.rgb * 0.72) * beamGlow;
        col = scaledCore + halo + float3(0.010, 0.012, 0.016) * vignette;
    }
    else
    {
        float3 tint = TintColor.rgb;
        float3 hotCoreColor = lerp(tint, float3(1.0, 1.0, 1.0), 0.68);
        col = hotCoreColor * (coreLuma * lerp(1.12, 1.30, saturate(beamW - 0.5)))
            + tint * ((innerAvg.w * 0.80 + og.w * 0.68) * beamGlow)
            + tint * (0.014 * vignette);
    }

    col *= flickerMul * maskEdge * lerp(0.84, 1.0, vignette);
    return float4(saturate(pow(max(col, 0.0001), 0.92)), 1.0);
}
