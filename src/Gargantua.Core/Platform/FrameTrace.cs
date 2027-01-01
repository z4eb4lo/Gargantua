using System.Diagnostics;

namespace Gargantua.Core.Platform;

#if WINDOWS
/// Время кадров чужой программы по событиям Windows (ETW), как это делает PresentMon.
/// Ничего не внедряет и не открывает процесс: Windows сама сообщает, когда программа отдала кадр.
public sealed unsafe class FrameTrace : IDisposable
{
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9"), D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    const ushort DxgiPresent = 42, DxgiPresentOverlay = 55, D3d9Present = 1;
    const uint TestOnly = 1; // DXGI_PRESENT_TEST: проверка, а не кадр

    readonly int _process;
    readonly FrameTimings _timings = new();
    readonly EtwSession _session;

    public FrameTrace(int process)
    {
        _process = process;
        _session = new("Gargantua-Frames", Take);
        try
        {
            _session.Enable(Dxgi, process, DxgiPresent, DxgiPresentOverlay);
            _session.Enable(D3d9, process, D3d9Present);
        }
        catch { _session.Dispose(); throw; }
    }

    void Take(EtwEvent* e)
    {
        if (e->ProcessId != _process || e->DataLength < 8) return;
        var isDxgi = e->Provider == Dxgi;
        if (isDxgi ? e->Id is not (DxgiPresent or DxgiPresentOverlay) : e->Provider != D3d9 || e->Id != D3d9Present) return;
        if (isDxgi && e->Id == DxgiPresent && e->DataLength >= 12 && (*(uint*)(e->Data + 8) & TestOnly) != 0) return;
        _timings.Present(*(ulong*)e->Data, e->TimeStamp);
    }

    public float[] Drain() => _timings.Drain();
    internal void Reset() => _timings.Reset(Stopwatch.GetTimestamp());
    public void Dispose() => _session.Dispose();
}
#else
/// Время кадров на Linux: MangoHud пишет fps.log, мы читаем его хвост.
/// Ни в чей процесс не лезем: лог пишет сам MangoHud внутри игры.
public sealed class FrameTrace : IDisposable
{
    readonly FrameTimings _timings = new();
    readonly Thread _tail;
    readonly CancellationTokenSource _stop = new();
    readonly long _baseline = Stopwatch.GetTimestamp();
    double _baselineEpoch;
    long _position;

    public FrameTrace(int process)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "MangoHud", "fps.log");
        _tail = new(() => Watch(path)) { IsBackground = true, Name = "Кадры MangoHud" };
        _tail.Start();
    }

    void Watch(string path)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (!File.Exists(path)) { Thread.Sleep(250); continue; }
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                stream.Seek(_position == 0 ? Math.Max(0, stream.Length - 4096) : _position, SeekOrigin.Begin);
                using var reader = new StreamReader(stream);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    _position = stream.Position;
                    var comma = line.IndexOf(',');
                    if (comma <= 0 || !double.TryParse(line[..comma], System.Globalization.CultureInfo.InvariantCulture, out var epoch)) continue;
                    if (_baselineEpoch == 0) { _baselineEpoch = epoch; continue; }
                    var at = _baseline + (long)((epoch - _baselineEpoch) * Stopwatch.Frequency);
                    _timings.Present(1, at);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { return; }
            Thread.Sleep(100);
        }
    }

    public float[] Drain() => _timings.Drain();
    internal void Reset() { _baselineEpoch = 0; _timings.Reset(Stopwatch.GetTimestamp()); }
    public void Dispose() { _stop.Cancel(); _tail.Join(2000); _stop.Dispose(); }
}
#endif

internal sealed class FrameTimings
{
    readonly Lock _gate = new();
    readonly Dictionary<ulong, (long Last, List<float> Frames)> _chains = [];
    long _since;

    /// Очередь ETW может выдать события из фона уже после возврата в игру.
    public void Reset(long since)
    {
        lock (_gate)
        {
            _since = since;
            _chains.Clear();
        }
    }

    public void Present(ulong chain, long at)
    {
        lock (_gate)
        {
            if (at <= _since) return;
            if (!_chains.TryGetValue(chain, out var c)) c = (0, new(4096));
            if (at <= c.Last) return;
            if (c.Last != 0) c.Frames.Add((float)((at - c.Last) * 1000.0 / Stopwatch.Frequency));
            _chains[chain] = (at, c.Frames);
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
}