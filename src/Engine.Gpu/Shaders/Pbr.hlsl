// glTF metallic-roughness. Colour maps are sampled through sRGB views.
// The other three maps contain linear data, including their mip levels.
Texture2D albedoMap : register(t0, space2);
Texture2D metalMap : register(t1, space2);
Texture2D normalMap : register(t2, space2);
Texture2D occlusionMap : register(t3, space2);
Texture2D emissionMap : register(t4, space2);
SamplerState albedoSampler : register(s0, space2);
SamplerState metalSampler : register(s1, space2);
SamplerState normalSampler : register(s2, space2);
SamplerState occlusionSampler : register(s3, space2);
SamplerState emissionSampler : register(s4, space2);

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
    row_major float4x4 NormalMatrix;
    float4 BaseColor;
    float4 EmissionCutoff;
    float4 Factors; // metallic, roughness, normal scale, occlusion strength
    float4 Flags;   // lit, normal map, double sided, sign of determinant
};

struct Pixel
{
    float4 position : SV_POSITION;
    float3 world : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float4 tangent : TEXCOORD2;
    float2 uv : TEXCOORD3;
    float4 color : TEXCOORD4;
};

Pixel VSMain(float3 pos : TEXCOORD0, float3 n : TEXCOORD1, float4 tangent : TEXCOORD2,
             float2 uv : TEXCOORD3, float4 color : TEXCOORD4)
{
    Pixel output;
    float4 world = mul(float4(pos, 1), Model);
    output.position = mul(world, ViewProjection);
    output.world = world.xyz;
    output.normal = mul(n, (float3x3)NormalMatrix);
    output.tangent = float4(mul(tangent.xyz, (float3x3)Model), tangent.w * Flags.w);
    output.uv = uv;
    output.color = color;
    return output;
}

float3 linearRGB(float3 c)
{
    return lerp(c / 12.92, pow((c + 0.055) / 1.055, 2.4), step(0.04045, c));
}

float3 srgb(float3 c)
{
    c = saturate(c);
    return lerp(12.92 * c, 1.055 * pow(c, 1.0 / 2.4) - 0.055, step(0.0031308, c));
}

float3 mappedNormal(Pixel p, bool front, float3 sampleNormal)
{
    float3 dx = ddx(p.world), dy = ddy(p.world);
    float2 tx = ddx(p.uv), ty = ddy(p.uv);
    float3 n = dot(p.normal, p.normal) > 1e-12 ? normalize(p.normal) :
               normalize(cross(dy, dx)) * (front ? 1 : -1);
    if (Flags.y > 0)
    {
        float3 t = p.tangent.xyz;
        float handedness = p.tangent.w;
        if (handedness == 0)
        {
            float det = tx.x * ty.y - tx.y * ty.x;
            // Solve dP = T du + B dv. Keep the sign for reflected UVs and instances.
            t = (dx * ty.y - dy * tx.y) * sign(det);
            float3 b = (dy * tx.x - dx * ty.x) * sign(det);
            // glTF normal maps use +Y up with V increasing down the image.
            // The bitangent follows -dP/dv, including mirrored UV islands.
            handedness = -sign(dot(cross(n, t), b));
        }
        t -= n * dot(n, t);
        if (handedness != 0 && dot(t,t) > 1e-20)
        {
            t = normalize(t);
            float3 b = handedness * cross(n, t);
            float3 m = (sampleNormal * 2 - 1) * float3(Factors.zz, 1);
            if (dot(m,m) > 0) n = normalize(t*m.x + b*m.y + n*m.z);
        }
    }
    return !front && Flags.z > 0 ? -n : n;
}

float smith(float cosine, float a2)
{
    return 2 * cosine / (cosine + sqrt(a2 + (1 - a2)*cosine*cosine));
}

#ifdef SDL_SHADOWS
#define PBR_SHADOW
#include "Sun.hlsli"
#endif

float4 PSMain(Pixel p, bool front : SV_IsFrontFace) : SV_TARGET
{
    float4 base = BaseColor * p.color * albedoMap.Sample(albedoSampler, p.uv);
    float2 mr = metalMap.Sample(metalSampler, p.uv).bg * Factors.xy;
    float3 n = mappedNormal(p, front, normalMap.Sample(normalSampler, p.uv).rgb);
    float ao = lerp(1, occlusionMap.Sample(occlusionSampler, p.uv).r, Factors.w);
    float3 emission = EmissionCutoff.rgb * emissionMap.Sample(emissionSampler, p.uv).rgb;
#ifdef SDL_SHADOWS
    float3 face = normalize(cross(ddy(p.world), ddx(p.world)));
#endif
    clip(base.a - EmissionCutoff.w);
    if (Flags.x == 0) return float4(srgb(base.rgb), 1);

    float3 delta = EyeTime.xyz - p.world;
    float3 v = normalize(delta), l = SunAmbient.xyz, h = normalize(l + v);
    float nv = max(0.0001, saturate(dot(n,v))), nl = saturate(dot(n,l)), nh = saturate(dot(n,h));
    float rough = max(mr.y, 0.045);
    float a = rough*rough, a2 = a*a;
    float3 f0 = lerp(0.04, base.rgb, mr.x);
    // Cook-Torrance with GGX distribution, Smith masking and Schlick Fresnel.
    // Pi units of normal incident light cancel the 1/pi of Lambert and GGX.
    float denom = (1-nh*nh) + nh*nh*a2;
    float distribution = a2 / (denom*denom);
    float3 f = f0 + (1-f0)*pow(1-saturate(dot(v,h)), 5);
    float3 diffuse = base.rgb*(1-mr.x);
    float3 direct = diffuse*nl + distribution*smith(nv,a2)*smith(nl,a2)*f/(4*nv);

#ifdef SDL_SHADOWS
    direct *= sunlight(p.world, face);
#endif

    // Schlick with the roughness limit from LearnOpenGL, PBR / IBL / Diffuse irradiance.
    // Our two-colour sky approximation widens the reflection towards its mean
    // (height *= 1-roughness) and retains half its intensity at full roughness.
    float3 grazing = max(1-rough, f0);
    float3 fresnel = f0 + (grazing-f0)*pow(1-nv, 5);
    float height = reflect(-v,n).y * (1-rough);
    float3 top = linearRGB(SkyTop.rgb), bottom = linearRGB(SkyBottom.rgb);
    float3 reflected = lerp(bottom, top, .5 + .5*height)*fresnel*(1-.5*rough);
    float3 result = lerp(direct, (diffuse + reflected)*ao, SunAmbient.w) + emission;
    float fog = 1 - exp(-SkyBottom.a * max(0, length(delta)-12));
    return float4(srgb(lerp(result, lerp(top, bottom, .45), fog)), 1);
}
