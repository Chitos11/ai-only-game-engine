using System.Numerics;
using System.Runtime.InteropServices;
using static SDL3.SDL;

namespace Engine.Gpu;

public sealed partial class FrameDevice
{
    // Padded transfer rows also work for widths not divisible by 64 on D3D12.
    static uint Pitch(int width) => ((uint)width * 4 + 255) & ~255u;

    static GPUTextureRegion Region(Texture image) => new()
    {
        Texture = image.Handle, W = (uint)image.Width, H = (uint)image.Height, D = 1
    };

    Texture CreateTexture(int width, int height, GPUTextureUsageFlags usage, GPUTextureFormat format = Format, uint levels = 1)
    {
        var info = new GPUTextureCreateInfo
        {
            Format = format, Width = (uint)width, Height = (uint)height,
            LayerCountOrDepth = 1, NumLevels = levels, Usage = usage
        };
        return new(Need(CreateGPUTexture(device, in info)), width, height);
    }

    void Resize(int w, int h)
    {
        if (target.Width == w && target.Height == h) return;
        var next = CreateTexture(w, h, GPUTextureUsageFlags.ColorTarget | GPUTextureUsageFlags.Sampler);
        nint download;
        try
        {
            var info = new GPUTransferBufferCreateInfo { Size = Pitch(w) * (uint)h, Usage = GPUTransferBufferUsage.Download };
            download = Need(CreateGPUTransferBuffer(device, in info));
        }
        catch { ReleaseGPUTexture(device, next.Handle); throw; }
        if (readback != 0) ReleaseGPUTransferBuffer(device, readback);
        if (target.Handle != 0) ReleaseGPUTexture(device, target.Handle);
        readback = download;
        target = next;
    }

    static uint Capacity(uint size) => BitOperations.RoundUpToPowerOf2(size) is > 0 and var n ? n : size;

    void ReserveUpload(uint size)
    {
        if (uploadCapacity >= size) return;
        var info = new GPUTransferBufferCreateInfo { Size = Capacity(size), Usage = GPUTransferBufferUsage.Upload };
        nint next = Need(CreateGPUTransferBuffer(device, in info));
        if (upload != 0) ReleaseGPUTransferBuffer(device, upload);
        upload = next;
        uploadCapacity = info.Size;
    }

    void Reserve(ref nint handle, ref uint capacity, uint size, GPUBufferUsageFlags usage)
    {
        if (capacity >= size) return;
        var info = new GPUBufferCreateInfo { Size = Capacity(size), Usage = usage };
        nint next = Need(CreateGPUBuffer(device, in info));
        if (handle != 0) ReleaseGPUBuffer(device, handle);
        handle = next;
        capacity = info.Size;
    }

    internal int IdleWaits { get; private set; }

    bool WaitIdle()
    {
        IdleWaits++;
        return WaitForGPUIdle(device);
    }

    // Submit consumes the command buffer even on failure. Readback and image uploads are synchronous.
    void Submit(ref nint cmd, bool wait)
    {
        var submitted = cmd;
        cmd = 0;
        Check(SubmitGPUCommandBuffer(submitted));
        if (wait) Check(WaitIdle());
    }

    unsafe Texture Upload(int w, int h, ReadOnlySpan<byte> rgba)
    {
        var image = CreateTexture(w, h, GPUTextureUsageFlags.Sampler);
        try { WriteTexture(image, rgba); return image; }
        catch { ReleaseGPUTexture(device, image.Handle); throw; }
    }

    unsafe void WriteTexture(Texture image, ReadOnlySpan<byte> rgba, bool mips = false)
    {
        int w = image.Width, h = image.Height;
        int pitch = (int)Pitch(w);
        ReserveUpload((uint)(pitch * h));
        // Even synchronous uploads share this source with earlier queued frames.
        var destination = (byte*)Need(MapGPUTransferBuffer(device, upload, true));
        try
        {
            for (int y = 0; y < h; ++y)
                rgba.Slice(y * w * 4, w * 4).CopyTo(new Span<byte>(destination + pitch * y, w * 4));
        }
        finally { UnmapGPUTransferBuffer(device, upload); }
        nint cmd = 0;
        try
        {
            cmd = Need(AcquireGPUCommandBuffer(device));
            var pass = Need(BeginGPUCopyPass(cmd));
            var from = new GPUTextureTransferInfo
                { TransferBuffer = upload, PixelsPerRow = (uint)pitch / 4, RowsPerLayer = (uint)h };
            var to = Region(image);
            UploadToGPUTexture(pass, in from, in to, false);
            EndGPUCopyPass(pass);
            if (mips) GenerateMipmapsForGPUTexture(cmd, image.Handle);
            Submit(ref cmd, wait: true);
        }
        finally { if (cmd != 0) CancelGPUCommandBuffer(cmd); }
    }

    unsafe void Stage()
    {
        if (batch.Vertices.IsEmpty) return;
        var v = MemoryMarshal.AsBytes(batch.Vertices);
        var d = MemoryMarshal.AsBytes(batch.Data);
        Reserve(ref vertices, ref vertexCapacity, (uint)v.Length, GPUBufferUsageFlags.Vertex);
        Reserve(ref commands, ref commandCapacity, (uint)d.Length, GPUBufferUsageFlags.GraphicsStorageRead);
        ReserveUpload(checked((uint)(d.Length + v.Length)));
        var dst = (byte*)Need(MapGPUTransferBuffer(device, upload, true));
        try
        {
            d.CopyTo(new Span<byte>(dst, d.Length));
            v.CopyTo(new Span<byte>(dst + d.Length, v.Length));
        }
        finally { UnmapGPUTransferBuffer(device, upload); }
    }

    void CopyBuffers(nint cmd)
    {
        var pass = Need(BeginGPUCopyPass(cmd));
        var from = new GPUTransferBufferLocation { TransferBuffer = upload };
        var to = new GPUBufferRegion { Buffer = commands, Size = (uint)MemoryMarshal.AsBytes(batch.Data).Length };
        UploadToGPUBuffer(pass, in from, in to, true);
        from.Offset = to.Size;
        to.Buffer = vertices;
        to.Size = (uint)MemoryMarshal.AsBytes(batch.Vertices).Length;
        UploadToGPUBuffer(pass, in from, in to, true);
        EndGPUCopyPass(pass);
    }

    unsafe void Read(Span<byte> pixels, int width, int height)
    {
        var src = (byte*)Need(MapGPUTransferBuffer(device, readback, false));
        try
        {
            for (int y = 0; y < height; y++)
                new ReadOnlySpan<byte>(src + y * Pitch(width), width * 4).CopyTo(pixels[(y * width * 4)..]);
        }
        finally { UnmapGPUTransferBuffer(device, readback); }
    }
}
