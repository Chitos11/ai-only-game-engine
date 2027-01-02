using System.Numerics;
using Engine.Gpu;
using Engine.Models;
using Engine.ThreeD;

internal static class PbrProbe
{
    public static void Run(string directory)
    {
        var models = new ModelProfile(Path.Combine(directory, "models.json"));
        using (var device = new FrameDevice())
        {
            string name = "";
            device.RegisterScene("plate", 65, 65, r =>
            {
                r.Ambient = .35f;
                r.CullBackFaces = true;
                r.Begin(new(Vector3.UnitZ, Vector3.Zero, Vector3.UnitY, MathF.PI/2), 0x84c8ff, 0x261810);
                if (name.StartsWith("u_", StringComparison.Ordinal))
                    r.DrawModel(models[name], Matrix4x4.Identity, lit: false);
                else
                    r.DrawModel(models[name], Matrix4x4.Identity);
            });
            var frame = Scenes.List(f => f.Sprite("plate", new(0,0,65,65), new(0,0,65,65)), 65, 65);
            foreach (var key in models.Names)
            {
                name = key;
                File.WriteAllBytes(Path.Combine(directory, name + ".rgba"), device.Render(frame).Rgba);
            }
        }
        Reuse(models["shared"]);
        Alternating(models["red"], models["green"], shadows: false);
        Alternating(models["maskred"], models["maskgreen"], shadows: true);
    }

    static void Reuse(Model3D model)
    {
        using var device = new FrameDevice();
        device.RegisterScene("repeat", 65, 65, r =>
        {
            r.Begin(new(Vector3.UnitZ, Vector3.Zero, Vector3.UnitY, MathF.PI/2), 0, 0);
            r.CullBackFaces = true;
            foreach (int i in new[] { -1, 0, 1 })
                r.DrawModel(model, Matrix4x4.CreateScale(i == 0 ? -.3f : .3f, .3f, 1) *
                    Matrix4x4.CreateTranslation(i * .65f, 0, 0), lit: false);
        });
        var frame = Scenes.List(f => f.Sprite("repeat", new(0,0,65,65), new(0,0,65,65)), 65, 65);
        for (int pass = 0; pass < 2; ++pass)
        {
            var pixels = device.Render(frame).Rgba;
            foreach (int x in new[] { 11, 32, 53 })
                if (Math.Abs(pixels[(32*65+x)*4] - 128) > 1) throw new InvalidDataException("Mirrored face");
            if (device.ModelVertexUploads != 1 || device.ModelIndexUploads != 1 || device.ModelTextureUploads != 2)
                throw new InvalidDataException($"Model upload totals after frame {pass+1}");
        }
    }

    static void Alternating(Model3D red, Model3D green, bool shadows)
    {
        using var device = new FrameDevice();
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
        var frame = Scenes.List(f =>
        {
            using var g = f.Group(pixelated: true);
            f.Sprite("swatches", new(0,0,300,200), new(0,0,300,200));
            for (int i = 0; i < 1500; i++)
                f.Sprite($"icon{i%8}", new(0,0,1,1), new(i%300, 200+i/300, 1, 1));
        }, 300, 205);
        for (int pass = 0; pass < 3; pass++)
        {
            readBack = pass == 1;
            var result = device.Render(frame);
            var pixels = result.Rgba;
            if (shadows)
            {
                // 601 MASK depth sets, 600 PBR sets, one Surface, then sprite batches.
                int slots = 601;
                for (int j = 0; j < 600; j++) slots = slots + 6 > 2048 ? 6 : slots + 6;
                slots++;
                for (int j = 0; j < result.DrawCalls; j++) slots = slots + 4 > 2048 ? 4 : slots + 4;
                if (device.SamplerSlots != slots || device.LastDrawCalls != result.DrawCalls + 1 + 602 * 2)
                    throw new InvalidDataException($"Shadow heap or draw count on frame {pass}.");
            }
            for (int i = 0; i < 600; i++)
            {
                int p = 4 * (300 * (i / 30 * 10 + 5) + i % 30 * 10 + 5);
                if (pixels[p+i%2] != 255 || pixels[p+1-i%2] != 0 || pixels[p+2] != 0)
                    throw new InvalidDataException($"Model colour at {i}, frame {pass}");
            }
            for (int i = 0; i < 1500; i++)
            {
                int p = 4 * (60000+i);
                if (pixels[p] != i%8 * 30 || pixels[p+1] != 100 || pixels[p+2] != 250)
                    throw new InvalidDataException($"Sprite after model at {i}, frame {pass}");
            }
            if (device.ModelTextureUploads != 4 || device.ModelVertexUploads != 2 || device.ModelIndexUploads != 2 || device.ModelSamplerBinds != 600)
                throw new InvalidDataException($"Unexpected model uploads or binds on frame {pass}.");
        }
    }
}
