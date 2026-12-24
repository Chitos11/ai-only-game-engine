using System.Numerics;
using Engine.ThreeD;
using Engine.Direct3D11;

namespace Engine.Windows.Tests;

public sealed class ShaderTests
{
    private static Camera3D Camera => new(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, MathF.PI / 2, .1f, 40);
    private static Matrix4x4 At(float z) => Matrix4x4.CreateTranslation(0, 0, z);

    [Fact]
    public void WarpDepthProjectionCullAndReadbackRespectOddRowWidths()
    {
        using var gpu = new ShaderRenderer3D(91, 73, ShaderDriver.Warp) { CullBackFaces = true };
        IRenderer3D renderer = gpu;
        Assert.NotEmpty(gpu.Adapter);
        Assert.Throws<InvalidOperationException>(() => renderer.Draw(Mesh3D.Box, At(-3), 0));
        renderer.Begin(Camera, 0x123456, 0x123456);
        renderer.Draw(Mesh3D.Box, At(-3), 0xff4720, false);
        renderer.Draw(Mesh3D.Box, At(-6), 0x00ee34, false);
        var first = renderer.Pixels.ToArray();
        Assert.Equal(91 * 73, first.Length);
        Assert.Equal(0x123456, first[^1] & 0xffffff);
        Assert.Equal(0xff4720, first[36 * 91 + 45] & 0xffffff);
        Assert.InRange(first.Count(c => (c & 0xffffff) == 0xff4720), 175, 256);
        renderer.Begin(Camera, 0x123456, 0x123456);
        renderer.Draw(Mesh3D.Box, At(-6), 0x00ee34, false);
        renderer.Draw(Mesh3D.Box, At(-3), 0xff4720, false);
        Assert.True(renderer.Pixels.SequenceEqual(first));
        renderer.Begin(Camera, 0x000000, 0xffffff);
        Assert.True((renderer.Pixels[0] & 255) < 5 && (renderer.Pixels[^1] & 255) > 250);
        Assert.Equal(renderer.Pixels[0], renderer.Pixels[90]);
        Assert.Equal(renderer.Pixels[^1], renderer.Pixels[^91]);
        Assert.InRange(renderer.Pixels[36 * 91] & 255, 127, 128);
    }

    [Fact]
    public void CustomVertexAndPixelProgramsExecuteAndFailedReplacementPreservesBoth()
    {
        using var gpu = new ShaderRenderer3D(100, 80, ShaderDriver.Warp);
        const string program = """
            cbuffer Frame : register(b0) { row_major float4x4 ViewProjection; float4 EyeTime; };
            cbuffer ObjectData : register(b1) { row_major float4x4 Model; float4 BaseColor; float4 Material; };
            float4 VSMain(float3 p : POSITION) : SV_POSITION {
                float4 clip = mul(mul(float4(p, 1), Model), ViewProjection);
                clip.x += 0.5 * clip.w;
                return clip;
            }
            float4 PSMain() : SV_TARGET { return float4(Material.x, EyeTime.w, 0, 1); }
            """;
        gpu.SetShader(program, "offset.hlsl");
        var failure = Assert.Throws<InvalidDataException>(() => gpu.SetShader("syntax error", "broken.hlsl"));
        Assert.Contains("broken.hlsl", failure.Message);
        Assert.Contains("VSMain", failure.Message);
        var pixelFailure = Assert.Throws<InvalidDataException>(() =>
            gpu.SetShader(program.Replace("PSMain", "OtherName"), "pixel.hlsl"));
        Assert.Contains("PSMain", pixelFailure.Message);
        gpu.TimeSeconds = 1;
        gpu.Material = new(.5f, 0, 0, 0);
        gpu.Begin(Camera, 0, 0);
        gpu.Draw(Mesh3D.Box, At(-3), 0xffffff);
        Assert.Equal(0x80ff00, gpu.Pixels[40 * 100 + 75] & 0xffffff);
        Assert.Equal(0, gpu.Pixels[40 * 100 + 50] & 0xffffff);
        gpu.ReleaseMesh(Mesh3D.Box);
        gpu.Begin(Camera, 0, 0);
        gpu.Draw(Mesh3D.Box, At(-3), 0xffffff);
        Assert.Equal(0x80ff00, gpu.Pixels[40 * 100 + 75] & 0xffffff);
        gpu.Dispose();
        Assert.Throws<ObjectDisposedException>(() => gpu.Begin(Camera, 0, 0));
    }

    [Fact]
    public void DefaultShaderUsesWorldSpaceFaceNormalsAndAmbientLighting()
    {
        using var gpu = new ShaderRenderer3D(32, 32, ShaderDriver.Warp) { Ambient = .2f };
        gpu.LightDirection = Vector3.UnitZ;
        gpu.Begin(Camera, 0, 0);
        gpu.Draw(Mesh3D.Box, At(-2), 0xffffff);
        Assert.Equal(255, gpu.Pixels[16 * 32 + 16] & 255);
        gpu.LightDirection = -Vector3.UnitZ;
        gpu.Begin(Camera, 0, 0);
        gpu.Draw(Mesh3D.Box, At(-2), 0xffffff);
        Assert.Equal(51, gpu.Pixels[16 * 32 + 16] & 255);
    }
}
