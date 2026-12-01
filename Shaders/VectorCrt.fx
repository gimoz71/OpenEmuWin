// Vectrex X-Y Vector CRT Shader (Isotropic Electron-Beam Bloom + Curvature, NO scanlines/aperture grille)
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);
float4 TintColor : register(c2);

float2 Warp(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    p *= float2(1.0 + (p.y * p.y) * (1.0 / 40.0), 1.0 + (p.x * p.x) * (1.0 / 36.0));
    return p * 0.5 + 0.5;
}

float SampleLuma(float2 uv)
{
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 0.0;
    float3 c = tex2D(input, uv).rgb;
    return max(c.r, max(c.g, c.b));
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 outSz = max(OutputSize, float2(1.0, 1.0));
    float2 pos = Warp(uv);

    // Anti-aliased rounded CRT bezel mask
    float2 edgeDist = min(pos, 1.0 - pos);
    float maskEdge = smoothstep(0.0, 0.008, edgeDist.x) * smoothstep(0.0, 0.008, edgeDist.y);

    // Crisp vector beam core
    float core = SampleLuma(pos);

    // Tight 4-tap isotropic inner glow
    float2 r1 = 1.6 / outSz;
    float innerGlow = (SampleLuma(pos + float2( r1.x, 0.0)) +
                       SampleLuma(pos + float2(-r1.x, 0.0)) +
                       SampleLuma(pos + float2(0.0,  r1.y)) +
                       SampleLuma(pos + float2(0.0, -r1.y))) * 0.25;

    // Wider 8-tap isotropic outer electron-beam halation (axial + diagonal)
    float2 r2 = 4.2 / outSz;
    float2 r2d = r2 * 0.7071;
    float outerGlow = (SampleLuma(pos + float2( r2.x,  0.0)) +
                       SampleLuma(pos + float2(-r2.x,  0.0)) +
                       SampleLuma(pos + float2( 0.0,   r2.y)) +
                       SampleLuma(pos + float2( 0.0,  -r2.y)) +
                       SampleLuma(pos + float2( r2d.x,  r2d.y)) +
                       SampleLuma(pos + float2(-r2d.x,  r2d.y)) +
                       SampleLuma(pos + float2( r2d.x, -r2d.y)) +
                       SampleLuma(pos + float2(-r2d.x, -r2d.y))) * 0.125;

    float3 tint = TintColor.rgb;
    float3 hotCoreColor = lerp(tint, float3(1.0, 1.0, 1.0), 0.74);

    // Combine hot beam core + phosphor bloom halo + subtle glass ambient glow
    float2 vig = pos * (1.0 - pos);
    float vignette = pow(saturate(vig.x * vig.y * 16.0), 0.14);

    float3 col = hotCoreColor * (core * 1.15)
               + tint * (innerGlow * 0.55 + outerGlow * 0.48)
               + tint * (0.014 * vignette);

    col *= maskEdge * lerp(0.82, 1.0, vignette);
    return float4(saturate(pow(max(col, 0.0001), 0.92)), 1.0);
}
