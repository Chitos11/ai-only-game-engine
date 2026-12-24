using System.Text;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Engine.Direct3D11;

/// <summary>A compiled vertex/pixel pair and its matching input layout.</summary>
internal sealed class ShaderPair : IDisposable
{
    private readonly ID3D11VertexShader _vertex;
    private readonly ID3D11PixelShader _pixel;
    private readonly ID3D11InputLayout? _layout;

    public static string Embedded(string file)
    {
        using var stream = typeof(ShaderPair).Assembly.GetManifestResourceStream("Engine.Direct3D11.Shaders." + file)
            ?? throw new InvalidOperationException($"Missing embedded shader {file}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public ShaderPair(ID3D11Device device, string source, string name, bool sky = false,
        InputElementDescription[]? inputs = null)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidDataException($"Empty shader {name}.");
        byte[] utf8 = Encoding.UTF8.GetBytes(source);
        using var vs = Compile(utf8, name, "VSMain", "vs_5_0");
        using var ps = Compile(utf8, name, "PSMain", "ps_5_0");
        try
        {
            _vertex = device.CreateVertexShader(vs);
            _pixel = device.CreatePixelShader(ps);
            if (!sky)
                _layout = device.CreateInputLayout(inputs ??
                    [new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0)], vs);
        }
        catch
        {
            _layout?.Dispose();
            _pixel?.Dispose();
            _vertex?.Dispose();
            throw;
        }
    }

    private static Blob Compile(byte[] source, string name, string entry, string profile)
    {
        // No include handler. An editable shader has no implicit access to local headers.
        var result = Compiler.Compile(source, [], null!, entry, name, profile,
            ShaderFlags.EnableStrictness | ShaderFlags.OptimizationLevel3, EffectFlags.None, out var shader, out var log);
        using (log)
        {
            if (result.Success) return shader;
            shader?.Dispose();
            throw new InvalidDataException($"{name} {entry} ({profile}): {log?.AsString().TrimEnd('\0', '\r', '\n') ?? result.ToString()}");
        }
    }

    public void Bind(ID3D11DeviceContext context)
    {
        context.IASetInputLayout(_layout);
        context.VSSetShader(_vertex);
        context.PSSetShader(_pixel);
    }

    public void Dispose()
    {
        _layout?.Dispose();
        _pixel.Dispose();
        _vertex.Dispose();
    }
}
