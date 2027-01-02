// Included only in the two SDL receiver pixel shaders.
#ifdef PBR_SHADOW
Texture2D<float> sunDepth : register(t5, space2);
SamplerComparisonState sunCompare : register(s5, space2);
#else
Texture2D<float> sunDepth : register(t0, space2);
SamplerComparisonState sunCompare : register(s0, space2);
#endif

cbuffer Shadow : register(b2, space3)
{
    row_major float4x4 LightProjection;
    float4 ShadowSettings; // world units per texel, inverse resolution, distance, time
};

float sunlight(float3 world, float3 face)
{
    float range = length(world - EyeTime.xyz) / ShadowSettings.z;
    if (range >= 1) return 1;
    // Point the geometric normal towards the sun regardless of winding or normal maps.
    if (dot(face, SunAmbient.xyz) < 0) face = -face;
    // Cover the diagonal taps and their bilinear footprint at grazing angles.
    float3 shifted = world + face * (2.25 * ShadowSettings.x);
    float3 p = mul(float4(shifted, 1), LightProjection).xyz;
    float2 uv = p.xy * float2(.5, -.5) + .5;
    if (saturate(p.z) != p.z || any(saturate(uv) != uv)) return 1;
    float visibility = 0;
    [unroll] for (int y = -1; y <= 1; ++y)
    [unroll] for (int x = -1; x <= 1; ++x)
        visibility += sunDepth.SampleCmpLevelZero(sunCompare, uv + float2(x, y) * ShadowSettings.y,
                                                  p.z - .5 * ShadowSettings.y);
    return lerp(visibility / 9, 1, saturate((range - .9) * 10));
}
