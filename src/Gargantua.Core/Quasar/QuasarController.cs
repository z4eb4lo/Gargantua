using Gargantua.Core.Recorder;

namespace Gargantua.Core.Quasar;

public enum QuasarMood { Off, Igniting, On, Extinguishing }

/// Дирижёр: узнаёт об игре, зажигает и гасит квазар, ведёт запись. Живёт в фоне всё время.
public sealed class QuasarController : IDisposable
{
    static readonly TimeSpan TickEvery = TimeSpan.FromSeconds(6);

    readonly QuasarEngine _engine;
    readonly GameWatcher _watcher;
    readonly SessionRecorder _recorder;
    readonly Func<QuasarSettings> _settings;
    readonly Lock _gate = new();
    long _lastTick;
    Running? _retry;
    bool _repairing;
    bool _closing;

    public QuasarMood Mood { get; private set; }
    /// Зажжён рукой, поэтому с выходом из игры сам не погаснет.
    public bool ByHand { get; private set; }
    public DateTime? Since { get; private set; }
    public Running? Game => _watcher.Now;
    public IReadOnlyList<StageReport> Report => _engine.Last;
    public QuasarEngine Engine => _engine;

    public event Action? Changed;
    public event Action<Session>? Recorded;

    public QuasarController(QuasarEngine engine, GameWatcher watcher, SessionRecorder recorder, Func<QuasarSettings> settings)
    {
        (_engine, _watcher, _recorder, _settings) = (engine, watcher, recorder, settings);
        engine.Stage += _ => Changed?.Invoke();
        watcher.Started += OnStarted;
        watcher.Stopped += OnStopped;
        watcher.Focus += recorder.MarkFocus;
        watcher.Beat += OnBeat;
    }

    public void Start()
    {
        if (_engine.HasLeftovers)
        {
            Log.Write("Прошлый запуск оборвался с зажжённым квазаром, возвращаю всё как было");
            _engine.Recover();
        }
        _watcher.Start();
    }

    void OnStarted(Running game)
    {
        var s = _settings();
        if (s.Record) _recorder.Start(game);
        if (s.Auto.Contains(game.Game.Id) || Mood == QuasarMood.On) Ignite(game, byHand: ByHand);
        _recorder.MarkQuasar(Mood == QuasarMood.On);
        Changed?.Invoke();
    }

    void OnStopped(Running game)
    {
        if (!ByHand) Extinguish();
        if (_recorder.Stop() is { } session) Recorded?.Invoke(session);
        Changed?.Invoke();
    }

    void OnBeat()
    {
        lock (_gate)
        {
            if (_closing || _repairing || Mood != QuasarMood.Off || _lastTick != 0 && Environment.TickCount64 - _lastTick < TickEvery.TotalMilliseconds) return;
            if (_engine.Tick()) _lastTick = Environment.TickCount64;
            else if (_retry is null) return;
            if (_retry is { } pending && !_engine.HasLeftovers)
            {
                _retry = null;
                if (_watcher.Now == pending && _settings().Auto.Contains(pending.Game.Id)) Ignite(pending, byHand: false);
            }
        }
        Changed?.Invoke();
    }

    public void IgniteByHand() => Ignite(_watcher.Now, byHand: true);

    // Наблюдатель продолжает видеть выход и смену игры, пока драйвер завершает запись.
    public void Repair(Action work)
    {
        lock (_gate)
        {
            if (_closing || _repairing || Mood != QuasarMood.Off || _engine.HasLeftovers)
                throw new InvalidOperationException("Сначала погасите квазар и дождитесь возврата настроек");
            if (_watcher.Now is not null) throw new InvalidOperationException("Перед настройкой железа закройте игру");
            if (_engine.JournalError is { } error) throw new InvalidOperationException(error);
            _repairing = true;
        }
        try { work(); }
        finally { lock (_gate) _repairing = false; }
    }

    void Ignite(Running? game, bool byHand)
    {
        lock (_gate)
        {
            if (_closing || Mood == QuasarMood.On) return;
            if (_repairing)
            {
                if (!byHand) { _retry = game; _lastTick = 0; }
                return;
            }
            _retry = null;
            Mood = QuasarMood.Igniting;
            ByHand = byHand;
            Changed?.Invoke();
            _engine.Ignite(new(game?.Game, game?.Pid ?? 0, _settings()));
            if (_engine.IsOn) (Mood, Since) = (QuasarMood.On, DateTime.UtcNow);
            else
            {
                (Mood, Since, ByHand) = (QuasarMood.Off, null, false);
                if (!byHand && _engine.HasLeftovers) _retry = game;
            }
        }
        _recorder.MarkQuasar(Mood == QuasarMood.On);
        Changed?.Invoke();
    }

    public void Extinguish()
    {
        lock (_gate)
        {
            _retry = null;
            if (Mood == QuasarMood.Off) return;
            Mood = QuasarMood.Extinguishing;
            Changed?.Invoke();
            _engine.Extinguish();
            (Mood, Since, ByHand) = (QuasarMood.Off, null, false);
            if (!_closing && _watcher.Now is not null) _recorder.MarkQuasar(false);
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate) _closing = true;
        _watcher.Dispose();
        Extinguish();
        _recorder.Stop();
    }
}
