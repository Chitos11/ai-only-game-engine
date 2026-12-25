using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;
using static SDL.SDL_GPUBlendFactor;
using static SDL.SDL_GPUVertexElementFormat;
using static Session;

sealed unsafe class Gpu : IRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Vertex(Vector2 Position, Vector2 Uv, uint Tint);
    readonly int W, H;
    const int Size = Scene.Size;
    public long WaitTicks { get; private set; }
    public string? DriverVersion => SDL_GetStringProperty(SDL_GetGPUDeviceProperties(device), "SDL.gpu.device.driver_version", "");
    const SDL_GPUTextureFormat Format = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM;
    readonly SDL_GPUDevice* device;
    readonly SDL_Window* window;
    readonly SDL_GPUTexture* target;
    readonly SDL_GPUTexture*[] images = new SDL_GPUTexture*[2];
    readonly SDL_GPUSampler* sampler;
    readonly SDL_GPUBuffer* vertices;
    readonly SDL_GPUTransferBuffer* staging;
    readonly SDL_GPUGraphicsPipeline* pipeline;
    readonly uint bytes;
    readonly Sprite[] sorted;
    public string DeviceName => Name(device);
    public int DrawCalls { get; private set; }
    public double CompileMs { get; }

    public Gpu(string driver, string variant, int count, SDL_Window* display, bool vsync,
        int width, int height, bool dxbc)
    {
        (W, H) = (width, height);
        var code = Shaders.Compile(dxbc ? "dxbc" : driver, variant);
        CompileMs = code.Ms;
        sorted = new Sprite[count];
        device = Device(driver, dxbc);
        try
        {
            if (SDL_GetGPUDeviceDriver(device) != driver) throw new InvalidDataException("GPU driver mismatch");
            if (display != null)
            {
                Check(SDL_ClaimWindowForGPUDevice(device, display));
                window = display;
                var mode = vsync ? SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC : SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_IMMEDIATE;
                if (!SDL_WindowSupportsGPUPresentMode(device, window, mode))
                    throw new InvalidOperationException($"Unsupported present mode {mode}");
                Check(SDL_SetGPUSwapchainParameters(device, window, SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR, mode));
            }
            pipeline = Pipeline(code.Vertex, code.Fragment, dxbc ? "dxbc" : driver, variant == "blend");
            target = Texture((uint)W, (uint)H, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET |
                                   SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            var clamp = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE;
            var info = new SDL_GPUSamplerCreateInfo { address_mode_u = clamp, address_mode_v = clamp, address_mode_w = clamp };
            sampler = (SDL_GPUSampler*)Need(SDL_CreateGPUSampler(device, &info));
            bytes = (uint)(count * 6 * sizeof(Vertex));
            var buffer = new SDL_GPUBufferCreateInfo { usage = SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, size = bytes };
            vertices = (SDL_GPUBuffer*)Need(SDL_CreateGPUBuffer(device, &buffer));
            staging = Transfer(Math.Max(bytes, 2 * Size * Size * 4));
            UploadImages();
        }
        catch { Dispose(); throw; }
    }

    SDL_GPUTransferBuffer* Transfer(uint size, bool read = false)
    {
        var info = new SDL_GPUTransferBufferCreateInfo { size = size,
            usage = read ? SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD :
                SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD };
        return (SDL_GPUTransferBuffer*)Need(SDL_CreateGPUTransferBuffer(device, &info));
    }

    SDL_GPUTexture* Texture(uint w, uint h, SDL_GPUTextureUsageFlags usage)
    {
        var info = new SDL_GPUTextureCreateInfo { width = w, height = h, format = Format,
            layer_count_or_depth = 1, num_levels = 1, usage = usage };
        return (SDL_GPUTexture*)Need(SDL_CreateGPUTexture(device, &info));
    }

    SDL_GPUShader* Shader(byte[] code, string driver, bool pixel)
    {
        fixed (byte* data = code, entry = pixel ? "PSMain\0"u8 : "VSMain\0"u8)
        {
            var info = new SDL_GPUShaderCreateInfo
            {
                code = data, code_size = (nuint)code.Length, entrypoint = entry,
                stage = pixel ? SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_FRAGMENT : SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_VERTEX,
                format = driver == "vulkan" ? SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV :
                    driver == "dxbc" ? SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXBC : SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL,
                num_samplers = pixel ? 1u : 0
            };
            return (SDL_GPUShader*)Need(SDL_CreateGPUShader(device, &info));
        }
    }

    SDL_GPUGraphicsPipeline* Pipeline(byte[] vs, byte[] ps, string driver, bool wrong)
    {
        var vertex = Shader(vs, driver, false);
        SDL_GPUShader* fragment = null;
        try
        {
            fragment = Shader(ps, driver, true);
            var layout = new SDL_GPUVertexBufferDescription { pitch = (uint)sizeof(Vertex) };
            var fields = stackalloc SDL_GPUVertexAttribute[3];
            fields[0] = new() { location = 0, format = SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2 };
            fields[1] = new() { location = 1, offset = 8, format = SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2 };
            fields[2] = new() { location = 2, offset = 16, format = SDL_GPU_VERTEXELEMENTFORMAT_UBYTE4_NORM };
            var color = new SDL_GPUColorTargetDescription
            {
                format = Format,
                blend_state = new()
                {
                    enable_blend = true,
                    src_color_blendfactor = SDL_GPU_BLENDFACTOR_SRC_ALPHA,
                    dst_color_blendfactor = wrong ? SDL_GPU_BLENDFACTOR_ONE : SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
                    src_alpha_blendfactor = SDL_GPU_BLENDFACTOR_ONE,
                    dst_alpha_blendfactor = SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
                    color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                    alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD
                }
            };
            var desc = new SDL_GPUGraphicsPipelineCreateInfo
            {
                vertex_shader = vertex, fragment_shader = fragment,
                vertex_input_state = new() { vertex_buffer_descriptions = &layout, num_vertex_buffers = 1,
                    vertex_attributes = fields, num_vertex_attributes = 3 },
                target_info = new() { color_target_descriptions = &color, num_color_targets = 1 }
            };
            return (SDL_GPUGraphicsPipeline*)Need(SDL_CreateGPUGraphicsPipeline(device, &desc));
        }
        finally
        {
            SDL_ReleaseGPUShader(device, vertex);
            if (fragment != null) SDL_ReleaseGPUShader(device, fragment);
        }
    }

    SDL_GPUCommandBuffer* Commands() => (SDL_GPUCommandBuffer*)Need(SDL_AcquireGPUCommandBuffer(device));
    static SDL_GPUCopyPass* Copy(SDL_GPUCommandBuffer* cmd) => (SDL_GPUCopyPass*)Need(SDL_BeginGPUCopyPass(cmd));

    void UploadImages()
    {
        var dst = (uint*)Need((void*)SDL_MapGPUTransferBuffer(device, staging, false));
        foreach (var image in Scene.Images)
            foreach (uint p in image)
                *dst++ = (p & 0xff00ff00) | ((p >> 16) & 255) | ((p & 255) << 16);
        SDL_UnmapGPUTransferBuffer(device, staging);
        for (int i = 0; i < 2; i++) images[i] = Texture(Size, Size, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
        var cmd = Commands();
        var pass = Copy(cmd);
        for (uint i = 0; i < 2; i++)
        {
            var from = new SDL_GPUTextureTransferInfo { transfer_buffer = staging, offset = i * Size * Size * 4 };
            var to = new SDL_GPUTextureRegion { texture = images[i], w = Size, h = Size, d = 1 };
            SDL_UploadToGPUTexture(pass, &from, &to, false);
        }
        SDL_EndGPUCopyPass(pass);
        Check(SDL_SubmitGPUCommandBuffer(cmd));
    }

    void Prepare(Scene scene, int frame)
    {
        scene.Sprites.CopyTo(sorted, 0);
        Array.Sort(sorted, static (a,b) => (a.Layer, a.Order).CompareTo((b.Layer, b.Order)));
        var camera = Scene.Camera(frame);
        var dst = (Vertex*)Need((void*)SDL_MapGPUTransferBuffer(device, staging, true));
        foreach (var sprite in sorted)
        {
            var model = sprite.Model * camera;
            Vertex Corner(Vector2 uv) => new(Vector2.Transform(uv * Size, model) * new Vector2(2f/W, -2f/H)
                + new Vector2(-1, 1), uv, 0xffffffff);
            dst[0] = dst[3] = Corner(Vector2.Zero);
            dst[1] = Corner(Vector2.UnitX);
            dst[2] = dst[4] = Corner(Vector2.One);
            dst[5] = Corner(Vector2.UnitY);
            dst += 6;
        }
        SDL_UnmapGPUTransferBuffer(device, staging);
    }

    public bool Frame(Scene scene, int frame)
    {
        Prepare(scene, frame);
        var cmd = Commands();
        SDL_GPUTexture* swap = null;
        uint sw = 0, sh = 0;
        if (window != null)
        {
            long start = Stopwatch.GetTimestamp();
            bool acquired = SDL_WaitAndAcquireGPUSwapchainTexture(cmd, window, &swap, &sw, &sh);
            WaitTicks = Stopwatch.GetTimestamp() - start;
            Check(acquired);
            if (swap == null) { Check(SDL_SubmitGPUCommandBuffer(cmd)); return false; }
        }
        var copy = Copy(cmd);
        var from = new SDL_GPUTransferBufferLocation { transfer_buffer = staging };
        var to = new SDL_GPUBufferRegion { buffer = vertices, size = bytes };
        SDL_UploadToGPUBuffer(copy, &from, &to, true);
        SDL_EndGPUCopyPass(copy);
        var color = new SDL_GPUColorTargetInfo
        {
            texture = target, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR,
            store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE,
            clear_color = new() { r = 16/255f, g = 32/255f, b = 48/255f, a = 1 }
        };
        var pass = (SDL_GPURenderPass*)Need(SDL_BeginGPURenderPass(cmd, &color, 1, null));
        SDL_BindGPUGraphicsPipeline(pass, pipeline);
        var binding = new SDL_GPUBufferBinding { buffer = vertices };
        SDL_BindGPUVertexBuffers(pass, 0, &binding, 1);
        DrawCalls = 0;
        for (int i = 0; i < sorted.Length;)
        {
            int image = sorted[i].Texture;
            var texture = new SDL_GPUTextureSamplerBinding { texture = images[image], sampler = sampler };
            SDL_BindGPUFragmentSamplers(pass, 0, &texture, 1);
            int begin = i++;
            while (i < sorted.Length && sorted[i].Texture == image && i - begin < 1024) i++;
            SDL_DrawGPUPrimitives(pass, (uint)(6 * (i - begin)), 1, (uint)(6 * begin), 0);
            DrawCalls++;
        }
        SDL_EndGPURenderPass(pass);
        if (swap != null)
        {
            var blit = new SDL_GPUBlitInfo { source = new() { texture = target, w = (uint)W, h = (uint)H },
                destination = new() { texture = swap, w = sw, h = sh }, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE };
            SDL_BlitGPUTexture(cmd, &blit);
        }
        Check(SDL_SubmitGPUCommandBuffer(cmd));
        return true;
    }

    public byte[] Read()
    {
        var download = Transfer((uint)(W * H * 4), true);
        try
        {
            var cmd = Commands();
            var pass = Copy(cmd);
            var from = new SDL_GPUTextureRegion { texture = target, w = (uint)W, h = (uint)H, d = 1 };
            var to = new SDL_GPUTextureTransferInfo { transfer_buffer = download };
            SDL_DownloadFromGPUTexture(pass, &from, &to);
            SDL_EndGPUCopyPass(pass);
            Check(SDL_SubmitGPUCommandBuffer(cmd));
            Check(SDL_WaitForGPUIdle(device));
            var data = Need((void*)SDL_MapGPUTransferBuffer(device, download, false));
            try { return new ReadOnlySpan<byte>(data, W * H * 4).ToArray(); }
            finally { SDL_UnmapGPUTransferBuffer(device, download); }
        }
        finally { SDL_ReleaseGPUTransferBuffer(device, download); }
    }

    public void Dispose()
    {
        SDL_WaitForGPUIdle(device);
        if (window != null) SDL_ReleaseWindowFromGPUDevice(device, window);
        if (staging != null) SDL_ReleaseGPUTransferBuffer(device, staging);
        if (vertices != null) SDL_ReleaseGPUBuffer(device, vertices);
        foreach (var image in images) if (image != null) SDL_ReleaseGPUTexture(device, image);
        if (target != null) SDL_ReleaseGPUTexture(device, target);
        if (pipeline != null) SDL_ReleaseGPUGraphicsPipeline(device, pipeline);
        if (sampler != null) SDL_ReleaseGPUSampler(device, sampler);
        SDL_DestroyGPUDevice(device);
    }
}
