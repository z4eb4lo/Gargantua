using System.Diagnostics;

namespace Gargantua.Core.Platform;

/// Время кадров чужой программы по событиям Windows (ETW), как это делает PresentMon.
/// Ничего не внедряет и не открывает процесс: Windows сама сообщает, когда программа отдала кадр.
public sealed unsafe class FrameTrace : IDisposable
{
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9"), D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    const ushort DxgiPresent = 42, DxgiPresentOverlay = 55, D3d9Present = 1;
    const uint TestOnly = 1; // DXGI_PRESENT_TEST: проверка, а не кадр

    readonly int _process;
    readonly Lock _gate = new();
    readonly Dictionary<ulong, (long Last, List<float> Frames)> _chains = [];
    readonly EtwSession _session;

    public FrameTrace(int process)
    {
        _process = process;
        _session = new("Gargantua-Frames", Take);
        _session.Enable(Dxgi, process, DxgiPresent, DxgiPresentOverlay);
        _session.Enable(D3d9, process, D3d9Present);
    }

    void Take(EtwEvent* e)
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

    public void Dispose() => _session.Dispose();
}
