// Fast CRT Arcade PVM Shader (3-tap vertical Gaussian + Halation + Slot Mask) for WPF ps_3_0
sampler2D input : register(s0);
float2 SourceSize : register(c0);
float2 OutputSize : register(c1);

float2 Warp(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    p *= float2(1.0 + (p.y * p.y) * (1.0 / 32.0), 1.0 + (p.x * p.x) * (1.0 / 24.0));
    return p * 0.5 + 0.5;
}

float SharpX(float px, float srcW)
{
    float shifted = px - 0.5;
    float baseIdx = floor(shifted);
    float t = frac(shifted);
    float s = smoothstep(0.0, 1.0, saturate((t - 0.22) / 0.56));
    return saturate((baseIdx + 0.5 + s) / srcW);
}

float3 FetchScan(float sx, float rowIdx, float scanH)
{
    float y = saturate((rowIdx + 0.5) / scanH);
    float3 c = tex2D(input, float2(sx, y)).rgb;
    return c * c;
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 src = max(SourceSize, float2(1.0, 1.0));
    float2 outSz = max(OutputSize, float2(1.0, 1.0));
    float scanH = (src.y >= 440.0 && src.x >= src.y) ? src.y * 0.5 : src.y;

    float2 pos = Warp(uv);
    float2 edgeDist = min(pos, 1.0 - pos);
    float maskEdge = smoothstep(0.0, 0.010, edgeDist.x) * smoothstep(0.0, 0.012, edgeDist.y);

    float sx = SharpX(pos.x * src.x, src.x);
    float py = pos.y * scanH;
    float row = floor(py);
    float dstY = -(frac(py) - 0.5);

    float3 a = FetchScan(sx, row - 1.0, scanH);
    float3 b = FetchScan(sx, row,       scanH);
    float3 c = FetchScan(sx, row + 1.0, scanH);

    float yScale = outSz.y / scanH;
    float scanStrength = saturate((yScale - 1.2) / 1.5);
    float lumB = dot(b, float3(0.299, 0.587, 0.114));
    float scanHardness = lerp(-2.0, lerp(-10.2, -7.0, saturate(lumB)), scanStrength);

    float wa = exp2(scanHardness * (dstY - 1.0) * (dstY - 1.0));
    float wb = exp2(scanHardness * dstY * dstY);
    float wc = exp2(scanHardness * (dstY + 1.0) * (dstY + 1.0));
    float norm = max(wa + wb + wc, 0.001);
    float3 col = (a * wa + b * wb + c * wc) / lerp(norm, 1.0, scanStrength * 0.35);

    // Subtle phosphor halation derived cleanly from vertical neighbors
    col += (a + b + c) * (0.045 * scanStrength);

    // Staggered 2D arcade slot mask
    float2 fragCoord = uv * outSz;
    float rowMod = fmod(fragCoord.y, 4.0);
    float shift = (rowMod >= 2.0) ? 1.5 : 0.0;
    float x = fmod(fragCoord.x + shift, 3.0);

    float3 mask = float3(0.76, 0.76, 0.76);
    if (x < 1.0)      mask.r = 1.15;
    else if (x < 2.0) mask.g = 1.15;
    else              mask.b = 1.15;
    if (rowMod >= 3.2) mask *= 0.85;
    col *= lerp(float3(1.0, 1.0, 1.0), mask, scanStrength);

    float2 vig = saturate(pos * (1.0 - pos) * 4.0);
    float vignette = sqrt(sqrt(max(vig.x * vig.y, 0.001)));
    col *= vignette * lerp(1.04, 1.20, scanStrength) * maskEdge;

    return float4(sqrt(saturate(col)), 1.0);
}
