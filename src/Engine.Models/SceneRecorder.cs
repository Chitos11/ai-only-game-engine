using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;
using Engine.ThreeD;

namespace Engine.Models;

/// <summary>Use the ordinary CPU depth, clipping and culling paths with opaque, unlit 24-bit IDs.</summary>
internal sealed class SceneRecorder(int width, int height, World world) : IRenderer3D
{
    private const int IdMask = 0xffffff;
    private readonly Renderer3D cpu = new(width, height);
    private Scope? scope;
    private Item? currentModel;
    private Camera3D? camera;

    internal sealed class Item(int index, string? entity, string? name, string? model, Matrix4x4 transform, bool lit)
    {
        public int Index { get; } = index;
        public string? Entity { get; } = entity;
        public string? Name { get; } = name;
        public string? Model { get; } = model;
        public Matrix4x4 Transform { get; } = transform;
        public bool Lit { get; } = lit;
        public int? Color { get; private set; }
        public bool? DoubleSided { get; private set; }
        public int Triangles { get; private set; }
        public Renderer3D.DrawBounds Bounds { get; } = new();
        public int Pixels { get; set; }
        public float Distance { get; private set; }

        public void Finish(Vector3 eye)
        {
            if (Bounds.NonFiniteScreen || Screen is { } box &&
                (!float.IsFinite(box.X) || !float.IsFinite(box.Y) || !float.IsFinite(box.Width) || !float.IsFinite(box.Height)))
                throw NonFinite("screen bounds");
            Distance = Vector3.Distance(eye, (Bounds.Min + Bounds.Max) * .5f);
            if (!float.IsFinite(Distance)) throw NonFinite("distance");
        }

        public void CheckMatrix(in Matrix4x4 matrix)
        {
            foreach (float component in MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in matrix)))
                if (!float.IsFinite(component)) throw NonFinite("matrix");
        }

        public InvalidOperationException NonFinite(string field) => new(
            $"Non-finite {field} in frame3d object index={Index}, model={Model ?? "-"}, entity={Entity ?? "-"}, name={Name ?? "-"}.");

        public void Include(int triangles, int color, bool both)
        {
            // A model can use several different base colors or culling modes.
            Color = Triangles == 0 || Color == color ? color : null;
            DoubleSided = Triangles == 0 || DoubleSided == both ? both : null;
            Triangles += triangles;
        }

        public RectangleF? Screen => float.IsPositiveInfinity(Bounds.ScreenMin.X) ? null :
            RectangleF.FromLTRB(Bounds.ScreenMin.X, Bounds.ScreenMin.Y, Bounds.ScreenMax.X, Bounds.ScreenMax.Y);
        public string State => Pixels > 0 ? "visible" : Screen == null ? "outside" : "hidden";
    }

    private sealed class Scope(SceneRecorder owner, Scope? previous, string? entity, string? name) : IDisposable
    {
        public string? Entity { get; } = entity ?? previous?.Entity;
        public string? Name { get; } = name ?? previous?.Name;

        public void Dispose()
        {
            if (owner.scope != this) throw new InvalidOperationException("Groups must close in reverse order.");
            owner.scope = previous;
        }
    }

    public IDisposable Group(string? entity = null, string? name = null)
    {
        if (entity != null) world.Find(entity);
        return scope = new(this, scope, entity, name);
    }

    public List<Item> Items { get; } = [];
    public Camera3D Camera => camera ?? throw new InvalidOperationException("Call Begin with a camera before drawing.");
    public bool Mask { get; private set; }
    public int Width => cpu.Width;
    public int Height => cpu.Height;
    public bool CullBackFaces { get => cpu.CullBackFaces; set => cpu.CullBackFaces = value; }
    public float Ambient { get; set; } = .62f;
    public Vector3 SunDirection { get; set; } = SunLight.Default;
    public float ShadowDistance { get; set; }
    internal (Vector3 Direction, float Ambient, float ShadowDistance) Sun { get; private set; }
    public float FogDensity { get; set; }
    public float TimeSeconds { get; set; }
    public Vector4 Material { get; set; }
    public ReadOnlySpan<int> Pixels => cpu.Pixels;

    public void Begin(Camera3D camera, int skyTop, int skyBottom)
    {
        Sun = (SunLight.Normalize(SunDirection, ShadowDistance), Ambient, ShadowDistance);
        if (!(Ambient >= 0 && Ambient <= 1)) throw new ArgumentOutOfRangeException(nameof(Ambient));
        this.camera = camera;
        cpu.Begin(camera, 0, 0);
        Items.Clear();
        Mask = false;
    }

    private Item Add(string? model, Matrix4x4 transform, bool lit)
    {
        if (Items.Count == IdMask) throw new InvalidOperationException("frame3d supports at most 16777215 objects.");
        var item = new Item(Items.Count, scope?.Entity, scope?.Name, model, transform, lit);
        item.CheckMatrix(transform);
        Items.Add(item);
        cpu.Bounds = item.Bounds;
        return item;
    }

    internal void DrawModel(Model3D model, Matrix4x4 world, bool lit)
    {
        currentModel = Add(model.Name, world, lit);
        try { ModelRendering.DrawParts(this, model, world, lit); }
        finally { currentModel = null; }
    }

    public void DrawSurface(SurfaceGeometry geometry, Matrix4x4 model, PbrMaterial material, bool lit)
    {
        Mask |= material.Cutoff >= 0;
        Draw(geometry.Oriented(model.GetDeterminant() < 0), model, material.FallbackColor, lit);
    }

    public void Draw(Mesh3D mesh, Matrix4x4 model, int color, bool lit = true)
    {
        var item = currentModel ?? Add(null, model, lit);
        if (currentModel != null) item.CheckMatrix(model);
        item.Include(mesh.TriangleCount, color & IdMask, !CullBackFaces);
        cpu.Draw(mesh, model, item.Index + 1, lit: false);
        if (item.Bounds.NonFinite) throw item.NonFinite("world bounds");
    }

    public void End()
    {
        _ = Camera;
        if (scope != null) throw new InvalidOperationException("Unclosed 3D group.");
        foreach (var item in Items) item.Finish(Camera.Position);
        foreach (int pixel in Pixels)
        {
            int id = pixel & IdMask;
            if (id != 0) Items[id - 1].Pixels++;
        }
    }

    public Item? Pick(int offset)
    {
        int id = Pixels[offset] & IdMask;
        return id == 0 ? null : Items[id - 1];
    }
}
