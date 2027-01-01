#if WINDOWS
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

/// Одно событие Windows. Время в тактах QueryPerformanceCounter.
[StructLayout(LayoutKind.Explicit)]
internal unsafe struct EtwEvent
{
    [FieldOffset(12)] public int ProcessId;
    [FieldOffset(16)] public long TimeStamp;
    [FieldOffset(24)] public Guid Provider;
    [FieldOffset(40)] public ushort Id;
    [FieldOffset(45)] public byte Opcode;
    [FieldOffset(86)] public ushort DataLength;
    [FieldOffset(96)] public byte* Data;
    [FieldOffset(104)] public nint Context;
}

internal unsafe delegate void EtwHandler(EtwEvent* e);

/// Сеанс трассировки в реальном времени: Windows сама рассказывает о событиях, ни в чей процесс лезть не нужно.
internal sealed unsafe partial class EtwSession : IDisposable
{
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
        [FieldOffset(424)] public delegate* unmanaged<EtwEvent*, void> Callback;
        [FieldOffset(440)] public nint Context;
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

    const uint RealTime = 0x100, SystemLogger = 0x02000000;

    static readonly Guid Frames = new("b5d669d8-c62d-4481-bf26-fc72ea16721d"), Latency = new("4d47efa5-66a9-4caf-9d70-a06cf9379489");
    readonly EtwHandler _handler;
    readonly EventWaitHandle _owner;
    readonly ulong _session, _trace = ulong.MaxValue;
    readonly uint _kernel;
    readonly Thread _thread;
    GCHandle _self;
    int _closed;

    /// kernel: события самого ядра (флаги EVENT_TRACE_FLAG_*), 0 если нужны только обычные поставщики.
    public EtwSession(string name, EtwHandler handler, uint kernel = 0)
    {
        (_handler, _kernel) = (handler, kernel);
        // Сеансы ETW общие для всех рабочих столов. При сбое владельца Windows закрывает его дескриптор.
        _owner = new(false, EventResetMode.ManualReset, @"Global\" + name + "-Owner", out var acquired);
        try
        {
            if (!acquired) throw new Win32Exception(183, "Счётчик уже используется");
            _session = Start(name);
            _self = GCHandle.Alloc(this);
            fixed (char* n = name)
            {
                const uint eventRecord = 0x10000000, rawTimestamp = 0x1000;
                var log = new LogFile { LoggerName = n, Mode = RealTime | eventRecord | rawTimestamp, Callback = &OnEvent, Context = GCHandle.ToIntPtr(_self) };
                _trace = OpenTrace(&log);
            }
            if (_trace == ulong.MaxValue) throw new Win32Exception();
            _thread = new(Read) { IsBackground = true, Name = name, Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
        catch
        {
            if (_session != 0) Stop();
            if (_trace != ulong.MaxValue) CloseTrace(_trace);
            if (_self.IsAllocated) _self.Free();
            _owner.Dispose();
            throw;
        }
    }

    ulong Start(string name)
    {
        var id = _kernel == 0 ? Frames : Latency;
        Properties p;
        Prepare(&p);
        p.Guid = id;
        var code = StartTrace(out var session, name, &p);
        if (code == 183)
        {
            // Перезапускаем только собственную оставшуюся трассу. Одного совпадения имени недостаточно.
            Prepare(&p);
            Check(ControlTrace(0, name, &p, 0));
            var previous = p.Historical;
            if (p.Guid != id || previous == 0) throw new Win32Exception(code, "Это имя счётчика уже занято");
            Prepare(&p);
            Check(ControlTrace(previous, null, &p, 1));
            Prepare(&p);
            p.Guid = id;
            code = StartTrace(out session, name, &p);
        }
        Check(code);
        return session;
    }

    void Read()
    {
        var trace = _trace;
        try { ProcessTrace(&trace, 1, null, null); }
        finally { _self.Free(); }
    }

    void Prepare(Properties* p)
    {
        *p = default;
        p->WnodeSize = (uint)sizeof(Properties);
        p->ClientContext = 1; // время по QueryPerformanceCounter
        p->WnodeFlags = 0x00020000;
        p->BufferSize = _kernel == 0 ? 64u : 256u;
        p->MinimumBuffers = _kernel == 0 ? 4u : 32u;
        p->MaximumBuffers = _kernel == 0 ? 32u : 128u;
        p->LogFileMode = _kernel == 0 ? RealTime : RealTime | SystemLogger;
        p->EnableFlags = _kernel;
        p->FlushTimer = 1;
        p->LoggerNameOffset = (uint)((byte*)p->Names - (byte*)p);
    }

    /// Только нужные события и только от нужного процесса: остальное ядро отбросит само.
    public void Enable(Guid provider, int process, params ReadOnlySpan<ushort> events)
    {
        const uint byProcess = 0x80000004, byEvent = 0x80000200;
        var wanted = stackalloc byte[4 + events.Length * 2];
        wanted[0] = 1;
        *(ushort*)(wanted + 2) = (ushort)events.Length;
        for (var i = 0; i < events.Length; i++) ((ushort*)(wanted + 4))[i] = events[i];
        var filters = stackalloc Filter[2];
        filters[0] = new() { Data = (ulong)&process, Size = sizeof(int), Type = byProcess };
        filters[1] = new() { Data = (ulong)wanted, Size = (uint)(4 + events.Length * 2), Type = byEvent };
        var parameters = new EnableParameters { Version = 2, Filters = filters, FilterCount = 2 };
        Check(EnableTraceEx2(_session, &provider, 1, 4, 0, 0, 0, &parameters));
    }

    [UnmanagedCallersOnly]
    static void OnEvent(EtwEvent* e)
    {
        if (e->Context != 0 && GCHandle.FromIntPtr(e->Context).Target is EtwSession me) me._handler(e);
    }

    void Stop()
    {
        Properties p;
        Prepare(&p);
        ControlTrace(_session, null, &p, 1);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        Stop();
        CloseTrace(_trace);
        _thread.Join(3000);
        _owner.Dispose();
    }

    static void Check(int code) { if (code != 0) throw new Win32Exception(code); }
}
#else
using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

internal unsafe delegate void EtwHandler(EtwEvent* e);

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct EtwEvent
{
    [FieldOffset(12)] public int ProcessId;
    [FieldOffset(24)] public long TimeStamp;
    [FieldOffset(40)] public Guid Provider;
    [FieldOffset(86)] public ushort Id;
    [FieldOffset(88)] public byte Opcode;
    [FieldOffset(96)] public ushort DataLength;
    [FieldOffset(104)] public byte* Data;
}

/// На Linux событий ETW нет: LatencyXray получает пустую сессию и честно отдаёт нули.
internal sealed class EtwSession : IDisposable
{
    public EtwSession(string name, EtwHandler handler, uint kernel = 0) { }
    public void Dispose() { }
}
#endif
