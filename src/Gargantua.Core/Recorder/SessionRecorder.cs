using System.ComponentModel;
using Gargantua.Core.Platform;
using Gargantua.Core.Quasar;
using Gargantua.Core.Quasar.Stages;

namespace Gargantua.Core.Recorder;

/// Что происходит в игре прямо сейчас.
public readonly record struct LiveFrames(double Fps, double Worst, int Seconds);

/// Чёрный ящик: пишет кадры и датчики, пока идёт игра.
public sealed class SessionRecorder(SensorHub sensors, SessionStore store, Nvml? gpu, int worthSaving = 60, Func<int>? foregroundPid = null)
{
    sealed class Tape(Running game, FrameTrace trace)
    {
        public readonly Running Game = game;
        public readonly FrameTrace Trace = trace;
        public readonly DateTime Started = DateTime.UtcNow;
        public readonly List<float> Frames = new(1 << 20);
        public readonly List<Sample> Samples = new(4096);
        public IDisposable? Pulse;
        public bool Quasar;
        public bool Front, FocusChanged;
        public int GpuLimit;
        public int RefreshHz;
    }

    readonly Lock _gate = new();
    Tape? _tape;
    LiveFrames? _live;

    // Снимок читается мостом вне _gate; составной тип не атомарен, поэтому чтение под той же блокировкой.
    public LiveFrames? Live { get { lock (_gate) return _live; } }

    bool InFront(Running game) => (foregroundPid?.Invoke() ?? BackgroundScout.FrontPid()) == game.Pid;

    public void Start(Running game)
    {
        lock (_gate)
        {
            if (_tape is not null) return;
            try
            {
                var front = InFront(game);
                var trace = new FrameTrace(game.Pid);
                try
                {
                    var tape = new Tape(game, trace) { Front = front };
                    tape.Pulse = sensors.Listen(p => Take(tape, p));
                    _tape = tape;
                }
                catch { trace.Dispose(); throw; }
            }
            catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                Log.Write($"Счётчик кадров не запустился: {e.Message}");
            }
        }
    }

    /// Заметим и быстрое переключение туда и обратно между двумя отсчётами.
    internal void MarkFocus(bool front)
    {
        if (foregroundPid is not null) return;
        lock (_gate)
            if (_tape is { } tape && tape.Front != front) tape.FocusChanged = true;
    }

    /// Режим ближайшего отсчёта. Если человек менял его во время игры, запись не участвует в сравнении.
    public void MarkQuasar(bool on)
    {
        lock (_gate)
        {
            if (_tape is null) return;
            _tape.Quasar = on;
            // Ко времени Stop игровой режим уже вернёт исходную частоту.
            _tape.RefreshHz = Display.Current().Hz;
            try { _tape.GpuLimit = gpu?.Power().CurrentWatts ?? 0; }
            catch (NvmlException) { }
        }
    }

    void Take(Tape tape, Pulse p)
    {
        lock (_gate)
        {
            if (_tape != tape) return;
            var front = InFront(tape.Game);
            float[] frames;
            if (tape.FocusChanged || tape.Front != front)
            {
                // Неполная секунда не идёт в зачёт. Следующий кадр начинает новый отрезок.
                tape.Trace.Reset();
                frames = [];
                tape.FocusChanged = false;
                tape.Front = front;
            }
            else frames = tape.Trace.Drain();
            var ms = frames.Sum();
            var fps = ms > 0 ? frames.Length * 1000.0 / ms : 0;
            var worst = frames.Length > 0 ? frames.Max() : 0;
            // Свёрнутая игра рисует для галочки, в статистику такое не идёт.
            if (front) tape.Frames.AddRange(frames);
            var g = p.Gpu;
            tape.Samples.Add(new()
            {
                T = (int)(p.At - tape.Started).TotalSeconds, Fps = Math.Round(fps, 1), Worst = Math.Round(worst, 2), Front = front, Quasar = tape.Quasar,
                GpuLoad = g?.Load, GpuWatts = Math.Round(g?.Watts ?? 0, 1), GpuTemp = g?.Temperature ?? 0, GpuMhz = g?.CoreMhz ?? 0,
                Vram = g is { VramTotal: > 0 } ? (int)(g.VramUsed >> 20) : null, Brakes = g?.Brakes ?? 0,
                CpuLoad = p.Cpu.Load, CpuPeak = p.Cpu.Peak, CpuMhz = p.Cpu.Mhz, FreeRam = p.Memory.AvailableMb,
            });
            _live = new(front ? fps : 0, front ? worst : 0, tape.Samples.Count);
        }
    }

    /// Останавливает запись. Короткие запуски не сохраняются.
    public Session? Stop()
    {
        Tape? tape;
        lock (_gate) { (tape, _tape, _live) = (_tape, null, null); }
        if (tape is null) return null;
        tape.Pulse?.Dispose();
        tape.Trace.Dispose();
        var active = tape.Samples.Count(s => s is { Front: true, Fps: > 1 });
        if (active < worthSaving)
        {
            Log.Write($"Запись не сохранена: активных секунд с кадрами {active} из {tape.Samples.Count}, на переднем плане {tape.Samples.Count(s => s.Front)}, требуется {worthSaving}.");
            return null;
        }

        var g = tape.Game.Game;
        var session = new Session
        {
            Id = $"{tape.Started.ToLocalTime():yyyyMMdd-HHmmss}-{g.Id}", GameId = g.Id, GameName = g.Name, Started = tape.Started, Seconds = (int)(DateTime.UtcNow - tape.Started).TotalSeconds,
            Quasar = tape.Quasar, GpuLimit = tape.GpuLimit, VramTotal = (int)((gpu?.Card().Vram ?? 0) >> 20), RefreshHz = tape.RefreshHz,
            Summary = FrameStats.Of(tape.Frames.ToArray()), Samples = tape.Samples,
        };
        try { return store.Save(session); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Запись не сохранена: {session.Id}, {active} активных секунд. {e.Message}");
            return null;
        }
    }
}
