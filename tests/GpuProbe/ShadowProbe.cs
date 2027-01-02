using System.Diagnostics;
using System.Numerics;
using Engine.Gpu;
using Engine.Models;
using Engine.ThreeD;
using static SceneChecks;

// Camera at +Z. The receiver is z=0, so a world-space ray gives an independent
// reference for both the shadow centre and its distance from the eye.
internal static class ShadowProbe
{
    const int Size = ScenePixels.Size;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    internal static void CheckSettings(IRenderer3D r)
    {
        var original = r.SunDirection;
        foreach (var (sun, distance) in new[] { (Vector3.Zero, 0f), (new Vector3(0,1,float.NaN), 1f),
                     (original, -1f), (original, float.PositiveInfinity) })
        {
            r.SunDirection = sun;
            r.ShadowDistance = distance;
            try { r.Begin(Camera, 0, 0); }
            catch (ArgumentException) { continue; }
            throw new InvalidDataException("Invalid shadow settings accepted");
        }
        r.SunDirection = original;
        r.ShadowDistance = 0;
    }

    static void Stability()
    {
        Vector3 sun = Vector3.Normalize(new Vector3(-.6f, 1, .32f));
        Vector3 point = new(2, .2f, -3);
        Vector3 initial = default;
        for (int i = 0; i < 80; i++)
        {
            var eye = new Vector3(i * .002f, 1, 3);
            var camera = new Camera3D(eye, eye + new Vector3(.001f * i, -.1f, -1), Vector3.UnitY);
            var map = ShadowProjection.Create(camera, 1024, 576, sun, 40);
            Vector3 pixel = Vector3.Transform(point, map.Matrix) * (ShadowProjection.Size / 2);
            if (i == 0) initial = pixel;
            var d = pixel - initial;
            Check(MathF.Abs(d.X - MathF.Round(d.X)) < .001f && MathF.Abs(d.Y - MathF.Round(d.Y)) < .001f,
                $"Subpixel drift at {i}: {d}");
            if (i == 79) Check(MathF.Abs(d.X) + MathF.Abs(d.Y) > 1, "Camera never crossed a shadow texel");
            foreach (int x in new[] { 0, 1024 })
            foreach (int y in new[] { 0, 576 })
            {
                var ray = camera.ScreenRay(new(x, y), 1024, 576).Direction;
                var forward = camera.ScreenRay(new(512, 288), 1024, 576).Direction;
                foreach (float z in new[] { camera.Near, 40 })
                {
                    var p = Vector3.Transform(eye + ray * (z / Vector3.Dot(ray, forward)), map.Matrix);
                    Check(MathF.Abs(p.X) <= 1 && MathF.Abs(p.Y) <= 1 && p.Z is >= 0 and <= 1, "Frustum corner");
                }
            }
        }
    }

    static Mesh3D Sphere()
    {
        const int n = 32;
        List<Vector3> points = [];
        List<int> indices = [];
        for (int i = 0; i <= n; i++)
        for (int j = 0; j < 2*n; j++)
        {
            var (y, r) = MathF.SinCos(MathF.PI * (i / (float)n - .5f));
            var (z, x) = MathF.SinCos(MathF.PI * j / n);
            int a = points.Count, b = i*2*n + (j+1) % (2*n);
            points.Add(i == 0 || i == n ? new(0, y*3, 0) : new(x*r*3, y*3, z*r*3));
            if (i > 0 && i < n) indices.AddRange([a, a+2*n, b]);
            if (i < n-1) indices.AddRange([b, a+2*n, b+2*n]);
        }
        return new([.. points], [.. indices]);
    }

    static int Sample(byte[] image, Vector3 point)
    {
        if (!Camera.TryProject(point, Size, Size, out var p)) throw new InvalidDataException("Outside probe");
        return image[4 * ((int)p.X + Size * (int)p.Y)];
    }

    public static void Run(string directory)
    {
        Stability();
        var models = new ModelProfile(Path.Combine(directory, "models.json"));
        using var device = new FrameDevice();
        var frame = Scenes.List(f => f.Sprite("scene", new(0,0,Size,Size), new(0,0,Size,Size)), Size, Size);
        var sun = new Vector3(1, 0, 1);
        float distance = 0;
        Action<IRenderer3D> objects = _ => { };
        int[]? pixels = null;
        bool read = false, validate = true;
        device.RegisterScene("scene", Size, Size, r =>
        {
            if (validate)
            {
                CheckSettings(r);
                validate = false;
            }
            BeginShadow(r, sun, distance);
            objects(r);
            if (read) pixels = r.Pixels.ToArray();
        });
        byte[] Render(float range = 12)
        {
            distance = range;
            return device.Render(frame).Rgba;
        }

        var centre = Centre;
        objects = ShadowScene;
        var off = Render(0);
        Check(device.LastDrawCalls == 4 && device.SamplerSlots == 4, "Disabled shadow work");
        foreach (var direction in new[] { new Vector3(1,0,1), new Vector3(-.75f,1,1) })
        {
            sun = direction;
            read = true;
            var image = Render();
            read = false;
            Check(device.LastDrawCalls == 6 && device.SamplerSlots == 5, "Depth draws or surface sampler");
            Vector3 shadow = centre - direction * (centre.Z / direction.Z);
            float bright = 255 * (.25f + .75f * Vector3.Normalize(direction).Z);
            Check(Math.Abs(Sample(image, shadow) - 64) <= 1 && Math.Abs(Sample(image, -shadow) - bright) <= 1,
                $"Projected box under {direction}: {Sample(image, shadow)}, {Sample(image, -shadow)}");
            for (int i = 0; i < Size * Size; i++)
                Check((pixels![i] & 0xffffff) == (image[i*4] << 16 | image[i*4+1] << 8 | image[i*4+2]),
                    "Pixels differs from the displayed scene");
            if (direction.X == 1) File.WriteAllBytes(Path.Combine(directory, "shadow.rgba"), image);
        }

        sun = new(1, 0, 1);
        Check(off.AsSpan().SequenceEqual(Render(0)), "Disabling shadows did not restore the same pixels");
        Vector3 sample = new(-2, 0, 0);
        float range = Vector3.Distance(sample, Camera.Position);
        int previous = 0;
        foreach (float fraction in new[] { .89f, .925f, .95f, .975f, 1.01f })
        {
            int value = Sample(Render(range / fraction), sample);
            Check(value > previous && Math.Abs(value - float.Lerp(64, 199, Math.Clamp((fraction-.9f)*10, 0, 1))) <= 6,
                $"Fade at {fraction}: {value}");
            previous = value;
        }

        // Interpolating *clamped vertices* changes the plane through the receiver.
        // Clipping at z=0 by hand must give the same shadow as the original triangle.
        var projection = ShadowProjection.Create(Camera, Size, Size, Vector3.Normalize(sun), 12).Matrix;
        Check(Matrix4x4.Invert(projection, out var inverse), "Singular shadow matrix");
        var point = Vector3.Transform(sample, projection);
        Vector3 World(float x, float y, float z) => Vector3.Transform(new Vector3(point.X+x, point.Y+y, z), inverse);
        var a = World(-.25f, -.25f, .9f);
        var b = World(.25f, -.25f, .9f);
        var c = World(0, .25f, -.5f);
        var triangle = new Mesh3D([a,b,c], [0,1,2]);
        var split = new Mesh3D([a,b,c, Vector3.Lerp(c,a,.5f/1.4f), Vector3.Lerp(c,b,.5f/1.4f)],
            [0,1,3, 3,1,4, 3,4,2]);
        List<int> samplesAtEdge = [];
        foreach (string kind in new[] { "mesh", "opaque", "mask" })
        foreach (var mesh in new[] { triangle, split })
        {
            var surface = new SurfaceGeometry(mesh, [], [], [], []);
            var material = PbrMaterial.Default with { Cutoff = kind == "mask" ? .5f : -1, DoubleSided = true };
            objects = r =>
            {
                Floor(r);
                r.CullBackFaces = false;
                if (kind == "mesh") r.Draw(mesh, Matrix4x4.Identity, 0xff0000);
                else r.DrawSurface(surface, Matrix4x4.Identity, material, true);
            };
            samplesAtEdge.Add(Sample(Render(), sample));
        }
        Check(samplesAtEdge.All(v => v == 64), $"Light boundary (mesh, opaque, mask): {string.Join(", ", samplesAtEdge)}");

        objects = r => { Floor(r); Box(r, new(5, 0, 3)); };
        Check(Sample(Render(), new(2, 0, 0)) == 64, "Off-camera caster");
        objects = r => { Floor(r); Box(r, new(60, 0, 60)); };
        Check(Sample(Render(), Vector3.Zero) == 64, "Caster beyond light near plane");
        objects = r => { Floor(r); Box(r, centre, false); };
        Check(Sample(Render(), sample) > 190 && device.LastDrawCalls == 5, "Unlit caster");
        objects = r => { r.Draw(Receiver, Matrix4x4.Identity, 0xffffff, false); Box(r, centre); };
        Check(Sample(Render(), sample) == 255, "Unlit receiver");
        objects = r =>
        {
            Floor(r);
            r.Material = new(0, 0, 1, 1);
            r.Draw(Mesh3D.Box, Matrix4x4.CreateScale(.6f) * Matrix4x4.CreateTranslation(centre), 0);
        };
        Check(Sample(Render(), new(-2.9f, 0, 0)) == 64, "Pulsing caster");

        foreach (float mirror in new[] { 1f, -1f })
        foreach (string name in new[] { "cutout", "vertexHole", "twoSided" })
        {
            var transform = Matrix4x4.CreateScale(mirror, 1, 1) *
                Matrix4x4.CreateRotationY(name == "twoSided" ? MathF.PI : 0) * Matrix4x4.CreateTranslation(centre);
            objects = r => { Floor(r); r.DrawModel(models[name], transform); };
            var image = Render();
            // The visible plate reaches x=-1.5 on the receiver. Sample both halves clear of that edge.
            int left = Sample(image, new(-2 - .3f*mirror, 0, 0)), right = Sample(image, new(-2 + .3f*mirror, 0, 0));
            Check((name == "twoSided" ? left == 64 : left > 190) &&
                  (name == "vertexHole" ? right > 190 : right == 64), $"{name}, scale {mirror}: {left}, {right}");
            Check(device.SamplerSlots == (name == "twoSided" ? 11 : 12), "Only MASK binds an albedo in the depth pass");
        }
        var red = models["red"];
        objects = r => { Floor(r); r.DrawModel(red, Matrix4x4.CreateTranslation(centre), lit: false); };
        Check(Sample(Render(), sample) > 190, "Unlit model cast a shadow");
        foreach (bool lit in new[] { true, false })
        {
            objects = r => { r.DrawModel(red, Matrix4x4.CreateScale(8), lit); Box(r, centre); };
            Check(Math.Abs(Sample(Render(), sample) - (lit ? 137 : 255)) <= 2, "PBR receiver ambient or unlit");
        }

        var sphere = Sphere();
        foreach (var mesh in new[] { Receiver, sphere })
        foreach (var light in new[] { new Vector3(-.6f, .32f, 1), new Vector3(1, 0, .07f), Vector3.UnitY })
        {
            sun = light;
            objects = r => r.Draw(mesh, Matrix4x4.Identity, 0xffffff);
            var original = Render(0);
            var shadowed = Render();
            int changed = 0, max = 0;
            for (int i = 0; i < original.Length; i += 4)
            {
                int delta = Math.Abs(original[i] - shadowed[i]);
                if (delta > 2) changed++;
                if (delta > 10 && changed <= 3) Console.WriteLine($"At {i/4%Size},{i/4/Size}: {original[i]} -> {shadowed[i]}");
                max = Math.Max(max, delta);
            }
            Console.WriteLine($"Self shadow {mesh.TriangleCount} triangles, light {light}, max {max}, >2 codes: {changed}");
            // No plane pixels may differ by more than two codes. On a tessellated
            // sphere allow up to 0.1% of the frame for subpixel silhouette triangles.
            Check(changed <= (mesh == Receiver ? 0 : Size*Size/1000), "Self-shadowing");
        }
        sun = new(-.6f, 1, .32f);
        var column = Mesh3D.Column(250);
        var transforms = Enumerable.Range(0, 500).Select(i => Matrix4x4.CreateScale(.35f) *
            Matrix4x4.CreateTranslation((i%25-12)*.46f, (i/25-9.5f)*.5f, 0)).ToArray();
        objects = r =>
        {
            foreach (var m in transforms) r.Draw(column, m, 0xffffff);
        };
        foreach (float limit in new[] { 0f, 12f })
        {
            Render(limit);
            Render(limit);
            double[] samples = new double[5];
            for (int i = 0; i < samples.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                Render(limit);
                samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            Array.Sort(samples);
            Check(device.LastDrawCalls == (distance == 0 ? 502 : 1002), "Benchmark draw count");
            Console.WriteLine($"Shadow benchmark {device.Backend} {device.DeviceName} {Size}x{Size} 500 objects, " +
                $"500000 triangles, distance={distance}, median including readback={samples[2]:F2} ms");
        }
    }
}
