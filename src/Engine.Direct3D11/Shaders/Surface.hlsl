// SKYWAY and the built-in mesh shader share this editable HLSL contract.
// C# supplies row-major matrices. Use row vectors with mul(position, matrix).
cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 EyeTime;       // camera position, simulation seconds
    float4 SunAmbient;    // direction toward the light, ambient strength
    float4 SkyTop;
    float4 SkyBottom;     // alpha holds fog density
};

cbuffer ObjectData : register(b1)
{
    row_major float4x4 Model;
    float4 BaseColor;     // RGB, lighting enabled
    float4 Material;      // rim, emission, pulse scale, angular speed
};

struct Surface
{
    float4 position : SV_POSITION;
    float3 world : TEXCOORD0;
};

Surface VSMain(float3 position : POSITION)
{
    Surface output;
    float wave = sin(EyeTime.w * Material.w);
    float4 world = mul(float4(position * (1 + Material.z * wave), 1), Model);
    output.position = mul(world, ViewProjection);
    output.world = world.xyz;
    return output;
}

#ifdef SDL_SHADOWS
#include "Sun.hlsli"
#endif

float4 PSMain(Surface input, bool front : SV_IsFrontFace) : SV_TARGET
{
    float3 delta = EyeTime.xyz - input.world;
    // Derivatives give one face normal even with non-uniform model scaling.
    float3 n = normalize(cross(ddy(input.world), ddx(input.world)));
    if (!front) n = -n;
    float diffuse = saturate(dot(n, SunAmbient.xyz));
#ifdef SDL_SHADOWS
    diffuse *= sunlight(input.world, n);
#endif
    float light = lerp(SunAmbient.w, 1, diffuse);
    float3 color = BaseColor.rgb * (lerp(1, light, BaseColor.a) + Material.y);
    float rim = 1 - saturate(dot(n, normalize(delta)));
    color += Material.x * rim * rim * float3(0.65, 0.90, 1.0);
    float fog = BaseColor.a * (1 - exp(-SkyBottom.a * max(0, length(delta) - 12)));
    return float4(lerp(color, lerp(SkyTop.rgb, SkyBottom.rgb, 0.45), fog), 1);
}
