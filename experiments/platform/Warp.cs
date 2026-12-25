#if WINDOWS
using System.Diagnostics;
using Engine.Direct3D11;
using SDL;
using static SDL.SDL3;

sealed unsafe class D3D11Renderer : IRenderer
{
    readonly SpriteRenderer2D renderer;
    public long WaitTicks { get; private set; }
    readonly SpriteTexture[] images;
    readonly bool vsync;
    readonly nint handle;
    readonly SpriteBlend blend;
    public string DeviceName => renderer.Adapter;
    public int DrawCalls => renderer.DrawCalls;
    public double CompileMs { get; }

    public D3D11Renderer(string variant, SDL_Window* window, bool sync, int width, int height, bool hardware)
    {
        renderer = new(width, height, hardware ? ShaderDriver.Hardware : ShaderDriver.Warp);
        try
        {
            string source = Shaders.Source(variant);
            var timer = Stopwatch.StartNew();
            renderer.SetShader(source, "Sprite.hlsl");
            CompileMs = timer.Elapsed.TotalMilliseconds;
            images = Scene.Images.Select(p => renderer.CreateTexture(Scene.Size, Scene.Size, p)).ToArray();
            blend = variant == "blend" ? SpriteBlend.Additive : SpriteBlend.Alpha;
            vsync = sync;
            if (window != null)
            {
                handle = SDL_GetPointerProperty(SDL_GetWindowProperties(window), "SDL.window.win32.hwnd", 0);
                Session.Check(handle != 0);
            }
        }
        catch { renderer.Dispose(); throw; }
    }

    public bool Frame(Scene scene, int frame)
    {
        renderer.Begin(Scene.Clear, Scene.Camera(frame));
        foreach (var s in scene.Sprites)
            renderer.Draw(images[s.Texture], s.Model, layer: s.Layer, blend: blend);
        renderer.End();
        if (handle != 0)
        {
            long start = Stopwatch.GetTimestamp();
            renderer.Present(handle, vsync);
            WaitTicks = Stopwatch.GetTimestamp() - start;
        }
        return true;
    }

    public byte[] Read()
    {
        byte[] rgba = new byte[Scene.Width * Scene.Height * 4];
        int i = 0;
        foreach (int pixel in renderer.Pixels)
        {
            rgba[i++] = (byte)(pixel >> 16);
            rgba[i++] = (byte)(pixel >> 8);
            rgba[i++] = (byte)pixel;
            rgba[i++] = (byte)(pixel >> 24);
        }
        return rgba;
    }

    public void Dispose() => renderer.Dispose();
}
#endif
