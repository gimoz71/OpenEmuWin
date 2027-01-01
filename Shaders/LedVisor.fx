// Virtual Boy Red LED Visor Shader (224-LED Oscillating Mirror Micro-Pitch + Pure Monochrome LED Core) for WPF ps_3_0
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 outSz = max(OutputSize, float2(1.0, 1.0));

    // Snap to exact native LED diode (384x224) so blacks stay 100% jet-black with zero bleed
    float2 snappedUv = (clamp(floor(uv * src), float2(0.0, 0.0), src - 1.0) + 0.5) / src;
    float3 col = tex2D(input, snappedUv).rgb;

    // Anti-aliased micro-gap between physical LED diodes (slightly stronger vertically between the 224 LEDs)
    float scale = min(outSz.x / src.x, outSz.y / src.y);
    float effect = smoothstep(1.6, 3.4, scale);

    float2 cell = frac(uv * src);
    float2 border = clamp((src / outSz) * float2(1.20, 1.55), 0.07, 0.28);

    float gx = smoothstep(0.0, border.x, cell.x) * smoothstep(0.0, border.x, 1.0 - cell.x);
    float gy = smoothstep(0.0, border.y, cell.y) * smoothstep(0.0, border.y, 1.0 - cell.y);

    // Subtle rounded LED diode hotspot in the center of each lit pixel
    float2 centered = (cell - 0.5) * 2.0;
    float dotCore = saturate(1.0 - dot(centered, centered) * 0.20);

    // Stronger gap vertically (real 224-LED array pitch), finer gap horizontally (oscillating mirror sweep)
    float maskX = lerp(0.84, 1.0, gx);
    float maskY = lerp(0.62, 1.0, gy);
    float ledGrid = lerp(1.0, maskX * maskY * (0.94 + 0.14 * dotCore), effect);

    // Subtle optical brightness compensation for the dark inter-LED spacing
    col *= ledGrid * lerp(1.0, 1.12, effect);
    return float4(saturate(col), 1.0);
}
