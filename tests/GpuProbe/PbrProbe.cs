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
        var render = SceneChecks.Alternating(device, red, green, shadows);
        for (int pass = 0; pass < 3; pass++)
        {
            var check = render(pass == 1);
            if (!check.Pass) throw new InvalidDataException($"Swatch or sprite colour on frame {pass}: {check}");
        }
    }
}
