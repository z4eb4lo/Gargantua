using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

/// Время кадров чужой программы по событиям Windows (ETW), как это делает PresentMon.
/// Ничего не внедряет и не открывает процесс: Windows сама сообщает, когда программа отдала кадр.
public sealed unsafe partial class FrameTrace : IDisposable
{
    const string SessionName = "Gargantua-Frames";
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9"), D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    const ushort DxgiPresent = 42, DxgiPresentOverlay = 55, D3d9Present = 1;
    const uint TestOnly = 1; // DXGI_PRESENT_TEST: проверка, а не кадр

    [StructLayout(LayoutKind.Sequential)]
    struct Properties
    {
        public uint WnodeSize, ProviderId;
        public ulong Historical;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext, WnodeFlags;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public nint LoggerThread;
        public uint LogFileNameOffset, LoggerNameOffset;
        public fixed char Names[256];
    }

    [StructLayout(LayoutKind.Sequential)] struct Filter { public ulong Data; public uint Size, Type; }
    [StructLayout(LayoutKind.Sequential)] struct EnableParameters { public uint Version, Property, Flags; public Guid Source; public Filter* Filters; public uint FilterCount; }

    [StructLayout(LayoutKind.Explicit, Size = 448)]
    struct LogFile
    {
        [FieldOffset(8)] public char* LoggerName;
        [FieldOffset(28)] public uint Mode;
        [FieldOffset(424)] public delegate* unmanaged<EventRecord*, void> Callback;
        [FieldOffset(440)] public nint Context;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct EventRecord
    {
        [FieldOffset(12)] public int ProcessId;
        [FieldOffset(16)] public long TimeStamp;
        [FieldOffset(24)] public Guid Provider;
        [FieldOffset(40)] public ushort Id;
        [FieldOffset(86)] public ushort DataLength;
        [FieldOffset(96)] public byte* Data;
        [FieldOffset(104)] public nint Context;
    }

    [LibraryImport("advapi32", EntryPoint = "StartTraceW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int StartTrace(out ulong session, string name, Properties* properties);

    [LibraryImport("advapi32", EntryPoint = "ControlTraceW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ControlTrace(ulong session, string? name, Properties* properties, uint code);

    [LibraryImport("advapi32")]
    private static partial int EnableTraceEx2(ulong session, Guid* provider, uint code, byte level, ulong any, ulong all, uint timeout, EnableParameters* parameters);

    [LibraryImport("advapi32", EntryPoint = "OpenTraceW", SetLastError = true)]
    private static partial ulong OpenTrace(LogFile* log);

    [LibraryImport("advapi32")]
    private static partial int ProcessTrace(ulong* traces, uint count, long* from, long* to);

    [LibraryImport("advapi32")]
    private static partial int CloseTrace(ulong trace);

    readonly int _process;
    readonly Lock _gate = new();
    readonly Dictionary<ulong, (long Last, List<float> Frames)> _chains = [];
    readonly ulong _session, _trace;
    readonly Thread _thread;
    GCHandle _self;

    public FrameTrace(int process)
    {
        _process = process;
        Properties p;
        Prepare(&p);
        ControlTrace(0, SessionName, &p, 1); // остался после сбоя
        Prepare(&p);
        Check(StartTrace(out _session, SessionName, &p));
        Enable(Dxgi, DxgiPresent, DxgiPresentOverlay);
        Enable(D3d9, D3d9Present);

        _self = GCHandle.Alloc(this);
        fixed (char* name = SessionName)
        {
            const uint realTime = 0x100, eventRecord = 0x10000000, rawTimestamp = 0x1000;
            var log = new LogFile { LoggerName = name, Mode = realTime | eventRecord | rawTimestamp, Callback = &OnEvent, Context = GCHandle.ToIntPtr(_self) };
            _trace = OpenTrace(&log);
        }
        if (_trace == ulong.MaxValue) { var e = new Win32Exception(); Stop(); throw e; }
        _thread = new(() => { var t = _trace; ProcessTrace(&t, 1, null, null); }) { IsBackground = true, Name = "Кадры", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    static void Prepare(Properties* p)
    {
        *p = default;
        p->WnodeSize = (uint)sizeof(Properties);
        p->ClientContext = 1; // время по QueryPerformanceCounter
        p->WnodeFlags = 0x00020000;
        p->BufferSize = 64;
        p->MinimumBuffers = 4;
        p->MaximumBuffers = 32;
        p->LogFileMode = 0x100;
        p->FlushTimer = 1;
        p->LoggerNameOffset = (uint)((byte*)p->Names - (byte*)p);
    }

    /// Просим только нужные события и только от нужного процесса: остальное ядро отбросит само.
    void Enable(Guid provider, params ReadOnlySpan<ushort> events)
    {
        const uint byProcess = 0x80000004, byEvent = 0x80000200;
        var id = _process;
        var wanted = stackalloc byte[4 + events.Length * 2];
        wanted[0] = 1;
        *(ushort*)(wanted + 2) = (ushort)events.Length;
        for (var i = 0; i < events.Length; i++) ((ushort*)(wanted + 4))[i] = events[i];
        var filters = stackalloc Filter[2];
        filters[0] = new() { Data = (ulong)&id, Size = sizeof(int), Type = byProcess };
        filters[1] = new() { Data = (ulong)wanted, Size = (uint)(4 + events.Length * 2), Type = byEvent };
        var parameters = new EnableParameters { Version = 2, Filters = filters, FilterCount = 2 };
        Check(EnableTraceEx2(_session, &provider, 1, 4, 0, 0, 0, &parameters));
    }

    [UnmanagedCallersOnly]
    static void OnEvent(EventRecord* e)
    {
        if (e->Context != 0 && GCHandle.FromIntPtr(e->Context).Target is FrameTrace me) me.Take(e);
    }

    void Take(EventRecord* e)
    {
        if (e->ProcessId != _process || e->DataLength < 8) return;
        var isDxgi = e->Provider == Dxgi;
        if (isDxgi ? e->Id is not (DxgiPresent or DxgiPresentOverlay) : e->Id != D3d9Present) return;
        if (isDxgi && e->Id == DxgiPresent && e->DataLength >= 12 && (*(uint*)(e->Data + 8) & TestOnly) != 0) return;
        var chain = *(ulong*)e->Data;
        lock (_gate)
        {
            if (!_chains.TryGetValue(chain, out var c)) c = (0, new(4096));
            if (c.Last != 0) c.Frames.Add((float)((e->TimeStamp - c.Last) * 1000.0 / Stopwatch.Frequency));
            _chains[chain] = (e->TimeStamp, c.Frames);
        }
    }

    /// Кадры, накопленные с прошлого вызова, в миллисекундах. Если окон несколько, берётся то, что рисует чаще.
    public float[] Drain()
    {
        lock (_gate)
        {
            if (_chains.Count == 0) return [];
            var best = _chains.Values.MaxBy(c => c.Frames.Count).Frames.ToArray();
            foreach (var c in _chains.Values) c.Frames.Clear();
            return best;
        }
    }

    void Stop()
    {
        Properties p;
        Prepare(&p);
        ControlTrace(_session, null, &p, 1);
    }

    public void Dispose()
    {
        Stop();
        CloseTrace(_trace);
        _thread.Join(3000);
        if (_self.IsAllocated && !_thread.IsAlive) _self.Free();
    }

    static void Check(int code) { if (code != 0) throw new Win32Exception(code); }
}
