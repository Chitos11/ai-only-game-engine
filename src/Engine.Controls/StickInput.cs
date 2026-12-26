using System.Numerics;

namespace Engine.Controls;

/// <summary>Radial XInput dead zones in signed device units. Positive Y points down.</summary>
public static class StickInput
{
    public const int LeftDeadZone = 7849;
    public const int RightDeadZone = 8689;

    public static Vector2 Normalize(int x, int y, int deadzone)
    {
        var raw = new Vector2(x, y);
        float length = raw.Length();
        if (length <= deadzone) return Vector2.Zero;
        return raw / length * Math.Min(1, (length - deadzone) / (32767 - deadzone));
    }
}
