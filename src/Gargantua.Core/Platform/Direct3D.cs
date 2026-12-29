using System.Runtime.InteropServices;
using System.Text;

namespace Gargantua.Core.Platform;

/// Видеокарта перестала отвечать, и драйвер её перезапустил.
public sealed class GpuLostException(int code) : Exception($"Драйвер видеокарты перезапустился (0x{code:X8})");

/// Минимум Direct3D 11, нужный для вычислительных проверок: буферы, вычислительный шейдер, чтение результата.
/// Методы вызываются по таблице COM напрямую, без сторонних библиотек.
public sealed unsafe partial class Direct3D : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct BufferDesc { public uint Bytes, Usage, Bind, Cpu, Misc, Stride; }
    [StructLayout(LayoutKind.Sequential)] struct ViewDesc { public uint Format, Dimension, First, Count, Flags; }
    [StructLayout(LayoutKind.Sequential)] struct Mapped { public byte* Data; public uint Row, Depth; }

    [StructLayout(LayoutKind.Sequential)]
    struct SwapChainDesc
    {
        public uint Width, Height, RefreshTop, RefreshBottom, Format, Scanline, Scaling, Samples, Quality, Usage, Buffers;
        public nint Window;
        public int Windowed;
        public uint Effect, Flags;
    }

    [LibraryImport("d3d11")]
    private static partial int D3D11CreateDeviceAndSwapChain(nint adapter, int driver, nint software, uint flags, int* levels, uint count, uint sdk, SwapChainDesc* desc, nint* swapChain, nint* device, int* level, nint* context);

    [LibraryImport("d3dcompiler_47")]
    private static partial int D3DCompile(byte* source, nuint length, nint name, nint defines, nint include, byte* entry, byte* target, uint flags1, uint flags2, nint* code, nint* errors);

    const uint Uav = 0x80, ConstantBuffer = 0x4, RawViews = 0x20, Staging = 3, CpuRead = 0x20000;

    readonly nint _device, _context, _swapChain;
    readonly List<nint> _owned = [];

    public Direct3D(nint window = 0, uint width = 0, uint height = 0)
    {
        nint swapChain = 0, device, context;
        const uint rgba = 28, renderTarget = 0x20, flipDiscard = 4, tearing = 2048, sdk = 7;
        var desc = new SwapChainDesc { Width = width, Height = height, Format = rgba, Samples = 1, Usage = renderTarget, Buffers = 3, Window = window, Windowed = 1, Effect = flipDiscard, Flags = tearing };
        Check(D3D11CreateDeviceAndSwapChain(0, 1, 0, 0, null, 0, sdk, window == 0 ? null : &desc, window == 0 ? null : &swapChain, &device, null, &context));
        (_device, _context, _swapChain) = (device, context, swapChain);
    }

    static void* Method(nint instance, int index) => (*(void***)instance)[index];

    static void Release(nint instance) => ((delegate* unmanaged<nint, uint>)Method(instance, 2))(instance);

    void Check(int code)
    {
        if (code >= 0) return;
        const int removed = unchecked((int)0x887A0005), hung = unchecked((int)0x887A0006), reset = unchecked((int)0x887A0007);
        throw code is removed or hung or reset ? new GpuLostException(code) : new COMException("Direct3D", code);
    }

    nint Keep(nint instance) { _owned.Add(instance); return instance; }

    public nint Shader(string hlsl)
    {
        var source = Encoding.ASCII.GetBytes(hlsl);
        nint code, errors = 0, shader;
        fixed (byte* s = source, entry = "main\0"u8, target = "cs_5_0\0"u8)
        {
            const uint optimize = 1 << 15;
            var hr = D3DCompile(s, (nuint)source.Length, 0, 0, 0, entry, target, optimize, 0, &code, &errors);
            if (hr < 0) throw new InvalidOperationException(errors == 0 ? $"Шейдер не собрался: 0x{hr:X8}" : Marshal.PtrToStringAnsi((nint)BlobData(errors)));
        }
        Check(((delegate* unmanaged<nint, void*, nuint, nint, nint*, int>)Method(_device, 18))(_device, BlobData(code), BlobSize(code), 0, &shader));
        Release(code);
        return Keep(shader);

        static void* BlobData(nint blob) => ((delegate* unmanaged<nint, void*>)Method(blob, 3))(blob);
        static nuint BlobSize(nint blob) => ((delegate* unmanaged<nint, nuint>)Method(blob, 4))(blob);
    }

    nint Buffer(BufferDesc d)
    {
        nint buffer;
        Check(((delegate* unmanaged<nint, BufferDesc*, void*, nint*, int>)Method(_device, 3))(_device, &d, null, &buffer));
        return Keep(buffer);
    }

    public readonly record struct Store(nint Buffer, nint View, uint Bytes);

    /// Буфер в видеопамяти, доступный шейдеру на запись.
    public Store Storage(uint bytes)
    {
        var buffer = Buffer(new() { Bytes = bytes, Bind = Uav, Misc = RawViews });
        var desc = new ViewDesc { Format = 39, Dimension = 1, Count = bytes / 4, Flags = 1 }; // R32_TYPELESS, буфер, «сырой» вид
        nint view;
        Check(((delegate* unmanaged<nint, nint, ViewDesc*, nint*, int>)Method(_device, 8))(_device, buffer, &desc, &view));
        return new(buffer, Keep(view), bytes);
    }

    public nint Constants(uint bytes) => Buffer(new() { Bytes = bytes, Bind = ConstantBuffer });
    public nint Readback(uint bytes) => Buffer(new() { Bytes = bytes, Usage = Staging, Cpu = CpuRead });

    public void Write(nint constants, ReadOnlySpan<uint> data)
    {
        fixed (uint* p = data) ((delegate* unmanaged<nint, nint, uint, void*, void*, uint, uint, void>)Method(_context, 48))(_context, constants, 0, null, p, 0, 0);
    }

    /// Заливает буфер одним числом.
    public void Fill(Store store, uint value)
    {
        var four = stackalloc uint[4] { value, value, value, value };
        ((delegate* unmanaged<nint, nint, uint*, void>)Method(_context, 51))(_context, store.View, four);
    }

    public void Dispatch(nint shader, nint constants, uint groupsX, uint groupsY, params ReadOnlySpan<Store> stores)
    {
        var views = stackalloc nint[stores.Length];
        for (var i = 0; i < stores.Length; i++) views[i] = stores[i].View;
        ((delegate* unmanaged<nint, nint, nint*, uint, void>)Method(_context, 69))(_context, shader, null, 0);
        ((delegate* unmanaged<nint, uint, uint, nint*, uint*, void>)Method(_context, 68))(_context, 0, (uint)stores.Length, views, null);
        if (constants != 0) ((delegate* unmanaged<nint, uint, uint, nint*, void>)Method(_context, 71))(_context, 0, 1, &constants);
        ((delegate* unmanaged<nint, uint, uint, uint, void>)Method(_context, 41))(_context, groupsX, groupsY, 1);
    }

    /// Дожидается видеокарты и забирает результат. Здесь же всплывает перезапуск драйвера.
    public void Read(Store from, nint readback, Span<byte> to)
    {
        ((delegate* unmanaged<nint, nint, nint, void>)Method(_context, 47))(_context, readback, from.Buffer);
        Mapped m;
        Check(((delegate* unmanaged<nint, nint, uint, uint, uint, Mapped*, int>)Method(_context, 14))(_context, readback, 0, 1, 0, &m));
        new ReadOnlySpan<byte>(m.Data, to.Length).CopyTo(to);
        ((delegate* unmanaged<nint, nint, uint, void>)Method(_context, 15))(_context, readback, 0);
        Check(((delegate* unmanaged<nint, int>)Method(_device, 39))(_device));
    }

    public void Present(bool testOnly = false) => Check(((delegate* unmanaged<nint, uint, uint, int>)Method(_swapChain, 8))(_swapChain, 0, testOnly ? 1u : 0x200u));

    public void Dispose()
    {
        for (var i = _owned.Count - 1; i >= 0; i--) Release(_owned[i]);
        if (_swapChain != 0) Release(_swapChain);
        Release(_context);
        Release(_device);
    }
}
