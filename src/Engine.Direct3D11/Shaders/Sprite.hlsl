Texture2D atlas : register(t0);
SamplerState atlasSampler : register(s0);

struct Pixel
{
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD0;
    float4 tint : COLOR0;
};

Pixel VSMain(float2 position : POSITION, float2 uv : TEXCOORD0, float4 tint : COLOR0)
{
    Pixel result;
    result.position = float4(position, 0, 1);
    result.uv = uv;
    result.tint = tint;
    return result;
}

float4 PSMain(Pixel input) : SV_TARGET
{
    return atlas.Sample(atlasSampler, input.uv) * input.tint;
}
