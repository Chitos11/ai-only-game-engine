cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 EyeTime;
    float4 SunAmbient;
    float4 SkyTop;
    float4 SkyBottom;
};

struct SkyVertex
{
    float4 position : SV_POSITION;
    float t : TEXCOORD0;
};

SkyVertex VSMain(uint id : SV_VertexID)
{
    float2 uv = float2((id << 1) & 2, id & 2);
    SkyVertex output;
    output.position = float4(uv * float2(2, -2) + float2(-1, 1), 0.99999, 1);
    output.t = uv.y;
    return output;
}

float4 PSMain(SkyVertex input) : SV_TARGET
{
    return float4(lerp(SkyTop.rgb, SkyBottom.rgb, input.t), 1);
}
