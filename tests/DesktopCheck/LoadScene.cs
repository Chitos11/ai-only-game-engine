using System.Diagnostics;
using System.Numerics;
using Engine.Gpu;
using Engine.Models;
using Engine.Rendering;
using Engine.ThreeD;

namespace DesktopCheck;

internal sealed class LoadScene : IDesktopScene
{
    readonly record struct Instance(Model3D Model, Matrix4x4 World, bool Moves);
    readonly Instance[] objects;
    readonly int width, height;
    readonly Scene3DResult result;
    static readonly Mesh3D Floor = new([new(-19,0,-11), new(19,0,-11), new(19,0,11), new(-19,0,11)], [0,2,1, 0,3,2]);
    public Frame2D Frame { get; } = new();
    public bool Shadows { get; set; }
    int tick;

    public LoadScene(Scene3DResult result, bool quick)
    {
        this.result = result;
        (width, height) = quick ? (320, 180) : (1920, 1080);
        Frame.Begin(width, height);
        Frame.Sprite("load", new(0,0,width,height), new(0,0,width,height));
        Frame.End();

        var models = SceneModels.Read(false, out double read);
        result.ModelReadMs = read;
        objects = new Instance[500];
        for (int i = 0; i < objects.Length; i++)
        {
            int kind = i % models.Length;
            var world = Matrix4x4.CreateScale(kind == 1 ? -1 : 1, 1, 1) *
                Matrix4x4.CreateTranslation((i%25 - 12) * 1.35f, .55f, i/25 - 9.5f);
            objects[i] = new(models[kind], world, i % 2 == 0);
        }
        var distinct = objects.Select(o => o.Model).Distinct().ToArray();
        var materials = distinct.SelectMany(m => m.Materials).Distinct().ToArray();
        int full = materials.Count(m => m.BaseColorImage.HasValue && m.MetallicRoughnessImage.HasValue &&
            m.NormalImage.HasValue && m.OcclusionImage.HasValue && m.EmissiveImage.HasValue);
        result.Load = new(objects.Length, objects.Sum(o => o.Model.TriangleCount), distinct.Length,
            materials.Length, full, objects.Count(o => o.Model.Materials[0].AlphaMode == "MASK"),
            objects.Count(o => o.World.GetDeterminant() < 0), objects.Count(o => o.Moves),
            objects.Sum(o => o.Model.Primitives.Length) + 1, SceneModels.TextureSize);
    }

    public void Reset() => tick = 0;
    public void Next() => tick++;
    public void Register(FrameDevice device) => device.RegisterScene("load", width, height, Draw);

    void Draw(IRenderer3D r)
    {
        // Looking down from 21 units, even the nearest point has >11 units of
        // vertical half-extent. The whole floor and all animated bounds fit.
        float time = tick * .025f;
        var eye = new Vector3(.35f * MathF.Sin(time), 21, .2f * MathF.Cos(time));
        r.ShadowDistance = Shadows ? 40 : 0;
        r.SunDirection = new(-.65f, 1, .4f);
        r.CullBackFaces = true;
        r.Begin(new(eye, eye - Vector3.UnitY, -Vector3.UnitZ), 0x8899bb, 0x334455);
        r.Draw(Floor, Matrix4x4.Identity, 0x93989c);
        // Geometry and textures are uploaded lazily in DrawSurface. Only time
        // the first instance of each kind, outside the measured intervals.
        bool cold = result.UploadMs == null;
        long start = cold ? Stopwatch.GetTimestamp() : 0;
        for (int i = 0; i < objects.Length; i++)
        {
            var item = objects[i];
            var transform = item.World;
            if (item.Moves) transform.M42 += .2f * MathF.Sin(time+i);
            r.DrawModel(item.Model, transform);
            if (cold && i + 1 == result.Load!.Models)
                result.UploadMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }
}
