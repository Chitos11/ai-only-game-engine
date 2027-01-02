using System.Numerics;
using Engine.Gpu;
using Engine.Models;
using Engine.Rendering;
using Engine.ThreeD;

internal static class SceneChecks
{
    const int Size = ScenePixels.Size;
    internal static readonly Camera3D Camera = new(new(0, 0, 6), Vector3.Zero, Vector3.UnitY, MathF.PI / 2);
    internal static readonly Mesh3D Receiver = new([new(-8,-8,0), new(8,-8,0), new(8,8,0), new(-8,8,0)], [0,1,2, 0,2,3]);

    internal static void BeginShadow(IRenderer3D r, Vector3 sun, float distance)
    {
        r.Ambient = .25f;
        r.SunDirection = sun;
        r.ShadowDistance = distance;
        r.CullBackFaces = true;
        r.Material = default;
        r.TimeSeconds = MathF.PI / 2;
        r.Begin(Camera, 0, 0);
    }

    internal static readonly Vector3 Centre = new(0, 0, 2);
    internal static void Floor(IRenderer3D r) => r.Draw(Receiver, Matrix4x4.Identity, 0xffffff);
    internal static void Box(IRenderer3D r, Vector3 at, bool lit = true) =>
        r.Draw(Mesh3D.Box, Matrix4x4.CreateTranslation(at), 0x0000ff, lit);

    internal static void ShadowScene(IRenderer3D r)
    {
        Floor(r);
        Box(r, Centre);
    }

    internal static byte[] Shadow(FrameDevice device)
    {
        device.RegisterScene("scene", Size, Size, r =>
        {
            BeginShadow(r, new(1, 0, 1), 12);
            ShadowScene(r);
        });
        var frame = new Frame2D();
        frame.Begin(Size, Size);
        frame.Sprite("scene", new(0, 0, Size, Size), new(0, 0, Size, Size));
        frame.End();
        return device.Render(frame).Rgba;
    }

    internal static Func<bool, ScenePixels> Alternating(FrameDevice device, Model3D red, Model3D green, bool shadows)
    {
        bool readBack = false;
        device.RegisterScene("swatches", 300, 200, r =>
        {
            r.ShadowDistance = shadows ? 4 : 0;
            r.Ambient = 1;
            r.Begin(new(Vector3.UnitZ, Vector3.Zero, Vector3.UnitY, MathF.PI / 2), 0, 0);
            for (int i = 0; i < 600; i++)
            {
                var world = Matrix4x4.CreateScale(.048f) *
                    Matrix4x4.CreateTranslation((i % 30 - 14.5f) / 10, (9.5f - i / 30) / 10, 0);
                r.DrawModel(i % 2 == 0 ? red : green, world, lit: shadows);
            }
            if (readBack)
            {
                int before = device.SamplerSlots;
                if (r.Pixels.Length != 300 * 200 || device.SamplerSlots != before)
                    throw new InvalidDataException("Diagnostic pixels changed the display's sampler slots.");
            }
            // Adjacent instances share the same scene descriptors.
            r.DrawModel(green, Matrix4x4.CreateTranslation(10, 0, 0), lit: shadows);
            if (shadows) r.Draw(Mesh3D.Box, Matrix4x4.CreateTranslation(20, 0, 0), 0);
        });
        for (int i = 0; i < 8; ++i)
            device.RegisterImage($"icon{i}", 1, 1, [(byte)(i*30), 100, 250, 255]);
        var f = new Frame2D();
        f.Begin(300, 205);
        {
            using var g = f.Group(pixelated: true);
            f.Sprite("swatches", new(0,0,300,200), new(0,0,300,200));
            for (int i = 0; i < 1500; i++)
                f.Sprite($"icon{i%8}", new(0,0,1,1), new(i%300, 200+i/300, 1, 1));
        }
        f.End();
        return diagnostic =>
        {
            readBack = diagnostic;
            var result = device.Render(f);
            var pixels = result.Rgba;
            if (shadows)
            {
                // 601 MASK depth sets, 600 PBR sets, one Surface, then sprite batches.
                int slots = 601;
                for (int j = 0; j < 600; j++) slots = slots + 6 > 2048 ? 6 : slots + 6;
                slots++;
                for (int j = 0; j < result.DrawCalls; j++) slots = slots + 4 > 2048 ? 4 : slots + 4;
                if (device.SamplerSlots != slots || device.LastDrawCalls != result.DrawCalls + 1 + 602 * 2)
                    throw new InvalidDataException("Unexpected shadow heap or draw count.");
            }
            if (device.ModelTextureUploads != 4 || device.ModelVertexUploads != 2 || device.ModelIndexUploads != 2 ||
                device.ModelSamplerBinds != 600)
                throw new InvalidDataException("Unexpected model uploads or binds.");
            return ScenePixels.CompareSwatches(pixels);
        };
    }
}
