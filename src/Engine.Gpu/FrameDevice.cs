using System.Runtime.InteropServices;
using Engine.Rendering;
using static SDL3.SDL;

namespace Engine.Gpu;

/// <summary>Top-down RGBA8 pixels owned by the caller.</summary>
public sealed record FramePixels(int Width, int Height, byte[] Rgba, int SkippedText, int DrawCalls)
{
    public int TruncatedLines { get; init; }
    public IReadOnlyList<string> MissingFonts { get; init; } = [];
    public IReadOnlyList<int> MissingCodePoints { get; init; } = [];
    public IReadOnlyList<FontFallback> Fallbacks { get; init; } = [];
    public IReadOnlyList<string> SyntheticBoldFonts { get; init; } = [];
}

internal sealed class DeviceFailure(string message) : InvalidOperationException(message);

/// <summary>Frame renderer. Create, use and dispose on the same main thread. Owns all registered images.</summary>
public sealed partial class FrameDevice : IDisposable
{
    const GPUTextureFormat Format = GPUTextureFormat.R8G8B8A8Unorm;
    readonly FrameBatch batch = new();
    readonly FontBook fonts;
    Dictionary<string, Texture> images = new(StringComparer.Ordinal);
    readonly string driver = OperatingSystem.IsWindows() ? "direct3d12" : "vulkan";
    readonly int owner = Environment.CurrentManagedThreadId;
    bool video, disposed;
    nint device, pipeline, point, window;
    Texture white, target;
    nint readback, upload, vertices, commands;
    uint uploadCapacity, vertexCapacity, commandCapacity;

    internal string Backend => GetGPUDeviceDriver(device)!;
    internal string DeviceName => GetStringProperty(GetGPUDeviceProperties(device), "SDL.gpu.device.name", "unknown") ?? "unknown";
    internal string? DriverVersion => GetStringProperty(GetGPUDeviceProperties(device), Props.GPUDeviceDriverVersionString, "");
    internal int LastDrawCalls { get; private set; }
    internal int Last2DPipelineBinds { get; private set; }
    internal int Version => GetVersion();
    internal bool DebugMode { get; private set; }

    public FrameDevice()
    {
        fonts = new FontBook(this);
        try
        {
            Check(InitSubSystem(InitFlags.Video));
            video = true;
            device = CreateDevice();
            pipeline = CreatePipeline();
            point = CreatePointSampler();
            white = Upload(1, 1, [255, 255, 255, 255]);
        }
        catch (Exception e)
        {
            Dispose();
            string requirement = driver == "vulkan" ?
                "A Vulkan driver is required. Without a display use SDL_VIDEO_DRIVER=offscreen." :
                "A Direct3D 12 driver is required.";
            throw new InvalidOperationException($"Cannot initialize SDL GPU. {requirement} {e.Message}", e);
        }
    }

    static void Check(bool ok)
    {
        if (!ok) throw new DeviceFailure("SDL GPU: " + GetError());
    }

    static nint Need(nint handle)
    {
        Check(handle != 0);
        return handle;
    }

    void CheckOwner()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Use the SDL GPU device on its creating thread.");
    }

    internal static void DisableUnusedFeatures(uint properties)
    {
        Check(SetBooleanProperty(properties, Props.GPUDeviceCreateFeatureClipDistanceBoolean, false));
        Check(SetBooleanProperty(properties, Props.GPUDeviceCreateFeatureDepthClampingBoolean, false));
        Check(SetBooleanProperty(properties, Props.GPUDeviceCreateFeatureIndirectDrawFirstInstanceBoolean, false));
        Check(SetBooleanProperty(properties, Props.GPUDeviceCreateFeatureAnisotropyBoolean, false));
        // SDL3-CS 3.4.20 does not expose a named constant for this option.
        Check(SetBooleanProperty(properties, "SDL.gpu.device.create.feature.vertex_stage_storage_write", false));
    }

    nint CreateDevice()
    {
        uint properties = CreateProperties();
        Check(properties != 0);
        try
        {
            DisableUnusedFeatures(properties);
            const string debug = "SDL.gpu.device.create.debugmode";
            Check(SetBooleanProperty(properties, debug, Environment.GetEnvironmentVariable("ENGINE_GPU_DEBUG") == "1"));
            DebugMode = GetBooleanProperty(properties, debug, true);
            Check(SetStringProperty(properties, "SDL.gpu.device.create.name", driver));
            Check(SetBooleanProperty(properties, driver == "vulkan"
                ? "SDL.gpu.device.create.shaders.spirv" : "SDL.gpu.device.create.shaders.dxil", true));
            if (driver == "direct3d12")
                Check(SetBooleanProperty(properties, "SDL.gpu.device.create.d3d12.allowtier1resourcebinding", true));
            return Need(CreateGPUDeviceWithProperties(properties));
        }
        finally { DestroyProperties(properties); }
    }

    nint CreatePointSampler() => Need(CreateGPUSampler(device, new GPUSamplerCreateInfo
    {
        MinFilter = GPUFilter.Nearest, MagFilter = GPUFilter.Nearest,
        AddressModeU = GPUSamplerAddressMode.ClampToEdge, AddressModeV = GPUSamplerAddressMode.ClampToEdge,
        AddressModeW = GPUSamplerAddressMode.ClampToEdge
    }));

    nint Shader(bool fragment, string prefix = "", uint uniforms = 0)
    {
        string entry = fragment ? "PSMain" : "VSMain";
        bool spirv = driver == "vulkan";
        string name = $"Engine.Gpu.Shaders.{prefix}{entry}.{(spirv ? "spv" : "dxil")}";
        using var stream = typeof(FrameDevice).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing embedded shader " + name);
        var code = new byte[stream.Length];
        stream.ReadExactly(code);
        var info = new GPUShaderCreateInfo
        {
            Stage = fragment ? GPUShaderStage.Fragment : GPUShaderStage.Vertex,
            Format = spirv ? GPUShaderFormat.SPIRV : GPUShaderFormat.DXIL,
            NumSamplers = !fragment ? 0u : prefix switch
            {
                "" => Batch.Capacity, "Pbr" => 5u, "PbrShadow" => 6u,
                "MaskDepth" or "SurfaceShadow" => 1u, _ => 0u
            },
            NumStorageBuffers = fragment && prefix == "" ? 1u : 0,
            NumUniformBuffers = uniforms
        };
        return Need(CreateGPUShader(device, in info, code, entry));
    }

    unsafe nint CreatePipeline()
    {
        nint vs = Shader(false), ps = 0;
        try
        {
            ps = Shader(true);
            var layout = new GPUVertexBufferDescription { Pitch = (uint)sizeof(Vertex) };
            var attributes = stackalloc GPUVertexAttribute[2];
            attributes[0] = new() { Location = 0, Format = GPUVertexElementFormat.Float2 };
            attributes[1] = new() { Location = 1, Format = GPUVertexElementFormat.Uint, Offset = 8 };
            var color = new GPUColorTargetDescription
            {
                Format = Format,
                BlendState = new()
                {
                    EnableBlend = true,
                    SrcColorBlendFactor = GPUBlendFactor.SrcAlpha,
                    DstColorBlendFactor = GPUBlendFactor.OneMinusSrcAlpha,
                    SrcAlphaBlendFactor = GPUBlendFactor.One, DstAlphaBlendFactor = GPUBlendFactor.OneMinusSrcAlpha,
                    ColorBlendOp = GPUBlendOp.Add, AlphaBlendOp = GPUBlendOp.Add
                }
            };
            var info = new GPUGraphicsPipelineCreateInfo
            {
                VertexShader = vs, FragmentShader = ps, PrimitiveType = GPUPrimitiveType.TriangleList,
                RasterizerState = new() { EnableDepthClip = true },
                VertexInputState = new()
                {
                    VertexBufferDescriptions = (nint)(&layout), NumVertexBuffers = 1,
                    VertexAttributes = (nint)attributes, NumVertexAttributes = 2
                },
                TargetInfo = new() { ColorTargetDescriptions = (nint)(&color), NumColorTargets = 1 }
            };
            return Need(CreateGPUGraphicsPipeline(device, in info));
        }
        finally
        {
            ReleaseGPUShader(device, vs);
            if (ps != 0) ReleaseGPUShader(device, ps);
        }
    }

    internal void RegisterImages(SpriteImages? sprites)
    {
        if (sprites == null) return;
        foreach (var sheet in sprites.Entries)
        {
            var image = sheet.Pixels;
            RegisterImage(sheet.Name, image.Width, image.Height, image.Rgba.Span);
        }
    }

    internal int TextureCount => images.Count;
    internal int ImageUploads { get; private set; }

    // Keep code-registered textures. Neither the next frame nor the game sees a partial upload.
    internal void ReplaceImages(SpriteImages? before, SpriteImages after, Action install)
    {
        CheckOwner();
        var staged = new Dictionary<string, Texture>(images, StringComparer.Ordinal);
        var old = new Dictionary<string, string>(StringComparer.Ordinal);
        if (before != null)
            foreach (var sheet in before.Entries)
            {
                old.Add(sheet.Name, sheet.Sha256);
                staged.Remove(sheet.Name);
            }

        var created = new List<Texture>(after.Entries.Count);
        try
        {
            foreach (var sheet in after.Entries)
            {
                if (staged.ContainsKey(sheet.Name))
                    throw new ArgumentException($"Image '{sheet.Name}' is already registered.");
                if (old.GetValueOrDefault(sheet.Name) == sheet.Sha256)
                {
                    staged.Add(sheet.Name, images[sheet.Name]);
                    old.Remove(sheet.Name);
                    continue;
                }
                var pixels = sheet.Pixels;
                CheckSize(pixels.Width, pixels.Height);
                var texture = Upload(pixels.Width, pixels.Height, pixels.Rgba.Span);
                created.Add(texture);
                staged.Add(sheet.Name, texture);
            }
            install();
        }
        catch
        {
            foreach (var texture in created) ReleaseGPUTexture(device, texture.Handle);
            throw;
        }

        var previous = images;
        images = staged;
        ImageUploads += created.Count;
        foreach (var name in old.Keys) ReleaseGPUTexture(device, previous[name].Handle);
    }

    /// <summary>Copy straight-alpha RGBA8 data. Each name is registered once for this device's lifetime.</summary>
    public void RegisterImage(string name, int width, int height, ReadOnlySpan<byte> rgba)
    {
        CheckOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (images.ContainsKey(name)) throw new ArgumentException($"Image '{name}' is already registered.", nameof(name));
        CheckSize(width, height);
        if (rgba.Length != width * height * 4) throw new ArgumentException("Expected width × height RGBA pixels.", nameof(rgba));
        var image = Upload(width, height, rgba);
        try { images.Add(name, image); }
        catch { ReleaseGPUTexture(device, image.Handle); throw; }
    }

    internal static void CheckSize(int width, int height)
    {
        if (width is <= 0 or > 16384) throw new ArgumentOutOfRangeException(nameof(width), "Expected width from 1 to 16384.");
        if (height is <= 0 or > 16384) throw new ArgumentOutOfRangeException(nameof(height), "Expected height from 1 to 16384.");
    }

    internal void Prepare(Frame2D frame, int width, int height)
    {
        CheckOwner();
        ArgumentNullException.ThrowIfNull(frame);
        CheckSize(width, height);
        if (frame.View != null && scene != null)
            throw new ArgumentException("Canvas expansion does not support registered 3D scenes with fixed-size textures.");
        fonts.Begin();
        batch.Prepare(frame, width, height, images, white, fonts);
    }

    public FramePixels Render(Frame2D frame, int? width = null, int? height = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        CheckOwner();
        int w = width ?? frame.Width, h = height ?? frame.Height;
        try
        {
            Prepare(frame, w, h);
            fonts.UploadChanges();
            return RenderPrepared(w, h);
        }
        finally { fonts.Trim(); }
    }

    internal bool Attach(nint handle, bool vsync)
    {
        CheckOwner();
        Check(ClaimWindowForGPUDevice(device, handle));
        window = handle;
        // SDL claims a window in SDR with VSync. Some compositors only support that mode.
        return vsync || !WindowSupportsGPUPresentMode(device, handle, GPUPresentMode.Immediate) ||
            !SetGPUSwapchainParameters(device, handle, GPUSwapchainComposition.SDR, GPUPresentMode.Immediate);
    }

    internal bool Present(Frame2D frame, bool capture, out FramePixels? pixels)
    {
        CheckOwner();
        pixels = null;
        nint cmd = Need(AcquireGPUCommandBuffer(device)), swap = 0;
        try
        {
            // Let the swapchain bound the number of queued frames without draining the GPU.
            Check(WaitAndAcquireGPUSwapchainTexture(cmd, window, out swap, out uint w, out uint h));
            if (swap == 0) return false;
            // A resize between input and acquisition invalidates this layout. Redraw on the next frame.
            if (frame.View is { Window: var size } && (size.Width != w || size.Height != h)) return false;
            Prepare(frame, (int)w, (int)h);
            fonts.UploadChanges();
            pixels = RenderPrepared((int)w, (int)h, ref cmd, swap, capture);
            return true;
        }
        finally
        {
            // An acquired swapchain texture must be submitted, even on a game drawing error.
            if (cmd != 0)
            {
                if (swap == 0) CancelGPUCommandBuffer(cmd);
                else SubmitGPUCommandBuffer(cmd);
            }
            fonts.Trim();
        }
    }

    internal bool TextIncomplete => fonts.Skipped != 0 || fonts.Truncated != 0;

    FramePixels RenderPrepared(int w, int h)
    {
        var cmd = Need(AcquireGPUCommandBuffer(device));
        try { return RenderPrepared(w, h, ref cmd, 0, true)!; }
        finally { if (cmd != 0) CancelGPUCommandBuffer(cmd); }
    }

    FramePixels? RenderPrepared(int w, int h, ref nint cmd, nint swap, bool capture)
    {
        Resize(w, h);
        SamplerSlots = 0;
        ModelSamplerBinds = 0;
        LastDrawCalls = batch.Batches.Length + (scene?.Render(cmd) ?? 0);
        Stage();
        if (!batch.Vertices.IsEmpty) CopyBuffers(cmd);
        Draw(cmd);
        // The swapchain is write-only. Present the very same RGBA image used for readback.
        if (swap != 0)
        {
            var blit = new GPUBlitInfo
            {
                Source = new() { Texture = target.Handle, W = (uint)w, H = (uint)h },
                Destination = new() { Texture = swap, W = (uint)w, H = (uint)h },
                LoadOp = GPULoadOp.DontCare, Filter = GPUFilter.Nearest
            };
            BlitGPUTexture(cmd, in blit);
        }
        if (capture)
        {
            var pass = Need(BeginGPUCopyPass(cmd));
            var from = Region(target);
            var to = new GPUTextureTransferInfo { TransferBuffer = readback, PixelsPerRow = Pitch(w) / 4, RowsPerLayer = (uint)h };
            DownloadFromGPUTexture(pass, in from, in to);
            EndGPUCopyPass(pass);
        }
        Submit(ref cmd, wait: capture);
        if (!capture) return null;
        var pixels = new byte[w * h * 4];
        Read(pixels, w, h);
        return fonts.Result(w, h, pixels, batch.Batches.Length);
    }

    // SDL D3D12 rolls both descriptor heaps over together, discarding the unused tail.
    // Count depth masks, scene sets and then the four samplers in each 2D batch.
    internal const int SamplerCapacity = 2048;
    internal bool BoundSamplerHeaps { get; init; } = OperatingSystem.IsWindows();
    internal int SamplerSlots { get; private set; }
    bool ReserveSamplers(int count)
    {
        bool rollover = SamplerSlots + count > SamplerCapacity;
        if (BoundSamplerHeaps && rollover && SamplerSlots < SamplerCapacity)
            throw new InvalidOperationException($"Sampler set of {count} would cross the heap at {SamplerSlots}.");
        SamplerSlots = rollover ? count : SamplerSlots + count;
        return rollover;
    }

    void Draw(nint cmd)
    {
        var targetInfo = new GPUColorTargetInfo
        {
            Texture = target.Handle, Cycle = true, LoadOp = GPULoadOp.Clear, StoreOp = GPUStoreOp.Store,
            ClearColor = new() { R = 6 / 255f, G = 10 / 255f, B = 20 / 255f, A = 1 }
        };
        var pass = Need(BeginGPURenderPass(cmd, new ReadOnlySpan<GPUColorTargetInfo>(in targetInfo), 1, 0));
        try
        {
            Last2DPipelineBinds = 0;
            if (batch.Vertices.IsEmpty) return;
            // SDL D3D12 replaces both descriptor heaps when its 2048 samplers run out.
            // Rebinding the pipeline marks the command stream dirty even though its
            // buffer handle is unchanged. SDL writes samplers first, then the stream
            // into the new heap. A scene may already have populated this heap.
            var binding = new GPUBufferBinding { Buffer = vertices };
            Span<GPUTextureSamplerBinding> samplers = stackalloc GPUTextureSamplerBinding[Batch.Capacity];
            var runs = batch.Batches;
            for (int index = 0; index < runs.Length; ++index)
            {
                if (ReserveSamplers(Batch.Capacity) || index == 0)
                {
                    BindGPUGraphicsPipeline(pass, pipeline);
                    Last2DPipelineBinds++;
                    BindGPUVertexBuffers(pass, 0, new ReadOnlySpan<GPUBufferBinding>(in binding), 1);
                    BindGPUFragmentStorageBuffers(pass, 0, new ReadOnlySpan<nint>(in commands), 1);
                }
                ref readonly var run = ref runs[index];
                for (int i = 0; i < Batch.Capacity; ++i)
                {
                    nint texture = run.Textures[i];
                    samplers[i] = new() { Texture = texture != 0 ? texture : white.Handle, Sampler = point };
                }
                BindGPUFragmentSamplers(pass, 0, samplers, Batch.Capacity);
                DrawGPUPrimitives(pass, run.Count, 1, run.Start, 0);
            }
        }
        finally { EndGPURenderPass(pass); }
    }

    public void Dispose()
    {
        if (disposed) return;
        CheckOwner();
        disposed = true;
        if (device != 0)
        {
            WaitIdle();
            scene?.Dispose();
            fonts.Dispose();
            if (readback != 0) ReleaseGPUTransferBuffer(device, readback);
            if (upload != 0) ReleaseGPUTransferBuffer(device, upload);
            if (vertices != 0) ReleaseGPUBuffer(device, vertices);
            if (commands != 0) ReleaseGPUBuffer(device, commands);
            if (target.Handle != 0) ReleaseGPUTexture(device, target.Handle);
            if (white.Handle != 0) ReleaseGPUTexture(device, white.Handle);
            foreach (var image in images.Values) ReleaseGPUTexture(device, image.Handle);
            if (pipeline != 0) ReleaseGPUGraphicsPipeline(device, pipeline);
            if (point != 0) ReleaseGPUSampler(device, point);
            if (window != 0) ReleaseWindowFromGPUDevice(device, window);
            DestroyGPUDevice(device);
        }
        if (video) QuitSubSystem(InitFlags.Video);
    }
}
