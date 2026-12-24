// Alternate SKYWAY surface. Pulse, scan lines and a world-space runway grid.
// Register sizes and field order must match Surface.hlsl.
cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 EyeTime;
    float4 SunAmbient;
    float4 SkyTop;
    float4 SkyBottom;
};
cbuffer ObjectData : register(b1)
{
    row_major float4x4 Model;
    float4 BaseColor;
    float4 Material;
};

struct Surface
{
    float4 position : SV_POSITION;
    float3 world : TEXCOORD0;
};

Surface VSMain(float3 position : POSITION)
{
    Surface output;
    float time = EyeTime.w;
    // Only the collectible cores have a nonzero vertex pulse.
    position *= 1 + Material.z * sin(time * Material.w);
    float4 world = mul(float4(position, 1), Model);
    world.y += Material.z * sin(3 * time + world.z);
    output.position = mul(world, ViewProjection);
    output.world = world.xyz;
    return output;
}

float4 PSMain(Surface input) : SV_TARGET
{
    float3 p = input.world;
    float3 n = normalize(cross(ddy(p), ddx(p)));
    float3 view = EyeTime.xyz - p;
    float3 base = BaseColor.rgb;
    float diffuse = saturate(dot(n, SunAmbient.xyz));
    float band = floor(diffuse * 3.99) / 3.0;
    float3 light = lerp(float3(.40, .24, .82), float3(1.26, .99, 1.05), band);
    float3 color = base * light + float3(.065, .015, .11);
    float rim = 1 - saturate(dot(n, normalize(view)));
    color += pow(rim, 3) * float3(.30, .49, .52);

    // Thin, anti-aliased lines at world-unit intervals, independent of triangle size.
    float2 edge = abs(frac(p.xz + .5) - .5) / max(fwidth(p.xz), .00001);
    float grid = 1 - smoothstep(.2, 1.2, min(edge.x, edge.y));
    float pulse = pow(saturate(cos(p.z * .65 + EyeTime.w * 2.5)), 12);
    if (abs(p.y) < .002 && n.y > .99)
    {
        color = lerp(float3(.075, .047, .21), float3(.20, .125, .44), base.b);
        color += grid * lerp(float3(.12, .22, .42), float3(.24, .84, 1), pulse);
        color += .15 * pulse * float3(.14, .51, 1);
    }
    if (base.g > base.r * 1.4 && BaseColor.a > 0)
        color = lerp(float3(.17, .06, .50), float3(.94, .37, .95), base.g * (.6 + .4 * band));
    if (base.r > .8 && base.g < .6)
        color = lerp(float3(.67, .05, .36), float3(1, .34, .56), diffuse);
    if (BaseColor.a == 0) color = base;
    if (Material.y > 0)
        color = base * (1.25 + pulse) + rim * float3(.65, .64, .14);
    float haze = 1 - exp(-SkyBottom.a * max(0, length(view) - 13));
    return float4(lerp(color, float3(.77, .72, 1), haze * BaseColor.a), 1);
}
