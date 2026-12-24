using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace Engine.Direct3D11;

/// <summary>Single-threaded, top-left origin, straight-alpha ARGB textures. Use Begin, Draw, End, then Present or Pixels.</summary>
public sealed class SpriteRenderer2D : IDisposable
{
    private const int Capacity = 1024;
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Vertex(Vector2 Position, Vector2 Uv, uint Color);
    private readonly record struct Item(SpriteTexture Texture, SpriteBlend Blend, int Layer, int Order,
        Vertex A, Vertex B, Vertex C, Vertex D);

    private readonly List<Item> _items = [];
    private readonly HashSet<SpriteTexture> _textures = [];
    private readonly Stack<IDisposable> _resources = new();
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11Texture2D _color;
    private readonly ID3D11RenderTargetView _target;
    private readonly ID3D11RasterizerState _raster;
    private readonly ID3D11Buffer _vertices, _indices;
    private readonly ID3D11BlendState _alpha, _add;
    private readonly ID3D11SamplerState _sampler;
    private ShaderPair _shader;
    private Matrix3x2 _view;
    private bool _drawing, _complete, _dirty, _disposed;
    private int[]? _pixels;
    private ID3D11Texture2D? _staging;
    private IDXGISwapChain1? _swap;
    private nint _window;

    public int Width { get; }
    public int Height { get; }
    public ShaderDriver Driver { get; }
    public string Adapter { get; }
    public int VisibleSprites { get; private set; }
    public int DrawCalls { get; private set; }
    public static string DefaultShader => ShaderPair.Embedded("Sprite.hlsl");

    public SpriteRenderer2D(int width, int height, ShaderDriver driver = ShaderDriver.Hardware)
    {
        CheckSize(width, height);
        (Width, Height, Driver) = (width, height, driver);
        var type = driver switch
        {
            ShaderDriver.Hardware => DriverType.Hardware,
            ShaderDriver.Warp => DriverType.Warp,
            _ => throw new ArgumentOutOfRangeException(nameof(driver))
        };
        try
        {
            var hr = D3D11.D3D11CreateDevice(IntPtr.Zero, type, DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0], out var device, out var context);
            if (hr.Failure) throw new GraphicsUnavailableException($"Direct3D 11 {driver} unavailable ({hr}).");
            _device = Own(device);
            _context = Own(context);
            using var dxgi = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            Adapter = adapter.Description.Description.TrimEnd('\0');
            _color = Own(_device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,
                (uint)width, (uint)height, 1, 1, BindFlags.RenderTarget)));
            _target = Own(_device.CreateRenderTargetView(_color));
            _raster = Own(_device.CreateRasterizerState(RasterizerDescription.CullNone));
            _alpha = Own(_device.CreateBlendState(new BlendDescription(Blend.SourceAlpha, Blend.InverseSourceAlpha,
                Blend.One, Blend.InverseSourceAlpha)));
            _add = Own(_device.CreateBlendState(new BlendDescription(Blend.SourceAlpha, Blend.One, Blend.Zero, Blend.One)));
            _sampler = Own(_device.CreateSamplerState(SamplerDescription.PointClamp));
            _vertices = Own(_device.CreateBuffer((uint)(Capacity * 4 * Marshal.SizeOf<Vertex>()),
                BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
            var indices = new ushort[Capacity * 6];
            for (int i = 0; i < Capacity; i++)
            {
                int j = i * 6, v = i * 4;
                indices[j] = indices[j + 3] = (ushort)v;
                indices[j + 1] = (ushort)(v + 1);
                indices[j + 2] = indices[j + 4] = (ushort)(v + 2);
                indices[j + 5] = (ushort)(v + 3);
            }
            _indices = Own(_device.CreateBuffer(indices, BindFlags.IndexBuffer, ResourceUsage.Immutable));
            _shader = Compile(DefaultShader, "Sprite.hlsl");
        }
        catch { Dispose(); throw; }
    }

    private static void CheckSize(int width, int height)
    {
        if (width is <= 0 or > 16384) throw new ArgumentOutOfRangeException(nameof(width));
        if (height is <= 0 or > 16384) throw new ArgumentOutOfRangeException(nameof(height));
    }

    private T Own<T>(T resource) where T : IDisposable
    {
        _resources.Push(resource);
        return resource;
    }

    private ShaderPair Compile(string source, string name) => new(_device, source, name, inputs:
    [
        new("POSITION", 0, Format.R32G32_Float, 0, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, 8, 0),
        new("COLOR", 0, Format.R8G8B8A8_UNorm, 16, 0)
    ]);

    public void SetShader(string source, string name = "Sprite.hlsl")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_drawing) throw new InvalidOperationException("Finish the frame before replacing shaders.");
        var replacement = Compile(source, name);
        _shader.Dispose();
        _shader = replacement;
    }

    public SpriteTexture CreateTexture(int width, int height, ReadOnlySpan<int> argb)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CheckSize(width, height);
        if (width * height != argb.Length) throw new ArgumentException("Expected one ARGB value per pixel.");
        using var texture = _device.CreateTexture2D(argb, Format.B8G8R8A8_UNorm, (uint)width, (uint)height,
            usage: ResourceUsage.Immutable);
        var result = new SpriteTexture(this, _device.CreateShaderResourceView(texture), width, height);
        _textures.Add(result);
        return result;
    }

    internal void Release(SpriteTexture texture)
    {
        if (_drawing && _items.Exists(item => item.Texture == texture))
            throw new InvalidOperationException("Cannot release a texture queued for drawing before End.");
        _textures.Remove(texture);
    }

    public void Begin(uint clear = 0xff000000, Matrix3x2? view = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_drawing) throw new InvalidOperationException("Previous frame has not ended.");
        _view = view ?? Matrix3x2.Identity;
        _context.OMSetRenderTargets(_target, null);
        _context.ClearRenderTargetView(_target, new Color4(((clear >> 16) & 255) / 255f, ((clear >> 8) & 255) / 255f,
            (clear & 255) / 255f, (clear >> 24) / 255f));
        _context.RSSetViewport(0, 0, Width, Height);
        _context.RSSetState(_raster);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetVertexBuffer(0, _vertices, (uint)Marshal.SizeOf<Vertex>(), 0);
        _context.IASetIndexBuffer(_indices, Format.R16_UInt, 0);
        _context.PSSetSampler(0, _sampler);
        _shader.Bind(_context);
        DrawCalls = VisibleSprites = 0;
        _complete = false;
        _drawing = true;
    }

    public void Draw(SpriteTexture texture, Matrix3x2 transform, SpriteRegion? region = null,
        int layer = 0, uint tint = 0xffffffff, SpriteBlend blend = SpriteBlend.Alpha)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_drawing) throw new InvalidOperationException("Begin a frame before drawing.");
        ObjectDisposedException.ThrowIf(texture.Owner == null, texture);
        if (texture.Owner != this) throw new ArgumentException("Texture belongs to another renderer.");
        if (blend is not (SpriteBlend.Alpha or SpriteBlend.Additive)) throw new ArgumentOutOfRangeException(nameof(blend));
        var r = region ?? new SpriteRegion(0, 0, texture.Width, texture.Height);
        if (r.X < 0 || r.Y < 0 || r.Width < 1 || r.Height < 1 ||
            r.X > texture.Width - r.Width || r.Y > texture.Height - r.Height)
            throw new ArgumentException("Region falls outside the atlas.");

        var model = Matrix3x2.CreateTranslation(-r.Pivot) * transform * _view;
        var size = r.PackedClockwise ? new Vector2(r.Height, r.Width) : new Vector2(r.Width, r.Height);
        var a = model.Translation;
        var b = Vector2.Transform(new(size.X, 0), model);
        var c = Vector2.Transform(size, model);
        var d = Vector2.Transform(new(0, size.Y), model);
        var min = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
        var max = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
        if (max.X <= 0 || max.Y <= 0 || min.X >= Width || min.Y >= Height) return;

        var scale = new Vector2(2f / Width, -2f / Height);
        var offset = new Vector2(-1, 1);
        var uv = new Vector2(texture.Width, texture.Height);
        var uv0 = new Vector2(r.X, r.Y) / uv;
        var uv1 = new Vector2(r.X + r.Width, r.Y) / uv;
        var uv2 = new Vector2(r.X + r.Width, r.Y + r.Height) / uv;
        var uv3 = new Vector2(r.X, r.Y + r.Height) / uv;
        if (r.PackedClockwise) (uv0, uv1, uv2, uv3) = (uv1, uv2, uv3, uv0);
        uint rgba = (tint & 0xff00ff00) | ((tint >> 16) & 255) | ((tint & 255) << 16);
        _items.Add(new(texture, blend, layer, _items.Count,
            new(a * scale + offset, uv0, rgba), new(b * scale + offset, uv1, rgba),
            new(c * scale + offset, uv2, rgba), new(d * scale + offset, uv3, rgba)));
    }

    public void End()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_drawing) throw new InvalidOperationException("No active frame.");
        try
        {
            _items.Sort(static (a, b) => (a.Layer, a.Order).CompareTo((b.Layer, b.Order)));
            for (int i = 0; i < _items.Count;)
            {
                var first = _items[i];
                int count = 0;
                var mapped = _context.Map(_vertices, MapMode.WriteDiscard, MapFlags.None);
                try
                {
                    var buffer = mapped.AsSpan<Vertex>(Capacity * 4);
                    while (i < _items.Count && count < Capacity)
                    {
                        var sprite = _items[i];
                        if (sprite.Texture != first.Texture || sprite.Blend != first.Blend) break;
                        int v = count++ * 4;
                        buffer[v] = sprite.A;
                        buffer[v + 1] = sprite.B;
                        buffer[v + 2] = sprite.C;
                        buffer[v + 3] = sprite.D;
                        i++;
                    }
                }
                finally { _context.Unmap(_vertices, 0); }
                _context.PSSetShaderResource(0, first.Texture.View);
                _context.OMSetBlendState(first.Blend == SpriteBlend.Alpha ? _alpha : _add);
                _context.DrawIndexed((uint)count * 6, 0, 0);
                DrawCalls++;
            }
            VisibleSprites = _items.Count;
            _complete = _dirty = true;
        }
        finally
        {
            _items.Clear();
            _drawing = false;
            _context.PSUnsetShaderResource(0);
        }
    }

    private void CheckFrame()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_complete) throw new InvalidOperationException("Finish the frame first.");
    }

    /// <summary>Present directly to one HWND. DXGI stretches the fixed-size target to its client area.</summary>
    public void Present(nint window, bool vsync = true)
    {
        CheckFrame();
        if (window == 0) throw new ArgumentException("A live window handle is required.");
        if (_swap == null)
        {
            using var dxgi = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            using var factory = adapter.GetParent<IDXGIFactory2>();
            var description = new SwapChainDescription1((uint)Width, (uint)Height, Format.B8G8R8A8_UNorm,
                false, Usage.RenderTargetOutput, 2, Scaling.Stretch, SwapEffect.FlipDiscard);
            _swap = Own(factory.CreateSwapChainForHwnd(_device, window, description));
            _window = window;
        }
        if (window != _window) throw new ArgumentException("This renderer is already attached to a window.");
        using var back = _swap.GetBuffer<ID3D11Texture2D>(0);
        _context.CopyResource(back, _color);
        _swap.Present(vsync ? 1u : 0u, PresentFlags.None).CheckError();
    }

    public ReadOnlySpan<int> Pixels
    {
        get
        {
            CheckFrame();
            if (!_dirty) return _pixels;
            _pixels ??= new int[Width * Height];
            _staging ??= Own(_device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,
                (uint)Width, (uint)Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read)));
            _context.CopyResource(_staging, _color);
            var map = _context.Map(_staging, 0, MapMode.Read, MapFlags.None);
            try
            {
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(map.DataPointer + checked((int)map.RowPitch * y), _pixels, y * Width, Width);
            }
            finally { _context.Unmap(_staging, 0); }
            _dirty = false;
            return _pixels;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _drawing = false;
        _items.Clear();
        _context?.ClearState();
        _shader?.Dispose();
        foreach (var texture in _textures.ToArray()) texture.Dispose();
        while (_resources.TryPop(out var resource)) resource.Dispose();
    }
}
