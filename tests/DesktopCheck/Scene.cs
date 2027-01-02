using System.Drawing;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;
using Relay;
using Skyway;
using Sunpost;

namespace DesktopCheck;

internal interface IDesktopScene
{
    Frame2D Frame { get; }
    void Register(FrameDevice device);
    void Reset();
    void Next();
}

internal sealed class Scene(string name, bool shadows = false) : IDesktopScene
{
    public static readonly string[] Games = ["Relay", "Sunpost", "Skyway"];
    public static readonly string[] All = [.. Games, "single", "alternating", "cycle64", "alpha", "gradient"];
    static readonly string[] Cycle = Enumerable.Range(0, 64).Select(i => $"tile{i}").ToArray();

    public Frame2D Frame { get; } = new();
    public SkyGame Sky { get; private set; } = null!;
    public Size Canvas => new(Frame.Width, Frame.Height);
    readonly RelayGame? relay = name == "Relay" ? RelayGame.Load("samples/Relay/data/level.json") : null;
    readonly CourierGame? city = name == "Sunpost" ? CourierGame.Load("samples/Sunpost/data/level.json") : null;
    readonly SkyGame? sky = name == "Skyway" ? SkyGame.Load("samples/Skyway/data/level.json") : null;
    readonly Move[] moves = name == "Relay" ? Tape<Move>(name) : [];
    readonly Sunpost.Control[] jumps = name == "Sunpost" ? Tape<Sunpost.Control>(name) : [];
    readonly Drive[] drives = name == "Skyway" ? Tape<Drive>(name) : [];
    RelayGame ship = null!;
    CourierGame courier = null!;
    int tick;

    static T[] Tape<T>(string game) where T : struct =>
        Replay<T>.Read($"samples/{game}/data/win.json").Inputs
            .SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)).ToArray();

    public void Reset()
    {
        tick = 0;
        if (relay != null) ship = relay.Restart();
        if (city != null) courier = city.Restart();
        if (sky != null) Sky = sky.Restart();
    }

    public void Register(FrameDevice device)
    {
        if (sky != null)
        {
            device.RegisterFont(SkyFrame.TitleFace, File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf"));
            device.RegisterScene("scene3d", SkyFrame.Width, SkyFrame.Height, r =>
            {
                if (shadows) r.ShadowDistance = 40;
                new SkyScene(r).Draw(Sky);
            });
        }
        else if (city != null) device.RegisterImage("courier", 100, 20, CourierArt.Rgba());
        else if (name == "cycle64")
        {
            for (int i = 0; i < Cycle.Length; ++i)
            {
                Color c = CycleColor(i);
                device.RegisterImage(Cycle[i], 1, 1, [c.R, c.G, c.B, c.A]);
            }
        }
        else if (relay == null)
        {
            device.RegisterImage("a", 1, 1, [10, 90, 250, 128]);
            device.RegisterImage("b", 1, 1, [250, 120, 10, 128]);
        }
    }

    static Color CycleColor(int index) => Color.FromArgb(128, index * 4, 90, 255 - index * 4);

    static RectangleF SpriteBox(int i, int tick) => new(i % 125 * 15 + tick % 8, i / 125 * 13, 11, 11);

    // Match the first cycle64 frame without switching textures or descriptor heaps.
    public static Frame2D TintedCycle(FrameDevice device)
    {
        device.RegisterImage("white", 1, 1, [255, 255, 255, 255]);
        var frame = new Frame2D();
        frame.Begin(1920, 1080);
        for (int i = 0; i < 10000; ++i)
            frame.Sprite("white", new(0, 0, 1, 1), SpriteBox(i, 0), tint: CycleColor(i % Cycle.Length));
        frame.End();
        return frame;
    }

    public void Next()
    {
        switch (name)
        {
            case "Relay":
                if (tick == moves.Length) Reset();
                ship.Step(moves[tick]);
                RelayFrame.Draw(ship, Frame);
                break;
            case "Sunpost":
                if (tick == jumps.Length) Reset();
                courier.Step(jumps[tick]);
                CityFrame.Draw(courier, Frame);
                break;
            case "Skyway":
                if (tick == drives.Length) Reset();
                Sky.Step(drives[tick]);
                SkyFrame.Draw(Sky, Frame);
                break;
            default:
                Frame.Begin(1920, 1080);
                if (name is "single" or "alternating" or "cycle64")
                {
                    for (int i = 0; i < 10000; i++)
                        Frame.Sprite(name == "cycle64" ? Cycle[i % Cycle.Length] :
                            name == "single" || i % 2 == 0 ? "a" : "b", new(0, 0, 1, 1),
                            SpriteBox(i, tick));
                }
                else
                {
                    RectangleF half = new(480, 0, 960, 1080);
                    for (int i = 0; i < 50; i++)
                        if (name == "alpha") Frame.Sprite("a", new(0, 0, 1, 1), half);
                        else Frame.LinearGradient(half, Color.FromArgb(128, 10, 90, 250),
                            Color.FromArgb(128, 250, 120, 10), i * 7);
                }
                break;
        }
        Frame.End();
        tick++;
    }
}
