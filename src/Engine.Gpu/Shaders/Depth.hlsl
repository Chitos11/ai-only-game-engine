cbuffer Shadow : register(b0)
{
    row_major float4x4 LightProjection;
    float4 ShadowSettings; // world units per texel, inverse resolution, distance, time
};

cbuffer ObjectData : register(b1)
{
    row_major float4x4 Model;
    float4 BaseColor;
    float4 Material; // MASK cutoff in x, mesh pulse scale and angular speed in zw
};

struct Vertex
{
    float3 position : TEXCOORD0;
#ifdef MASK
    float2 uv : TEXCOORD1;
    float4 color : TEXCOORD2;
#endif
};

struct Pixel
{
    float4 position : SV_POSITION;
    float depth : TEXCOORD2;
#ifdef MASK
    float2 uv : TEXCOORD0;
    float2 alphaCutoff : TEXCOORD1;
#endif
};

Pixel VSMain(Vertex input)
{
    Pixel output;
    float wave = sin(ShadowSettings.w * Material.w);
    float4 world = mul(float4(input.position * (1 + Material.z * wave), 1), Model);
    output.position = mul(world, LightProjection);
    // Orthographic projection (w=1). Keep the entire primitive in the clip
    // volume and interpolate its original plane before clamping the depth.
    output.depth = output.position.z;
    output.position.z = 0.5;
#ifdef MASK
    output.uv = input.uv;
    output.alphaCutoff = float2(BaseColor.a * input.color.a, Material.x);
#endif
    return output;
}

#ifdef MASK
Texture2D albedoMap : register(t0, space2);
SamplerState albedoSampler : register(s0, space2);
#endif

float PSMain(Pixel p) : SV_Depth
{
#ifdef MASK
    clip(p.alphaCutoff.x * albedoMap.Sample(albedoSampler, p.uv).a - p.alphaCutoff.y);
#endif
    return saturate(p.depth);
}
