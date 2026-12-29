using Gargantua.Core.Platform;

namespace Gargantua.Core.Recorder;

/// Один удар пульса: состояние железа за последнюю секунду.
public sealed record Pulse(DateTime At, CpuReading Cpu, GpuReading? Gpu, MemoryState Memory);

/// Раз в секунду снимает показания. Без слушателей спит и не тратит ни такта.
public sealed class SensorHub(Nvml? gpu) : IDisposable
{
    readonly Lock _gate = new();
    readonly List<Action<Pulse>> _listeners = [];
    CancellationTokenSource? _run;

    public Pulse? Last { get; private set; }

    public IDisposable Listen(Action<Pulse> listener)
    {
        lock (_gate)
        {
            _listeners.Add(listener);
            if (_run is null)
            {
                _run = new();
                var stop = _run.Token;
                new Thread(() => Loop(stop)) { IsBackground = true, Name = "Датчики" }.Start();
            }
        }
        return new Subscription(this, listener);
    }

    sealed class Subscription(SensorHub hub, Action<Pulse> listener) : IDisposable
    {
        public void Dispose()
        {
            lock (hub._gate)
            {
                if (!hub._listeners.Remove(listener) || hub._listeners.Count > 0) return;
                hub._run?.Cancel();
                hub._run = null;
            }
        }
    }

    void Loop(CancellationToken stop)
    {
        using var cpu = new CpuMeter();
        while (!stop.WaitHandle.WaitOne(1000))
        {
            var pulse = new Pulse(DateTime.UtcNow, cpu.Read(), gpu?.Read(), Memory.Read());
            Last = pulse;
            Action<Pulse>[] listeners;
            lock (_gate) listeners = [.. _listeners];
            foreach (var l in listeners)
                try { l(pulse); }
                catch (Exception e) { Log.Write($"Слушатель датчиков: {e.Message}"); }
        }
    }

    public void Dispose() { lock (_gate) { _run?.Cancel(); _run = null; _listeners.Clear(); } }
}
