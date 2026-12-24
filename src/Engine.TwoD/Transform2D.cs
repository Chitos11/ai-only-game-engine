using System.Numerics;

namespace Engine.TwoD;

/// <summary>Local scale, rotation in radians, then translation. Parents may be shared.</summary>
public sealed class Transform2D
{
    public Vector2 Position { get; set; }
    public Vector2 Scale { get; set; } = Vector2.One;
    public float Rotation { get; set; }

    public Transform2D? Parent
    {
        get;
        set
        {
            for (var node = value; node != null; node = node.Parent)
                if (node == this) throw new ArgumentException("A transform cannot be its own ancestor.");
            field = value;
        }
    }

    public Matrix3x2 Local => Matrix3x2.CreateScale(Scale) * Matrix3x2.CreateRotation(Rotation)
        * Matrix3x2.CreateTranslation(Position);

    public Matrix3x2 World
    {
        get
        {
            var result = Local;
            for (var node = Parent; node != null; node = node.Parent) result *= node.Local;
            return result;
        }
    }
}
