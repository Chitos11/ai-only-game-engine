using System.Numerics;
using System.Runtime.InteropServices;
using Engine.ThreeD;
using static SDL3.SDL;

namespace Engine.Gpu;

public sealed partial class FrameDevice
{
    // Keep 3D creation and references out of the ordinary 2D device path.
    interface IScene : IDisposable { int Render(nint command); }
    IScene? scene;

    /// <summary>Draw an opaque 3D layer directly into a named sprite, before the 2D pass.</summary>
    public void RegisterScene(string name, int width, int height, Action<IRenderer3D> draw)
    {
        CheckOwner();
        CheckSize(width, height);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(draw);
        if (scene != null || images.ContainsKey(name))
            throw new ArgumentException("Use one scene with a unique sprite name.", nameof(name));
        var color = CreateTexture(width, height, GPUTextureUsageFlags.ColorTarget | GPUTextureUsageFlags.Sampler);
        images.Add(name, color);
        scene = new SceneRenderer(this, color, draw);
    }

    sealed partial class SceneRenderer : IScene, IRenderer3D
    {
        // Same float4 packing and row vectors as the desktop b0 and b1 buffers.
        [StructLayout(LayoutKind.Sequential)]
        readonly record struct Frame(Matrix4x4 ViewProjection, Vector4 EyeTime, Vector4 SunAmbient,
            Vector4 SkyTop, Vector4 SkyBottom);
        [StructLayout(LayoutKind.Sequential)]
        readonly record struct ObjectData(Matrix4x4 Model, Vector4 BaseColor, Vector4 Material);
        readonly record struct Geometry(nint Vertices, nint Indices, uint Count);
        readonly record struct Item(Geometry Mesh, ObjectData Data, bool Cull, int Surface = -1);

        readonly FrameDevice owner;
        readonly nint gpu;
        readonly Texture color, depth;
        readonly Action<IRenderer3D> draw;
        readonly Dictionary<Mesh3D, Geometry> meshes = [];
        readonly List<Item> items = [];
        readonly nint sky, back, both;
        Frame frame;
        bool started;
        public int Width => color.Width;
        public int Height => color.Height;
        public bool CullBackFaces { get; set; }
        public Vector3 SunDirection { get; set; } = SunLight.Default;
        public float ShadowDistance { get; set; }
        public float Ambient { get; set; } = .62f;
        public float FogDensity { get; set; }
        public float TimeSeconds { get; set; }
        public Vector4 Material { get; set; }

        public SceneRenderer(FrameDevice owner, Texture color, Action<IRenderer3D> draw)
        {
            this.owner = owner;
            this.color = color;
            this.draw = draw;
            gpu = owner.device;
            try
            {
                depth = owner.CreateTexture(Width, Height, GPUTextureUsageFlags.DepthStencilTarget, GPUTextureFormat.D32Float);
                sky = Pipeline(Stage.Sky);
                both = Pipeline(Stage.Surface);
                back = Pipeline(Stage.Surface, cull: true);
            }
            catch { Dispose(); throw; }
        }

        enum Stage { Sky, Surface, SurfaceShadow, Pbr, PbrShadow, Depth, ModelDepth, MaskDepth }

        unsafe nint Pipeline(Stage stage, bool cull = false, bool mirrored = false)
        {
            bool background = stage == Stage.Sky, pbr = stage is Stage.Pbr or Stage.PbrShadow;
            bool depthOnly = stage is Stage.Depth or Stage.ModelDepth or Stage.MaskDepth;
            bool receiver = stage is Stage.SurfaceShadow or Stage.PbrShadow;
            bool model = pbr || stage is Stage.ModelDepth or Stage.MaskDepth;
            string shader = stage switch
            {
                Stage.SurfaceShadow => "Surface", Stage.PbrShadow => "Pbr",
                Stage.ModelDepth => "Depth", _ => stage.ToString()
            };
            nint vs = owner.Shader(false, shader, background ? 0u : 2u), ps = 0;
            try
            {
                ps = owner.Shader(true, receiver ? stage.ToString() : shader,
                    depthOnly ? 0u : background ? 1u : receiver ? 3u : 2u);
                var layout = new GPUVertexBufferDescription { Pitch = model ? (uint)sizeof(ModelVertex) : 12u };
                GPUVertexAttribute* attributes = stackalloc GPUVertexAttribute[5];
                attributes[0] = new() { Format = GPUVertexElementFormat.Float3 };
                if (pbr)
                {
                    attributes[1] = new() { Location = 1, Format = GPUVertexElementFormat.Float3, Offset = 12 };
                    attributes[2] = new() { Location = 2, Format = GPUVertexElementFormat.Float4, Offset = 24 };
                    attributes[3] = new() { Location = 3, Format = GPUVertexElementFormat.Float2, Offset = 40 };
                    attributes[4] = new() { Location = 4, Format = GPUVertexElementFormat.Float4, Offset = 48 };
                }
                if (stage == Stage.MaskDepth)
                {
                    attributes[1] = new() { Location = 1, Format = GPUVertexElementFormat.Float2, Offset = 40 };
                    attributes[2] = new() { Location = 2, Format = GPUVertexElementFormat.Float4, Offset = 48 };
                }
                var output = new GPUColorTargetDescription { Format = Format };
                var info = new GPUGraphicsPipelineCreateInfo
                {
                    VertexShader = vs, FragmentShader = ps, PrimitiveType = GPUPrimitiveType.TriangleList,
                    VertexInputState = background ? default : new()
                    {
                        VertexBufferDescriptions = (nint)(&layout), NumVertexBuffers = 1,
                        VertexAttributes = (nint)attributes, NumVertexAttributes = pbr ? 5u : stage == Stage.MaskDepth ? 3u : 1u
                    },
                    RasterizerState = new()
                    {
                        CullMode = cull ? GPUCullMode.Back : GPUCullMode.None,
                        FrontFace = mirrored ? GPUFrontFace.Clockwise : GPUFrontFace.CounterClockwise, EnableDepthClip = true
                    },
                    DepthStencilState = new()
                    {
                        EnableDepthTest = !background, EnableDepthWrite = !background, CompareOp = GPUCompareOp.Less
                    },
                    TargetInfo = new()
                    {
                        ColorTargetDescriptions = depthOnly ? 0 : (nint)(&output), NumColorTargets = depthOnly ? 0u : 1u,
                        HasDepthStencilTarget = true, DepthStencilFormat = GPUTextureFormat.D32Float
                    }
                };
                return Need(CreateGPUGraphicsPipeline(gpu, in info));
            }
            finally
            {
                ReleaseGPUShader(gpu, vs);
                if (ps != 0) ReleaseGPUShader(gpu, ps);
            }
        }

        static Vector4 Color(int rgb, float a) =>
            new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, a);

        public void Begin(Camera3D camera, int skyTop, int skyBottom)
        {
            owner.CheckOwner();
            if (!(Ambient >= 0 && Ambient <= 1 && FogDensity >= 0 && float.IsFinite(FogDensity) && float.IsFinite(TimeSeconds)))
                throw new ArgumentException("Invalid lighting, fog or time.");
            var sun = SunLight.Normalize(SunDirection, ShadowDistance);
            SetupShadow(camera, sun);
            frame = new(camera.ViewProjection(Width, Height), new(camera.Position, TimeSeconds),
                new(sun, Ambient), Color(skyTop, 1), Color(skyBottom, FogDensity));
            items.Clear();
            surfaces.Clear();
            started = true;
        }

        public void Draw(Mesh3D mesh, Matrix4x4 model, int color, bool lit = true)
        {
            owner.CheckOwner();
            if (!started) throw new InvalidOperationException("Call Begin with a camera before drawing.");
            if (!meshes.TryGetValue(mesh, out var geometry))
            {
                var positions = Upload(MemoryMarshal.AsBytes(mesh.Positions), GPUBufferUsageFlags.Vertex);
                try
                {
                    var indices = Upload(MemoryMarshal.AsBytes(mesh.TriangleIndices), GPUBufferUsageFlags.Index);
                    geometry = new(positions, indices, (uint)mesh.TriangleIndices.Length);
                    meshes.Add(mesh, geometry);
                }
                catch { ReleaseGPUBuffer(gpu, positions); throw; }
            }
            items.Add(new(geometry, new(model, Color(color, lit ? 1 : 0), Material), CullBackFaces));
        }

        unsafe nint Upload(ReadOnlySpan<byte> data, GPUBufferUsageFlags usage)
        {
            uint size = (uint)data.Length;
            owner.ReserveUpload(size);
            var dst = (byte*)Need(MapGPUTransferBuffer(gpu, owner.upload, true));
            try { data.CopyTo(new Span<byte>(dst, data.Length)); }
            finally { UnmapGPUTransferBuffer(gpu, owner.upload); }

            var buffer = Need(CreateGPUBuffer(gpu, new GPUBufferCreateInfo { Size = size, Usage = usage }));
            nint cmd = 0;
            try
            {
                cmd = Need(AcquireGPUCommandBuffer(gpu));
                var pass = Need(BeginGPUCopyPass(cmd));
                var from = new GPUTransferBufferLocation { TransferBuffer = owner.upload };
                var to = new GPUBufferRegion { Buffer = buffer, Size = size };
                UploadToGPUBuffer(pass, in from, in to, false);
                EndGPUCopyPass(pass);
                owner.Submit(ref cmd, wait: true);
                return buffer;
            }
            catch { ReleaseGPUBuffer(gpu, buffer); throw; }
            finally { if (cmd != 0) CancelGPUCommandBuffer(cmd); }
        }

        public int Render(nint command)
        {
            started = false;
            draw(this);
            if (!started) throw new InvalidOperationException("The scene must begin with a camera.");
            return 1 + items.Count + Encode(command, display: true);
        }

        static void BindMesh(nint pass, Geometry mesh, ref nint bound)
        {
            if (bound == mesh.Vertices) return;
            var v = new GPUBufferBinding { Buffer = bound = mesh.Vertices };
            var i = new GPUBufferBinding { Buffer = mesh.Indices };
            BindGPUVertexBuffers(pass, 0, new ReadOnlySpan<GPUBufferBinding>(in v), 1);
            BindGPUIndexBuffer(pass, in i, GPUIndexElementSize.IndexElementSize32Bit);
        }

        // SDL 3.4.2 D3D12 checks whether the heap is full before writing a
        // sampler set. A five- or six-entry set can straddle the last slot.
        // Keep each set in one heap, including the first 2D batch after 3D.
        int Encode(nint command, bool display)
        {
            var draws = CollectionsMarshal.AsSpan(items);
            int sprites = display ? owner.batch.Batches.Length * Batch.Capacity : 0;
            int maximum = surfaces.Count * 5 + (Shadows ? items.Count + surfaces.Count : 0);
            if (!owner.BoundSamplerHeaps || maximum == 0 || maximum + sprites <= SamplerCapacity)
            {
                int depthDraws = Shadows ? DrawDepth(command) : 0;
                DrawColor(command, draws, display, first: true, lastPass: true);
                return depthDraws;
            }

            int masks = 0;
            if (Shadows)
                foreach (var surface in surfaces)
                    if (surface.Uniforms.Flags.X != 0 && surface.Uniforms.EmissionCutoff.W >= 0) masks++;

            int shadowDraws = 0, start = 0;
            bool depthPending = Shadows;
            while (true)
            {
                int used = depthPending ? masks : 0;
                int end = PassEnd(draws, start, ref used);
                bool last = end == draws.Length;
                // The caller's command buffer may own the swapchain texture.
                // Use it last. Earlier submissions need no CPU/GPU idle wait.
                bool separate = !last || used + sprites > SamplerCapacity;
                nint prior = separate ? Need(AcquireGPUCommandBuffer(gpu)) : 0;
                try
                {
                    nint cmd = separate ? prior : command;
                    if (depthPending) shadowDraws = DrawDepth(cmd);
                    if (end > start || last)
                        DrawColor(cmd, draws[start..end], display, start == 0, last);
                    if (separate)
                    {
                        owner.Submit(ref prior, wait: false);
                        owner.SamplerSlots = 0;
                    }
                }
                finally { if (prior != 0) CancelGPUCommandBuffer(prior); }
                if (last) return shadowDraws;
                start = end;
                depthPending = false;
            }
        }

        int PassEnd(ReadOnlySpan<Item> draws, int start, ref int slots)
        {
            nint active = 0;
            GPUTextureSamplerBinding[]? last = null;
            for (int i = start; i < draws.Length; i++)
            {
                ref readonly var item = ref draws[i];
                var surface = item.Surface < 0 ? default : surfaces[item.Surface];
                var pipeline = PipelineFor(item, surface);
                bool changed = pipeline != active;
                int count = item.Surface < 0 ? (changed && Shadows ? 1 : 0) :
                    changed || last != surface.Textures ? surface.Textures.Length + (Shadows ? 1 : 0) : 0;
                if (slots + count > SamplerCapacity) return i;
                slots += count;
                active = pipeline;
                last = surface.Textures;
            }
            return draws.Length;
        }

        nint PipelineFor(in Item item, in SurfaceDraw surface) => item.Surface >= 0 ? surface.Pipeline :
            Shadows ? (item.Cull ? shadowMap!.Back : shadowMap!.Both) : (item.Cull ? back : both);

        void DrawColor(nint command, ReadOnlySpan<Item> draws, bool display, bool first, bool lastPass)
        {
            var target = new GPUColorTargetInfo
            {
                Texture = color.Handle, Cycle = first, LoadOp = first ? GPULoadOp.DontCare : GPULoadOp.Load,
                StoreOp = GPUStoreOp.Store
            };
            var z = new GPUDepthStencilTargetInfo
            {
                Texture = depth.Handle, Cycle = first ? (byte)1 : (byte)0, ClearDepth = 1,
                LoadOp = first ? GPULoadOp.Clear : GPULoadOp.Load,
                StoreOp = lastPass ? GPUStoreOp.DontCare : GPUStoreOp.Store, StencilLoadOp = GPULoadOp.DontCare
            };
            var pass = Need(BeginGPURenderPass(command, new ReadOnlySpan<GPUColorTargetInfo>(in target), 1, in z));
            try
            {
                // SDL records pushed uniforms per command buffer, with no shared constant buffer to cycle.
                var constants = MemoryMarshal.AsBytes(new ReadOnlySpan<Frame>(in frame));
                if (first) BindGPUGraphicsPipeline(pass, sky);
                PushGPUFragmentUniformData(command, 0, constants, (uint)constants.Length);
                if (first) DrawGPUPrimitives(pass, 3, 1, 0, 0);
                PushGPUVertexUniformData(command, 0, constants, (uint)constants.Length);
                Span<GPUTextureSamplerBinding> bindings = Shadows ? stackalloc GPUTextureSamplerBinding[6] : default;
                if (Shadows)
                {
                    var light = MemoryMarshal.AsBytes(new ReadOnlySpan<ShadowData>(in shadowData));
                    PushGPUFragmentUniformData(command, 2, light, (uint)light.Length);
                    bindings[5] = shadowMap!.Binding;
                }
                nint active = 0, bound = 0;
                GPUTextureSamplerBinding[]? last = null;
                foreach (ref readonly var item in draws)
                {
                    var surface = item.Surface < 0 ? default : surfaces[item.Surface];
                    var pipeline = PipelineFor(item, surface);
                    if (active != pipeline)
                    {
                        BindGPUGraphicsPipeline(pass, active = pipeline);
                        last = null;
                        if (Shadows && item.Surface < 0)
                        {
                            owner.ReserveSamplers(1);
                            BindGPUFragmentSamplers(pass, 0, bindings[5..], 1);
                        }
                    }
                    if (item.Surface >= 0 && last != surface.Textures)
                    {
                        last = surface.Textures;
                        if (display) owner.ModelSamplerBinds++;
                        int count = last.Length + (Shadows ? 1 : 0);
                        owner.ReserveSamplers(count);
                        if (Shadows) last.CopyTo(bindings);
                        BindGPUFragmentSamplers(pass, 0, Shadows ? bindings : last, (uint)count);
                    }
                    BindMesh(pass, item.Mesh, ref bound);
                    var data = item.Data;
                    var model = surface.Uniforms;
                    var bytes = item.Surface < 0
                        ? MemoryMarshal.AsBytes(new ReadOnlySpan<ObjectData>(in data))
                        : MemoryMarshal.AsBytes(new ReadOnlySpan<ModelData>(in model));
                    PushGPUVertexUniformData(command, 1, bytes, (uint)bytes.Length);
                    PushGPUFragmentUniformData(command, 1, bytes, (uint)bytes.Length);
                    DrawGPUIndexedPrimitives(pass, item.Mesh.Count, 1, 0, 0, 0);
                }
            }
            finally { EndGPURenderPass(pass); }
        }

        // Only explicit diagnostic calls to Pixels read the scene back. Sprites use the texture directly.
        public unsafe ReadOnlySpan<int> Pixels
        {
            get
            {
                owner.CheckOwner();
                if (!started) throw new InvalidOperationException("Call Begin before reading pixels.");
                var info = new GPUTransferBufferCreateInfo { Size = Pitch(Width) * (uint)Height, Usage = GPUTransferBufferUsage.Download };
                nint buffer = Need(CreateGPUTransferBuffer(gpu, in info)), cmd = 0;
                try
                {
                    cmd = Need(AcquireGPUCommandBuffer(gpu));
                    // The diagnostic command buffer has its own descriptor heap.
                    int displaySlots = owner.SamplerSlots;
                    owner.SamplerSlots = 0;
                    try { Encode(cmd, display: false); }
                    finally { owner.SamplerSlots = displaySlots; }
                    var pass = Need(BeginGPUCopyPass(cmd));
                    var from = Region(color);
                    var to = new GPUTextureTransferInfo { TransferBuffer = buffer, PixelsPerRow = Pitch(Width) / 4, RowsPerLayer = (uint)Height };
                    DownloadFromGPUTexture(pass, in from, in to);
                    EndGPUCopyPass(pass);
                    owner.Submit(ref cmd, wait: true);
                    var pixels = new int[Width * Height];
                    var src = (byte*)Need(MapGPUTransferBuffer(gpu, buffer, false));
                    try
                    {
                        for (int y = 0; y < Height; y++)
                        for (int x = 0; x < Width; x++)
                        {
                            byte* p = src + y * Pitch(Width) + x * 4;
                            pixels[y * Width + x] = p[3] << 24 | p[0] << 16 | p[1] << 8 | p[2];
                        }
                    }
                    finally { UnmapGPUTransferBuffer(gpu, buffer); }
                    return pixels;
                }
                finally
                {
                    if (cmd != 0) CancelGPUCommandBuffer(cmd);
                    ReleaseGPUTransferBuffer(gpu, buffer);
                }
            }
        }

        public void Dispose()
        {
            shadowMap?.Dispose();
            DisposeModels();
            foreach (var data in meshes.Values)
            {
                ReleaseGPUBuffer(gpu, data.Vertices);
                ReleaseGPUBuffer(gpu, data.Indices);
            }
            if (sky != 0) ReleaseGPUGraphicsPipeline(gpu, sky);
            if (both != 0) ReleaseGPUGraphicsPipeline(gpu, both);
            if (back != 0) ReleaseGPUGraphicsPipeline(gpu, back);
            if (depth.Handle != 0) ReleaseGPUTexture(gpu, depth.Handle);
        }
    }
}
