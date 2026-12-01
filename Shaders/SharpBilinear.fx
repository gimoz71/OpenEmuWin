// Sharp Bilinear (Anti-Shimmer Pixel Art) Shader for WPF ps_3_0 ShaderEffect
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 outSz = max(OutputSize, float2(1.0, 1.0));

    float2 scale = max(outSz / src, float2(1.0, 1.0));
    float2 texel = uv * src;
    float2 texelCenter = floor(texel) + 0.5;
    float2 f = texel - floor(texel) - 0.5;

    // Anti-alias only the 1-output-pixel transition band between source texels
    float2 sharpF = clamp(f * scale, -0.5, 0.5);
    float2 sampleUv = (texelCenter + sharpF) / src;

    return tex2D(input, saturate(sampleUv));
}
