// Handheld LCD Subpixel Dot-Matrix Shader (Crisp Classic Dot-Matrix + Linear-Light HiRes Scaling) for WPF ps_3_0 ShaderEffect
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);

float3 FetchLin(float2 idx, float2 src)
{
    float2 uv = (clamp(idx, float2(0.0, 0.0), src - 1.0) + 0.5) / src;
    float3 c = tex2D(input, uv).rgb;
    return c * c;
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 outSz = max(OutputSize, float2(1.0, 1.0));

    // Preserve 2x/hi-res 3D detail cleanly on PSP (960x544) while snapping pixels on classic dot-matrix handhelds (<=480w)
    float isHiRes = step(480.5, src.x);

    float2 snappedUv = (clamp(floor(uv * src), float2(0.0, 0.0), src - 1.0) + 0.5) / src;
    float3 snappedCol = tex2D(input, snappedUv).rgb;

    float2 p = uv * src - 0.5;
    float2 i0 = floor(p);
    float2 f = p - i0;
    float3 c00 = FetchLin(i0, src);
    float3 c10 = FetchLin(i0 + float2(1.0, 0.0), src);
    float3 c01 = FetchLin(i0 + float2(0.0, 1.0), src);
    float3 c11 = FetchLin(i0 + float2(1.0, 1.0), src);
    float3 linearCol = sqrt(saturate(lerp(lerp(c00, c10, f.x), lerp(c01, c11, f.x), f.y)));

    float3 col = lerp(snappedCol, linearCol, isHiRes);

    // Authentic physical LCD grid pitch (480x272 on 2x PSP, native on GB/GBA/GG/NDS)
    float2 gridSrc = lerp(src, src * 0.5, isHiRes);
    float scale = min(outSz.x / gridSrc.x, outSz.y / gridSrc.y);
    float effect = smoothstep(1.5, 3.2, scale);
    float subpixelEffect = smoothstep(2.4, 4.4, scale);

    // Position inside current LCD pixel cell [0..1]
    float2 cell = frac(uv * gridSrc);
    float2 border = clamp(gridSrc / outSz * 1.35, 0.06, 0.28);

    // Smooth inter-pixel grid lines
    float gx = smoothstep(0.0, border.x, cell.x) * smoothstep(0.0, border.x, 1.0 - cell.x);
    float gy = smoothstep(0.0, border.y, cell.y) * smoothstep(0.0, border.y, 1.0 - cell.y);
    float grid = lerp(1.0, lerp(0.74, 1.0, gx * gy), effect);

    // Subtle RGB vertical subpixel triad inside each cell (scaled at higher magnification to prevent low-scale Moire)
    float3 rawSubpixel = float3(0.92, 0.92, 0.92);
    if (cell.x < 0.333)      rawSubpixel.r = 1.08;
    else if (cell.x < 0.666) rawSubpixel.g = 1.08;
    else                     rawSubpixel.b = 1.08;
    float3 subpixel = lerp(float3(1.0, 1.0, 1.0), rawSubpixel, subpixelEffect);

    // Slight backlit IPS contrast boost
    col = col * subpixel * grid * lerp(1.0, 1.08, effect);
    return float4(saturate(col), 1.0);
}
