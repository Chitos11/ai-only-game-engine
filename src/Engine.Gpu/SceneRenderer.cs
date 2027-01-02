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
                sky = Pipeline(true, false);
                both = Pipeline(false, false);
                back = Pipeline(false, true);
            }
            catch { Dispose(); throw; }
        }

        unsafe nint Pipeline(bool background, bool cull, bool pbr = false, bool mirrored = false)
        {
            string shader = background ? "Sky" : pbr ? "Pbr" : "Surface";
            nint vs = owner.Shader(false, shader, background ? 0u : 2u), ps = 0;
            try
            {
                ps = owner.Shader(true, shader, background ? 1u : 2u);
                var layout = new GPUVertexBufferDescription { Pitch = pbr ? (uint)sizeof(ModelVertex) : 12u };
                GPUVertexAttribute* attributes = stackalloc GPUVertexAttribute[5];
                attributes[0] = new() { Format = GPUVertexElementFormat.Float3 };
                if (pbr)
                {
                    attributes[1] = new() { Location = 1, Format = GPUVertexElementFormat.Float3, Offset = 12 };
                    attributes[2] = new() { Location = 2, Format = GPUVertexElementFormat.Float4, Offset = 24 };
                    attributes[3] = new() { Location = 3, Format = GPUVertexElementFormat.Float2, Offset = 40 };
                    attributes[4] = new() { Location = 4, Format = GPUVertexElementFormat.Float4, Offset = 48 };
                }
                var output = new GPUColorTargetDescription { Format = Format };
                var info = new GPUGraphicsPipelineCreateInfo
                {
                    VertexShader = vs, FragmentShader = ps, PrimitiveType = GPUPrimitiveType.TriangleList,
                    VertexInputState = background ? default : new()
                    {
                        VertexBufferDescriptions = (nint)(&layout), NumVertexBuffers = 1,
                        VertexAttributes = (nint)attributes, NumVertexAttributes = pbr ? 5u : 1u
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
                        ColorTargetDescriptions = (nint)(&output), NumColorTargets = 1,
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
            frame = new(camera.ViewProjection(Width, Height), new(camera.Position, TimeSeconds),
                new(Vector3.Normalize(new(-.6f, 1, .32f)), Ambient), Color(skyTop, 1), Color(skyBottom, FogDensity));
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
            Encode(command, display: true);
            return 1 + items.Count; // Sky and one indexed draw per mesh instance.
        }

        void Encode(nint command, bool display)
        {
            var target = new GPUColorTargetInfo { Texture = color.Handle, Cycle = true, LoadOp = GPULoadOp.DontCare, StoreOp = GPUStoreOp.Store };
            var z = new GPUDepthStencilTargetInfo
            {
                Texture = depth.Handle, Cycle = 1, ClearDepth = 1, LoadOp = GPULoadOp.Clear,
                StoreOp = GPUStoreOp.DontCare, StencilLoadOp = GPULoadOp.DontCare
            };
            var pass = Need(BeginGPURenderPass(command, new ReadOnlySpan<GPUColorTargetInfo>(in target), 1, in z));
            try
            {
                // SDL records pushed uniforms per command buffer, with no shared constant buffer to cycle.
                var constants = MemoryMarshal.AsBytes(new ReadOnlySpan<Frame>(in frame));
                BindGPUGraphicsPipeline(pass, sky);
                PushGPUFragmentUniformData(command, 0, constants, (uint)constants.Length);
                DrawGPUPrimitives(pass, 3, 1, 0, 0);
                PushGPUVertexUniformData(command, 0, constants, (uint)constants.Length);
                nint active = 0, bound = 0;
                GPUTextureSamplerBinding[]? last = null;
                foreach (ref readonly var item in CollectionsMarshal.AsSpan(items))
                {
                    var surface = item.Surface < 0 ? default : surfaces[item.Surface];
                    var pipeline = item.Surface >= 0 ? surface.Pipeline : item.Cull ? back : both;
                    if (active != pipeline)
                    {
                        BindGPUGraphicsPipeline(pass, active = pipeline);
                        last = null;
                    }
                    if (item.Surface >= 0 && last != surface.Textures)
                    {
                        last = surface.Textures;
                        // Pixels encodes into its own command buffer, with a separate descriptor heap.
                        if (display)
                        {
                            owner.ReserveSamplers(last.Length);
                            owner.ModelSamplerBinds++;
                        }
                        BindGPUFragmentSamplers(pass, 0, last, (uint)last.Length);
                    }
                    if (bound != item.Mesh.Vertices)
                    {
                        var v = new GPUBufferBinding { Buffer = bound = item.Mesh.Vertices };
                        var i = new GPUBufferBinding { Buffer = item.Mesh.Indices };
                        BindGPUVertexBuffers(pass, 0, new ReadOnlySpan<GPUBufferBinding>(in v), 1);
                        BindGPUIndexBuffer(pass, in i, GPUIndexElementSize.IndexElementSize32Bit);
                    }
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
                    Encode(cmd, display: false);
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
