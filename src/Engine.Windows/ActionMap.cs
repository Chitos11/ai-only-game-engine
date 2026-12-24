using System.Numerics;
using System.Runtime.InteropServices;

namespace Engine.Windows;

[Flags]
public enum PadButton : ushort
{
    None = 0, Up = 1, Down = 2, Left = 4, Right = 8, Start = 16, Back = 32, LeftStick = 64, RightStick = 128,
    LeftShoulder = 256, RightShoulder = 512, A = 4096, B = 8192, X = 16384, Y = 32768
}

public readonly record struct PadState(PadButton Buttons, Vector2 Left, Vector2 Right = default,
    float LeftTrigger = 0, float RightTrigger = 0, bool Connected = false);

public static class Gamepad
{
    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Packet;
        public PadButton Buttons;
        public byte LT, RT;
        public short LX, LY, RX, RY;
    }

    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint index, out State state);

    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputSetState(uint index, ref uint motors);

    private static uint Index(int slot) => slot is >= 0 and < 4 ? (uint)slot : throw new ArgumentOutOfRangeException(nameof(slot));

    public static PadState Read(int slot = 0)
    {
        if (XInputGetState(Index(slot), out var pad) != 0) return default;
        return new(pad.Buttons, Stick(pad.LX, pad.LY, 7849), Stick(pad.RX, pad.RY, 8689),
            pad.LT / 255f, pad.RT / 255f, true);
    }

    private static Vector2 Stick(short x, short y, int deadzone)
    {
        var raw = new Vector2(x, -(float)y);
        float length = raw.Length();
        if (length <= deadzone) return Vector2.Zero;
        return raw / length * Math.Min(1, (length - deadzone) / (32767 - deadzone));
    }

    /// <summary>Set both motors to zero when the effect ends or focus is lost.</summary>
    public static bool Vibrate(int slot, float left, float right)
    {
        if (!(left is >= 0 and <= 1 && right is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(left));
        uint motors = (uint)(left * 65535) | (uint)(right * 65535) << 16;
        return XInputSetState(Index(slot), ref motors) == 0;
    }
}

/// <summary>Sample once per input tick. Record resolved actions to keep replays device independent.</summary>
public sealed class ActionMap<T> where T : notnull
{
    private readonly Dictionary<T, (Keys Key, PadButton Pad)> _bindings = [];
    private HashSet<T> _now = [], _before = [];
    public void Bind(T action, Keys key, PadButton pad = PadButton.None) => _bindings[action] = (key, pad);
    public bool Down(T action) => _now.Contains(action);
    public bool Pressed(T action) => Down(action) && !_before.Contains(action);
    public bool Released(T action) => !Down(action) && _before.Contains(action);

    public void Update(IReadOnlySet<Keys> keys, PadState pad)
    {
        (_before, _now) = (_now, _before);
        _now.Clear();
        foreach (var (action, binding) in _bindings)
            if ((binding.Key != Keys.None && keys.Contains(binding.Key)) || (binding.Pad & pad.Buttons) != 0)
                _now.Add(action);
    }
}
