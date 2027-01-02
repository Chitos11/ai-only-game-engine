using System.Numerics;
using System.Runtime.InteropServices;
using Engine.ThreeD;
using static SDL3.SDL;

namespace Engine.Gpu;

public sealed partial class FrameDevice
{
    sealed partial class SceneRenderer
    {
        [StructLayout(LayoutKind.Sequential)]
        readonly record struct ShadowData(Matrix4x4 Projection, Vector4 Settings);
        ShadowData shadowData;
        ShadowMap? shadowMap;
        bool Shadows => shadowData.Settings.Z > 0;

        void SetupShadow(Camera3D camera, Vector3 sun)
        {
            shadowData = default;
            if (ShadowDistance == 0) return;
            shadowMap ??= new(this);
            var projection = ShadowProjection.Create(camera, Width, Height, sun, ShadowDistance);
            shadowData = new(projection.Matrix, new(projection.Texel, 1f / ShadowProjection.Size, ShadowDistance, TimeSeconds));
        }

        // Created once, on the first enabled frame. The disabled pipelines remain sampler-free for meshes.
        sealed class ShadowMap : IDisposable
        {
            readonly nint gpu;
            public readonly nint Mesh, Model, Mask, Both, Back;
            public readonly GPUTextureSamplerBinding Binding;

            public ShadowMap(SceneRenderer scene)
            {
                gpu = scene.gpu;
                try
                {
                    Binding.Texture = scene.owner.CreateTexture(ShadowProjection.Size, ShadowProjection.Size,
                        GPUTextureUsageFlags.DepthStencilTarget | GPUTextureUsageFlags.Sampler, GPUTextureFormat.D32Float).Handle;
                    Binding.Sampler = Need(CreateGPUSampler(gpu, new GPUSamplerCreateInfo
                    {
                        MinFilter = GPUFilter.Linear, MagFilter = GPUFilter.Linear,
                        AddressModeU = GPUSamplerAddressMode.ClampToEdge, AddressModeV = GPUSamplerAddressMode.ClampToEdge,
                        AddressModeW = GPUSamplerAddressMode.ClampToEdge,
                        EnableCompare = true, CompareOp = GPUCompareOp.LessOrEqual
                    }));
                    Mesh = scene.Pipeline(Stage.Depth);
                    Model = scene.Pipeline(Stage.ModelDepth);
                    Mask = scene.Pipeline(Stage.MaskDepth);
                    Both = scene.Pipeline(Stage.SurfaceShadow);
                    Back = scene.Pipeline(Stage.SurfaceShadow, cull: true);
                }
                catch { Dispose(); throw; }
            }

            public void Dispose()
            {
                foreach (var pipeline in new[] { Mesh, Model, Mask, Both, Back })
                    if (pipeline != 0) ReleaseGPUGraphicsPipeline(gpu, pipeline);
                if (Binding.Sampler != 0) ReleaseGPUSampler(gpu, Binding.Sampler);
                if (Binding.Texture != 0) ReleaseGPUTexture(gpu, Binding.Texture);
            }
        }

        int DrawDepth(nint command)
        {
            var map = shadowMap!;
            var z = new GPUDepthStencilTargetInfo
            {
                Texture = map.Binding.Texture, Cycle = 1, ClearDepth = 1, LoadOp = GPULoadOp.Clear,
                StoreOp = GPUStoreOp.Store, StencilLoadOp = GPULoadOp.DontCare
            };
            var pass = Need(BeginGPURenderPass(command, ReadOnlySpan<GPUColorTargetInfo>.Empty, 0, in z));
            int count = 0;
            try
            {
                var light = MemoryMarshal.AsBytes(new ReadOnlySpan<ShadowData>(in shadowData));
                PushGPUVertexUniformData(command, 0, light, (uint)light.Length);
                nint active = 0, bound = 0;
                foreach (ref readonly var item in CollectionsMarshal.AsSpan(items))
                {
                    var data = item.Data;
                    nint pipeline = map.Mesh;
                    if (item.Surface >= 0)
                    {
                        var model = surfaces[item.Surface].Uniforms;
                        if (model.Flags.X == 0) continue;
                        pipeline = model.EmissionCutoff.W >= 0 ? map.Mask : map.Model;
                        data = new(model.Model, model.Color, new(model.EmissionCutoff.W, 0, 0, 0));
                    }
                    else if (data.BaseColor.W == 0) continue;

                    if (active != pipeline) BindGPUGraphicsPipeline(pass, active = pipeline);
                    if (pipeline == map.Mask)
                    {
                        owner.ReserveSamplers(1);
                        BindGPUFragmentSamplers(pass, 0, surfaces[item.Surface].Textures.AsSpan(0, 1), 1);
                    }
                    BindMesh(pass, item.Mesh, ref bound);
                    var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<ObjectData>(in data));
                    PushGPUVertexUniformData(command, 1, bytes, (uint)bytes.Length);
                    DrawGPUIndexedPrimitives(pass, item.Mesh.Count, 1, 0, 0, 0);
                    count++;
                }
            }
            finally { EndGPURenderPass(pass); }
            return count;
        }
    }
}
