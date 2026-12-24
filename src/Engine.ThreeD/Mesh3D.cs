using System.Numerics;

namespace Engine.ThreeD;

public sealed class Mesh3D
{
    internal Vector3[] Vertices { get; }
    internal int[] Indices { get; }
    public ReadOnlySpan<Vector3> Positions => Vertices;
    public ReadOnlySpan<int> TriangleIndices => Indices;
    public int TriangleCount => Indices.Length / 3;

    /// <summary>Indexed triangles, counter-clockwise from the outside.</summary>
    public Mesh3D(Vector3[] vertices, int[] indices)
    {
        if (vertices.Length < 3 || indices.Length == 0 || indices.Length % 3 != 0 ||
            vertices.Any(v => !float.IsFinite(v.LengthSquared())) || indices.Any(i => (uint)i >= vertices.Length))
            throw new ArgumentException("Invalid triangle mesh.");
        Vertices = (Vector3[])vertices.Clone();
        Indices = (int[])indices.Clone();
    }

    public static Mesh3D Box { get; } = new(
        [new(-.5f,-.5f,-.5f), new(.5f,-.5f,-.5f), new(.5f,.5f,-.5f), new(-.5f,.5f,-.5f),
         new(-.5f,-.5f,.5f), new(.5f,-.5f,.5f), new(.5f,.5f,.5f), new(-.5f,.5f,.5f)],
        [0,2,1, 2,0,3, 4,5,6, 4,6,7, 0,4,7, 0,7,3, 1,2,6, 1,6,5, 0,1,5, 0,5,4, 3,7,6, 3,6,2]);

    public static Mesh3D Diamond { get; } = new(
        [new(0, .5f, 0), new(0, -.5f, 0), new(-.5f, 0, 0), new(0, 0, .5f), new(.5f, 0, 0), new(0, 0, -.5f)],
        [0,2,3, 0,3,4, 0,4,5, 0,5,2, 1,3,2, 1,4,3, 1,5,4, 1,2,5]);

    public static Mesh3D Column(int sides, float topRatio = 1)
    {
        if (sides is < 3 or > 512 || !float.IsFinite(topRatio) || topRatio < 0)
            throw new ArgumentOutOfRangeException(nameof(sides));
        var vertices = new Vector3[2 * sides + 2];
        var triangles = new List<int>();
        vertices[^2] = new(0, -0.5f, 0);
        vertices[^1] = new(0, 0.5f, 0);
        for (int i = 0; i < sides; i++)
        {
            var (s, c) = MathF.SinCos(i * MathF.Tau / sides);
            int a = i * 2, b = (a + 2) % (2 * sides);
            vertices[a] = new(c * .5f, -.5f, s * .5f);
            vertices[a + 1] = new(c * .5f * topRatio, .5f, s * .5f * topRatio);
            triangles.AddRange([2 * sides, a, b, a, a + 1, b]);
            if (topRatio > 0) triangles.AddRange([2 * sides + 1, b + 1, a + 1, b, a + 1, b + 1]);
        }
        return new(vertices, triangles.ToArray());
    }
}
