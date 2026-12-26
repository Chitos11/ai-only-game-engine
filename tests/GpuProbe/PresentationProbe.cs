using Color = System.Drawing.Color;
using Engine.Gpu;
using Engine.Rendering;
using Skyway;
using static SDL3.SDL;

internal static partial class WindowProbe
{
    // Submit bursts before reading a random frame. Reuse the same textures and lists while
    // their contents change, including a glyph upload and a resize of both geometry buffers.
    static void Presentation(bool scene)
    {
        var game = SkyGame.Load("samples/Skyway/data/level.json");
        var font = File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf");
        void Load(FrameDevice device)
        {
            device.RegisterFont("Test", font);
            if (scene) device.RegisterScene("sky", 256, 144, r => new SkyScene(r).Draw(game));
        }
        FrameDevice display = null!;
        using var surface = new WindowSurface("Queued frames", new(256, 144), false, Console.WriteLine,
            d => { display = d; Load(d); });
        using var reference = new FrameDevice();
        Load(reference);
        var random = new Random(3070);
        var frame = new Frame2D();
        for (int i = 0; i < 48; i++)
        {
            if (scene) game.Step(new(0, -1));
            frame.Begin(256, 144);
            if (scene) frame.Sprite("sky", new(0, 0, 256, 144), new(0, 0, 256, 144));
            frame.Rectangle(new(i * 4, 15, 40, 40), Color.FromArgb(i * 5, 250 - i * 5, 45));
            frame.Text(i < 20 ? "A" : "A한글", new(10, 80, 160, 50), "Test", 16, Color.White);
            if (i >= 32)
                for (int j = 0; j < 4096; j++)
                    frame.Rectangle(new(j % 256, j / 256 + 120, 1, 1), Color.FromArgb(j % 256, i, 0));
            frame.End();

            bool capture = i is 20 or 32 || i > 2 && random.Next(6) == 0;
            int waits = display.IdleWaits;
            FramePixels? pixels;
            for (int attempt = 0; ; attempt++)
            {
                PumpEvents();
                if (surface.Present(frame, capture, out pixels)) break;
                Require(attempt < 500, "presentation timed out");
                Delay(2);
            }
            if (i == 0)
            {
                Require(display.IdleWaits > waits, "first glyph upload did not synchronize");
                continue;
            }
            if (!capture)
            {
                Require(display.IdleWaits == waits, $"display-only frame {i} waited for GPU idle");
                continue;
            }
            Require(display.IdleWaits > waits, "capture did not synchronize");
            var expected = reference.Render(frame, pixels!.Width, pixels.Height);
            Require(pixels.Rgba.AsSpan().SequenceEqual(expected.Rgba), $"queued frame {i} (3D={scene})");
        }
        Console.WriteLine($"Queued window frames matched render (3D={scene})");
    }
}
