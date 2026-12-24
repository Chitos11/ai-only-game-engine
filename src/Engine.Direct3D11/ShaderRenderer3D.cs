using System.Numerics;
using System.Runtime.InteropServices;
using Engine.ThreeD;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace Engine.Direct3D11;

public enum ShaderDriver { Hardware, Warp }

public sealed class GraphicsUnavailableException(string message) : InvalidOperationException(message);

/// <summary>Single-threaded D3D11 renderer with a depth target and on-demand BGRA readback.</summary>
public sealed class ShaderRenderer3D : IRenderer3D, IDisposable
{
    // Keep these layouts in sync with b0 and b1 in Shaders/Surface.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Frame(Matrix4x4 ViewProjection, Vector4 EyeTime, Vector4 SunAmbient,
        Vector4 SkyTop, Vector4 SkyBottom);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ObjectData(Matrix4x4 Model, Vector4 BaseColor, Vector4 Material);

    private sealed class Geometry(ID3D11Buffer vertices, ID3D11Buffer indices) : IDisposable
    {
        public void Bind(ID3D11DeviceContext context)
        {
            context.IASetVertexBuffer(0, vertices, 12, 0);
            context.IASetIndexBuffer(indices, Format.R32_UInt, 0);
        }

        public void Dispose() { indices.Dispose(); vertices.Dispose(); }
    }

    private readonly Stack<IDisposable> _resources = new();
    private readonly Dictionary<Mesh3D, Geometry> _meshes = [];
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11Texture2D _color, _staging;
    private readonly ID3D11RenderTargetView _target;
    private readonly ID3D11DepthStencilView _depth;
    private readonly ID3D11RasterizerState _back, _twoSided;
    private readonly ID3D11Buffer _frame, _object;
    private readonly ShaderPair _sky;
    private ShaderPair _surface;
    private readonly int[] _pixels;
    private bool _started, _dirty, _disposed;

    public int Width { get; }
    public int Height { get; }
    public string Adapter { get; }
    public ShaderDriver Driver { get; }
    public bool CullBackFaces { get; set; }
    public Vector3 LightDirection { get; set; } = new(-.6f, 1, .32f);
    public float Ambient { get; set; } = .62f;
    public float TimeSeconds { get; set; }
    public float FogDensity { get; set; }
    public Vector4 Material { get; set; }

    public ShaderRenderer3D(int width, int height, ShaderDriver driver = ShaderDriver.Hardware,
        string? source = null, string name = "Surface.hlsl")
    {
        if (width is <= 0 or > 16384) throw new ArgumentOutOfRangeException(nameof(width));
        if (height is <= 0 or > 16384) throw new ArgumentOutOfRangeException(nameof(height));
        Width = width;
        Height = height;
        Driver = driver;
        _pixels = new int[checked(width * height)];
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
            if (hr.Failure) throw new GraphicsUnavailableException($"Direct3D 11 {driver} device unavailable ({hr}).");
            _device = Own(device);
            _context = Own(context);
            using var dxgi = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            Adapter = adapter.Description.Description.TrimEnd('\0');

            _color = Texture(Format.B8G8R8A8_UNorm, BindFlags.RenderTarget);
            _staging = Texture(Format.B8G8R8A8_UNorm, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
            _target = Own(_device.CreateRenderTargetView(_color));
            var depthTexture = Texture(Format.D32_Float, BindFlags.DepthStencil);
            _depth = Own(_device.CreateDepthStencilView(depthTexture));
            var raster = RasterizerDescription.CullBack;
            raster.FrontCounterClockwise = true;
            _back = Own(_device.CreateRasterizerState(raster));
            raster.CullMode = CullMode.None;
            _twoSided = Own(_device.CreateRasterizerState(raster));
            _frame = Own(_device.CreateBuffer((uint)Marshal.SizeOf<Frame>(), BindFlags.ConstantBuffer));
            _object = Own(_device.CreateBuffer((uint)Marshal.SizeOf<ObjectData>(), BindFlags.ConstantBuffer));
            _sky = Own(new ShaderPair(_device, ShaderPair.Embedded("Sky.hlsl"), "Sky.hlsl", true));
            _surface = new ShaderPair(_device, source ?? ShaderPair.Embedded("Surface.hlsl"), name);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private T Own<T>(T resource) where T : IDisposable
    {
        _resources.Push(resource);
        return resource;
    }

    private ID3D11Texture2D Texture(Format format, BindFlags bind,
        ResourceUsage usage = ResourceUsage.Default, CpuAccessFlags cpu = CpuAccessFlags.None) =>
        Own(_device.CreateTexture2D(new Texture2DDescription(format, (uint)Width, (uint)Height, 1, 1, bind, usage, cpu)));

    /// <summary>Compile and install both stages. A failed compilation leaves the previous program intact.</summary>
    public void SetShader(string source, string name = "Surface.hlsl")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var replacement = new ShaderPair(_device, source, name);
        _surface.Dispose();
        _surface = replacement;
        if (_started) _surface.Bind(_context);
    }

    private static Vector4 Color(int rgb, float alpha) =>
        new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);

    public void Begin(Camera3D camera, int skyTop, int skyBottom)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!(LightDirection.LengthSquared() > 0 && float.IsFinite(LightDirection.LengthSquared())))
            throw new ArgumentException("Use a finite nonzero light direction.");
        if (!(Ambient >= 0 && Ambient <= 1 && FogDensity >= 0 && float.IsFinite(FogDensity) && float.IsFinite(TimeSeconds)))
            throw new ArgumentException("Invalid lighting, fog or time.");
        var frame = new Frame(camera.ViewProjection(Width, Height), new(camera.Position, TimeSeconds),
            new(Vector3.Normalize(LightDirection), Ambient), Color(skyTop, 1), Color(skyBottom, FogDensity));
        _context.UpdateSubresource(frame, _frame);
        _context.VSSetConstantBuffer(0, _frame);
        _context.PSSetConstantBuffer(0, _frame);
        _context.VSSetConstantBuffer(1, _object);
        _context.PSSetConstantBuffer(1, _object);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.RSSetViewport(0, 0, Width, Height);
        _context.RSSetState(_twoSided);
        _context.OMSetRenderTargets(_target, null);
        _sky.Bind(_context);
        _context.Draw(3, 0);
        _context.OMSetRenderTargets(_target, _depth);
        _context.ClearDepthStencilView(_depth, DepthStencilClearFlags.Depth, 1, 0);
        _surface.Bind(_context);
        _started = _dirty = true;
    }

    public void Draw(Mesh3D mesh, Matrix4x4 model, int color, bool lit = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_started) throw new InvalidOperationException("Call Begin with a camera before drawing.");
        if (!_meshes.TryGetValue(mesh, out var geometry))
        {
            var vertices = _device.CreateBuffer(mesh.Positions, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            try
            {
                var indices = _device.CreateBuffer(mesh.TriangleIndices, BindFlags.IndexBuffer, ResourceUsage.Immutable);
                geometry = new(vertices, indices);
                _meshes.Add(mesh, geometry);
            }
            catch { vertices.Dispose(); throw; }
        }
        geometry.Bind(_context);
        _context.RSSetState(CullBackFaces ? _back : _twoSided);
        var data = new ObjectData(model, Color(color, lit ? 1 : 0), Material);
        _context.UpdateSubresource(data, _object);
        _context.DrawIndexed((uint)mesh.TriangleIndices.Length, 0, 0);
        _dirty = true;
    }

    public void ReleaseMesh(Mesh3D mesh)
    {
        if (_meshes.Remove(mesh, out var buffers)) buffers.Dispose();
    }

    public ReadOnlySpan<int> Pixels
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_dirty) return _pixels;
            _context.CopyResource(_staging, _color);
            var mapped = _context.Map(_staging, 0, MapMode.Read, MapFlags.None);
            try
            {
                if (mapped.RowPitch == Width * sizeof(int))
                    Marshal.Copy(mapped.DataPointer, _pixels, 0, _pixels.Length);
                else
                    for (int y = 0; y < Height; y++)
                        Marshal.Copy(mapped.DataPointer + checked((int)mapped.RowPitch * y), _pixels, y * Width, Width);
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
        _context?.ClearState();
        _surface?.Dispose();
        foreach (var geometry in _meshes.Values) geometry.Dispose();
        _meshes.Clear();
        while (_resources.TryPop(out var resource)) resource.Dispose();
    }
}
