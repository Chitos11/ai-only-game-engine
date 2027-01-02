using System.Numerics;
using System.Runtime.InteropServices;
using Engine.ThreeD;
using static SDL3.SDL;

namespace Engine.Gpu;

public sealed partial class FrameDevice
{
    internal int ModelVertexUploads { get; private set; }
    internal int ModelIndexUploads { get; private set; }
    internal int ModelTextureUploads { get; private set; }
    internal int ModelSamplerBinds { get; private set; }

    sealed partial class SceneRenderer
    {
        [StructLayout(LayoutKind.Sequential)]
        readonly record struct ModelVertex(Vector3 Position, Vector3 Normal, Vector4 Tangent, Vector2 UV, Vector4 Color);
        [StructLayout(LayoutKind.Sequential)]
        readonly record struct ModelData(Matrix4x4 Model, Matrix4x4 NormalMatrix, Vector4 Color,
            Vector4 EmissionCutoff, Vector4 Factors, Vector4 Flags);
        readonly record struct SurfaceDraw(nint Pipeline, GPUTextureSamplerBinding[] Textures, ModelData Uniforms);

        readonly List<SurfaceDraw> surfaces = [];
        readonly Dictionary<(bool Cull, bool Mirror, bool Shadows), nint> modelPipelines = [];
        readonly Dictionary<SurfaceGeometry, Geometry> modelMeshes = [];
        readonly Dictionary<(SurfaceImage, bool), Texture> modelImages = [];
        readonly Dictionary<Sampling3D, nint> samplers = [];
        readonly Dictionary<PbrMaterial, GPUTextureSamplerBinding[]> materials = new(ReferenceEqualityComparer.Instance);

        public void DrawSurface(SurfaceGeometry geometry, Matrix4x4 model, PbrMaterial material, bool lit)
        {
            owner.CheckOwner();
            if (!started) throw new InvalidOperationException("Call Begin before drawing a model.");
            bool mirror = model.GetDeterminant() < 0;
            var key = (Cull: CullBackFaces && !material.DoubleSided, mirror, Shadows);
            if (!modelPipelines.TryGetValue(key, out var pipeline))
                modelPipelines.Add(key, pipeline = Pipeline(Shadows ? Stage.PbrShadow : Stage.Pbr, key.Cull, mirror));
            if (!modelMeshes.TryGetValue(geometry, out var mesh))
                modelMeshes.Add(geometry, mesh = UploadGeometry(geometry));
            if (!materials.TryGetValue(material, out var bindings))
            {
                bindings = [Bind(material.Albedo, true), Bind(material.MetalRough, false),
                    Bind(material.Normal, false), Bind(material.Occlusion, false), Bind(material.Emission, true)];
                materials.Add(material, bindings);
            }

            var normal = Matrix4x4.Invert(model, out var inverse) ? Matrix4x4.Transpose(inverse) : default;
            var uniforms = new ModelData(model, normal, material.Color, new(material.Emissive, material.Cutoff),
                new(material.Metallic, material.Roughness, material.NormalScale, material.OcclusionStrength),
                new(lit ? 1 : 0, material.Normal != null ? 1 : 0, material.DoubleSided ? 1 : 0, mirror ? -1 : 1));
            items.Add(new(mesh, default, CullBackFaces, surfaces.Count));
            surfaces.Add(new(pipeline, bindings, uniforms));
        }

        Geometry UploadGeometry(SurfaceGeometry surface)
        {
            var mesh = surface.Mesh;
            var vertices = new ModelVertex[mesh.Positions.Length];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = new(mesh.Positions[i], surface.Normals.IsEmpty ? default : surface.Normals[i],
                    surface.Tangents.IsEmpty ? default : surface.Tangents[i],
                    surface.UV0.IsEmpty ? default : surface.UV0[i],
                    surface.Colors.IsEmpty ? Vector4.One : surface.Colors[i]);

            var buffer = Upload(MemoryMarshal.AsBytes(vertices.AsSpan()), GPUBufferUsageFlags.Vertex);
            owner.ModelVertexUploads++;
            try
            {
                var index = Upload(MemoryMarshal.AsBytes(mesh.TriangleIndices), GPUBufferUsageFlags.Index);
                owner.ModelIndexUploads++;
                return new(buffer, index, (uint)mesh.TriangleIndices.Length);
            }
            catch { ReleaseGPUBuffer(gpu, buffer); throw; }
        }

        GPUTextureSamplerBinding Bind(SurfaceMap? map, bool srgb)
        {
            if (map == null) return new() { Texture = owner.white.Handle, Sampler = owner.point };
            var source = map.Image;
            if (!modelImages.TryGetValue((source, srgb), out var image))
            {
                uint levels = 1 + (uint)BitOperations.Log2((uint)Math.Max(source.Width, source.Height));
                // Hardware sRGB views linearise RGB before filtering and encode each generated level.
                image = owner.CreateTexture(source.Width, source.Height,
                    GPUTextureUsageFlags.Sampler | GPUTextureUsageFlags.ColorTarget,
                    srgb ? GPUTextureFormat.R8G8B8A8UnormSRGB : Format, levels);
                try { owner.WriteTexture(image, source.Pixels.Span, levels > 1); }
                catch { ReleaseGPUTexture(gpu, image.Handle); throw; }
                modelImages.Add((source, srgb), image);
                owner.ModelTextureUploads++;
            }
            var sampling = map.Sampling;
            if (!samplers.TryGetValue(sampling, out var sampler))
            {
                sampler = Need(CreateGPUSampler(gpu, new GPUSamplerCreateInfo
                {
                    MinFilter = sampling.PointMin ? GPUFilter.Nearest : GPUFilter.Linear,
                    MagFilter = sampling.PointMag ? GPUFilter.Nearest : GPUFilter.Linear,
                    MipmapMode = sampling.PointMip ? GPUSamplerMipmapMode.Nearest : GPUSamplerMipmapMode.Linear,
                    MaxLod = sampling.NoMips ? 0 : 32,
                    AddressModeU = Mode(sampling.U), AddressModeV = Mode(sampling.V),
                    AddressModeW = GPUSamplerAddressMode.ClampToEdge
                }));
                samplers.Add(sampling, sampler);
            }
            return new() { Texture = image.Handle, Sampler = sampler };
        }

        static GPUSamplerAddressMode Mode(Wrap3D wrap) => wrap switch
        {
            Wrap3D.Clamp => GPUSamplerAddressMode.ClampToEdge,
            Wrap3D.MirroredRepeat => GPUSamplerAddressMode.MirroredRepeat,
            _ => GPUSamplerAddressMode.Repeat
        };

        void DisposeModels()
        {
            foreach (var mesh in modelMeshes.Values)
            {
                ReleaseGPUBuffer(gpu, mesh.Vertices);
                ReleaseGPUBuffer(gpu, mesh.Indices);
            }
            foreach (var pipeline in modelPipelines.Values) ReleaseGPUGraphicsPipeline(gpu, pipeline);
            foreach (var sampler in samplers.Values) ReleaseGPUSampler(gpu, sampler);
            foreach (var image in modelImages.Values) ReleaseGPUTexture(gpu, image.Handle);
        }
    }
}
