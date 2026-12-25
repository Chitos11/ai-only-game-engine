// SDL GPU uses set/space 2 for fragment textures and TEXCOORDn vertex attributes.
#ifdef SDL_GPU
Texture2D atlas : register(t0, space2);
SamplerState atlasSampler : register(s0, space2);
#define POS TEXCOORD0
#define UV TEXCOORD1
#define TINT TEXCOORD2
#else
Texture2D atlas : register(t0);
SamplerState atlasSampler : register(s0);
#define POS POSITION
#define UV TEXCOORD0
#define TINT COLOR0
#endif

struct Pixel
{
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD0;
    float4 tint : COLOR0;
};

Pixel VSMain(float2 position : POS, float2 uv : UV, float4 tint : TINT)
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
