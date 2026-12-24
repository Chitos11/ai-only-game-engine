cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 EyeTime;
    float4 SunAmbient;
    float4 SkyTop;
    float4 SkyBottom;
};

float4 VSMain(uint id : SV_VertexID, out float t : TEXCOORD0) : SV_POSITION
{
    float2 uv = float2((id << 1) & 2, id & 2);
    t = uv.y;
    return float4(uv * float2(2, -2) + float2(-1, 1), 0.99999, 1);
}

float4 PSMain(float t : TEXCOORD0) : SV_TARGET
{
    return float4(lerp(SkyTop.rgb, SkyBottom.rgb, t), 1);
}
