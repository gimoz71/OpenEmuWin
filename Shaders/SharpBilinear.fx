// Sharp Bilinear (Linear-Light Anti-Shimmer Pixel Art Upscaler) for WPF ps_3_0 ShaderEffect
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
    float2 scale = max(outSz / src, float2(1.0, 1.0));

    float2 p = uv * src - 0.5;
    float2 i0 = floor(p);
    float2 f = p - i0;

    // Transition strictly across the 1-output-pixel seam centered at boundary f = 0.5
    float2 w = smoothstep(0.0, 1.0, saturate((f - 0.5) * scale + 0.5));

    float3 c00 = FetchLin(i0, src);
    float3 c10 = FetchLin(i0 + float2(1.0, 0.0), src);
    float3 c01 = FetchLin(i0 + float2(0.0, 1.0), src);
    float3 c11 = FetchLin(i0 + float2(1.0, 1.0), src);

    float3 top = lerp(c00, c10, w.x);
    float3 bot = lerp(c01, c11, w.x);
    return float4(sqrt(saturate(lerp(top, bot, w.y))), 1.0);
}
