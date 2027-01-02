using System.Numerics;
using Engine.ThreeD;

namespace Engine.Gpu;

// The bounding sphere only changes size with the lens, aspect ratio or range.
// Keep the axes fixed in world space, even when the camera turns.
internal readonly record struct ShadowProjection(Matrix4x4 Matrix, float Texel)
{
    internal const int Size = 2048;

    internal static ShadowProjection Create(Camera3D camera, int width, int height, Vector3 sun, float distance)
    {
        float near = camera.Near, far = Math.Clamp(distance, near, camera.Far);
        float slope = MathF.Tan(camera.FieldOfView * .5f);
        float aspect = (float)width / height;
        float diagonal2 = slope * slope * (1 + aspect * aspect);
        // Equate the squared distances to the near and far corners. For a wide
        // lens the far face alone determines the minimum enclosing sphere.
        float offset = MathF.Min(far, (near + far) * .5f * (1 + diagonal2));
        float radius = MathF.Sqrt(far * far * diagonal2 + (far - offset) * (far - offset));
        float texel = 2 * radius / (Size - 8); // margin for snapping, normal offset and PCF
        radius = texel * (Size / 2);
        var forward = camera.ScreenRay(new(width * .5f, height * .5f), width, height).Direction;
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, -sun, MathF.Abs(sun.Y) > .99f ? Vector3.UnitZ : Vector3.UnitY);
        var center = Vector3.Transform(camera.Position + forward * offset, view);
        view.Translation = new(-MathF.Round(center.X / texel) * texel, -MathF.Round(center.Y / texel) * texel,
            -center.Z - radius);
        return new(view * Matrix4x4.CreateOrthographic(2 * radius, 2 * radius, 0, 2 * radius), texel);
    }
}
