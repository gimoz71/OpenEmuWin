// 16-Tap Linear-Light Catmull-Rom Bicubic with Anti-Ringing for WPF ps_3_0 ShaderEffect
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);

float3 FetchLin(float xIdx, float yIdx, float2 src)
{
    float2 uv = (clamp(float2(xIdx, yIdx), float2(0.0, 0.0), src - 1.0) + 0.5) / src;
    float3 c = tex2D(input, uv).rgb;
    return c * c;
}

float3 CubicRow(float baseX, float yIdx, float w0, float w1, float w2, float w3, float2 src, out float3 c1Out, out float3 c2Out)
{
    float3 c0 = FetchLin(baseX - 1.0, yIdx, src);
    float3 c1 = FetchLin(baseX,       yIdx, src);
    float3 c2 = FetchLin(baseX + 1.0, yIdx, src);
    float3 c3 = FetchLin(baseX + 2.0, yIdx, src);
    c1Out = c1;
    c2Out = c2;
    return c0 * w0 + c1 * w1 + c2 * w2 + c3 * w3;
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 p = uv * src - 0.5;
    float2 i0 = floor(p);
    float2 t = p - i0;

    float2 t2 = t * t;
    float2 t3 = t2 * t;
    float2 w0 = -0.5 * t + t2 - 0.5 * t3;
    float2 w1 =  1.0 - 2.5 * t2 + 1.5 * t3;
    float2 w2 =  0.5 * t + 2.0 * t2 - 1.5 * t3;
    float2 w3 = -0.5 * t2 + 0.5 * t3;

    float3 a1, a2, b1, b2, c1, c2, d1, d2;
    float3 r0 = CubicRow(i0.x, i0.y - 1.0, w0.x, w1.x, w2.x, w3.x, src, a1, a2);
    float3 r1 = CubicRow(i0.x, i0.y,       w0.x, w1.x, w2.x, w3.x, src, b1, b2);
    float3 r2 = CubicRow(i0.x, i0.y + 1.0, w0.x, w1.x, w2.x, w3.x, src, c1, c2);
    float3 r3 = CubicRow(i0.x, i0.y + 2.0, w0.x, w1.x, w2.x, w3.x, src, d1, d2);

    float3 col = r0 * w0.y + r1 * w1.y + r2 * w2.y + r3 * w3.y;

    // 2x2 neighborhood anti-ringing clamp eliminates dark/bright halos around sharp text & HUD edges
    float3 mn = min(min(b1, b2), min(c1, c2));
    float3 mx = max(max(b1, b2), max(c1, c2));
    col = clamp(col, mn * 0.97, mx + (mx - mn) * 0.03);

    return float4(sqrt(saturate(col)), 1.0);
}
