using System.Numerics;

namespace Engine.ThreeD;

/// <summary>Opaque triangles with a depth buffer. Colors are 0xRRGGBB.</summary>
public sealed class Renderer3D : IRenderer3D
{
    private const int Opaque = unchecked((int)0xff000000);
    private Vector3 _sun;
    private readonly int[] _pixels;
    private readonly float[] _depth;
    private Matrix4x4 _viewProjection;
    private bool _started;

    // A query can accumulate multiple draws into the bounds of one model instance.
    internal DrawBounds? Bounds { get; set; }

    internal sealed class DrawBounds
    {
        public Vector3 Min = new(float.PositiveInfinity), Max = new(float.NegativeInfinity);
        public Vector3 ScreenMin = new(float.PositiveInfinity), ScreenMax = new(float.NegativeInfinity);

        public bool NonFinite { get; private set; }
        public bool NonFiniteScreen { get; set; }

        public void Include(Vector3 point)
        {
            // NaN could otherwise disappear when a later vertex replaces a bound.
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
            {
                NonFinite = true;
                return;
            }
            Min = Vector3.Min(Min, point);
            Max = Vector3.Max(Max, point);
        }
    }

    public int Width { get; }
    public int Height { get; }
    public Vector3 SunDirection { get; set; } = SunLight.Default;
    public float ShadowDistance { get; set; }
    /// <summary>Skip triangles facing away from the camera. Leave false for two-sided geometry.</summary>
    public bool CullBackFaces { get; set; }
    public ReadOnlySpan<int> Pixels => _pixels;

    public Renderer3D(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        _pixels = new int[checked(width * height)];
        _depth = new float[_pixels.Length];
    }

    public void Begin(Camera3D camera, int skyTop, int skyBottom)
    {
        _sun = SunLight.Normalize(SunDirection, ShadowDistance);
        _viewProjection = camera.ViewProjection(Width, Height);
        Array.Fill(_depth, float.PositiveInfinity);
        for (int y = 0; y < Height; y++)
        {
            float t = (float)y / Math.Max(1, Height - 1);
            int Mix(int shift) => (int)float.Lerp((skyTop >> shift) & 255, (skyBottom >> shift) & 255, t) << shift;
            Array.Fill(_pixels, Opaque | Mix(16) | Mix(8) | Mix(0), y * Width, Width);
        }
        _started = true;
    }

    public void Draw(Mesh3D mesh, Matrix4x4 model, int color, bool lit = true)
    {
        if (!_started) throw new InvalidOperationException("Call Begin with a camera before drawing.");
        int count = mesh.Vertices.Length;
        Span<Vertex> vertices = count <= 256 ? stackalloc Vertex[count] : new Vertex[count];
        int shared = 63;
        for (int i = 0; i < count; i++)
        {
            var world = Vector3.Transform(mesh.Vertices[i], model);
            var p = Vector4.Transform(new Vector4(world, 1), _viewProjection);
            int mask = (p.X < -p.W ? 1 : 0) | (p.X > p.W ? 2 : 0) |
                       (p.Y < -p.W ? 4 : 0) | (p.Y > p.W ? 8 : 0) |
                       (p.Z < 0 ? 16 : 0) | (p.Z > p.W ? 32 : 0);
            vertices[i] = new(world, p, mask);
            shared &= mask;
        }
        if (Bounds is { } bounds)
        {
            foreach (int index in mesh.Indices)
            {
                var vertex = vertices[index];
                bounds.Include(vertex.World);
                var p = vertex.Clip;
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z) || !float.IsFinite(p.W))
                    bounds.NonFiniteScreen = true;
            }
            if (bounds.NonFinite || bounds.NonFiniteScreen) return;
        }
        if (shared != 0) return;

        var indices = mesh.Indices;
        for (int i = 0; i < indices.Length; i += 3)
        {
            var a = vertices[indices[i]];
            var b = vertices[indices[i + 1]];
            var c = vertices[indices[i + 2]];
            if ((a.Mask & b.Mask & c.Mask) != 0) continue;
            int argb = Opaque | color;
            if (lit)
            {
                var normal = Vector3.Cross(b.World - a.World, c.World - a.World);
                if (normal.LengthSquared() == 0) continue;
                float light = .62f + .38f * Math.Max(0, Vector3.Dot(Vector3.Normalize(normal), _sun));
                argb = Opaque | (int)(((color >> 16) & 255) * light) << 16 |
                       (int)(((color >> 8) & 255) * light) << 8 | (int)((color & 255) * light);
            }
            int planes = a.Mask | b.Mask | c.Mask;
            if (planes == 0) Raster(Project(a.Clip), Project(b.Clip), Project(c.Clip), argb);
            else Clip(a.Clip, b.Clip, c.Clip, planes, argb);
        }
    }

    private readonly record struct Vertex(Vector3 World, Vector4 Clip, int Mask);

    private Vector3 Project(Vector4 p) => Camera3D.Screen(p, Width, Height);

    // System.Numerics uses -w..w for X/Y and 0..w for Z before division.
    private static float Distance(Vector4 p, int plane) => plane switch
    {
        1 => p.W + p.X, 2 => p.W - p.X, 4 => p.W + p.Y, 8 => p.W - p.Y, 16 => p.Z, _ => p.W - p.Z
    };

    private void Clip(Vector4 a, Vector4 b, Vector4 c, int planes, int color)
    {
        // Each plane can add at most one vertex to this convex polygon.
        Span<Vector4> input = stackalloc Vector4[9];
        Span<Vector4> output = stackalloc Vector4[9];
        input[0] = a;
        input[1] = b;
        input[2] = c;
        int size = 3;
        for (int plane = 1; plane <= 32; plane <<= 1)
        {
            if ((planes & plane) == 0) continue;
            int n = 0;
            var previous = input[size - 1];
            float d0 = Distance(previous, plane);
            for (int i = 0; i < size; i++)
            {
                var current = input[i];
                float d1 = Distance(current, plane);
                if ((d1 >= 0) != (d0 >= 0))
                    output[n++] = Vector4.Lerp(previous, current, d0 / (d0 - d1));
                if (d1 >= 0) output[n++] = current;
                previous = current;
                d0 = d1;
            }
            if (n < 3) return;
            size = n;
            var temp = input;
            input = output;
            output = temp;
        }
        var first = Project(input[0]);
        for (int i = 2; i < size; i++) Raster(first, Project(input[i - 1]), Project(input[i]), color);
    }

    private void Raster(Vector3 a, Vector3 b, Vector3 c, int color)
    {
        // Clipping has already happened. Culled and occluded triangles still have screen bounds.
        if (Bounds is { } bounds)
        {
            // NaNs from clipping can disappear in the next Min/Max operation.
            static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y);
            if (!Finite(a) || !Finite(b) || !Finite(c))
            {
                bounds.NonFiniteScreen = true;
                return;
            }
            bounds.ScreenMin = Vector3.Min(bounds.ScreenMin, Vector3.Min(a, Vector3.Min(b, c)));
            bounds.ScreenMax = Vector3.Max(bounds.ScreenMax, Vector3.Max(a, Vector3.Max(b, c)));
        }
        var ab = b - a;
        var ac = c - a;
        var area = ab.X * ac.Y - ab.Y * ac.X;
        // Projection flips Y, so front-facing triangles have negative signed area.
        if (MathF.Abs(area) < .00001f || (CullBackFaces && area > 0)) return;
        var min = Vector3.Min(a, Vector3.Min(b, c));
        var max = Vector3.Max(a, Vector3.Max(b, c));
        int left = Math.Max(0, (int)min.X), right = Math.Min(Width - 1, (int)max.X);
        int top = Math.Max(0, (int)min.Y), bottom = Math.Min(Height - 1, (int)max.Y);

        // Interpolate projected depth with the two screen-space barycentric coordinates.
        float inv = 1 / area;
        int lanes = Vector<float>.Count;
        int lastBlock = Vector.IsHardwareAccelerated ? right - lanes + 1 : -1;
        for (int y = top; y <= bottom; y++)
        {
            float dy = y + .5f - a.Y;
            int x = left;
            for (; x <= lastBlock; x += lanes)
            {
                // Keep the same sample centers and edge tolerance as the scalar remainder.
                var dx = Vector<float>.Indices + new Vector<float>(x + .5f) - new Vector<float>(a.X);
                var u = (dx * ac.Y - new Vector<float>(dy * ac.X)) * inv;
                var v = (new Vector<float>(dy * ab.X) - dx * ab.Y) * inv;
                var inside = Vector.GreaterThanOrEqual(u, new Vector<float>(-.000001f)) &
                             Vector.GreaterThanOrEqual(v, new Vector<float>(-.000001f)) &
                             Vector.LessThanOrEqual(u + v, new Vector<float>(1.000001f));
                if (inside == Vector<int>.Zero) continue;
                int index = y * Width + x;
                var z = new Vector<float>(a.Z) + u * ab.Z + v * ac.Z;
                var old = new Vector<float>(_depth, index);
                var visible = inside & Vector.LessThan(z, old);
                if (visible == Vector<int>.Zero) continue;
                Vector.ConditionalSelect(visible, z, old).CopyTo(_depth, index);
                Vector.ConditionalSelect(visible, new Vector<int>(color), new Vector<int>(_pixels, index))
                    .CopyTo(_pixels, index);
            }
            for (; x <= right; x++)
            {
                float dx = x + .5f - a.X;
                float u = (dx * ac.Y - dy * ac.X) * inv;
                float v = (dy * ab.X - dx * ab.Y) * inv;
                if (u < -.000001f || v < -.000001f || u + v > 1.000001f) continue;
                int index = y * Width + x;
                float z = a.Z + u * ab.Z + v * ac.Z;
                if (z >= _depth[index]) continue;
                _depth[index] = z;
                _pixels[index] = color;
            }
        }
    }
}
