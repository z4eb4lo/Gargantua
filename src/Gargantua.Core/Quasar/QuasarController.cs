using Gargantua.Core.Recorder;

namespace Gargantua.Core.Quasar;

public enum QuasarMood { Off, Igniting, On, Extinguishing }

/// Дирижёр: узнаёт об игре, зажигает и гасит квазар, ведёт запись. Живёт в фоне всё время.
public sealed class QuasarController : IDisposable
{
    static readonly TimeSpan TickEvery = TimeSpan.FromSeconds(6), Refreeze = TimeSpan.FromSeconds(2.5);

    readonly QuasarEngine _engine;
    readonly GameWatcher _watcher;
    readonly SessionRecorder _recorder;
    readonly Func<QuasarSettings> _settings;
    readonly Lock _gate = new();
    DateTime _lastTick;
    CancellationTokenSource? _refreeze;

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
        watcher.Focus += OnFocus;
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

    /// Уход из игры отпускает замороженное сразу. Возврат ждёт пару секунд: вдруг человек просто мелькнул окнами.
    void OnFocus(bool front)
    {
        _refreeze?.Cancel();
        if (!front) { _engine.Focus(false); return; }
        var wait = _refreeze = new();
        Task.Delay(Refreeze, wait.Token).ContinueWith(_ => { _engine.Tick(); if (!wait.IsCancellationRequested) _engine.Focus(true); }, wait.Token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    void OnBeat()
    {
        if (Mood != QuasarMood.On || DateTime.UtcNow - _lastTick < TickEvery) return;
        _lastTick = DateTime.UtcNow;
        _engine.Tick();
    }

    public void IgniteByHand() => Ignite(_watcher.Now, byHand: true);

    void Ignite(Running? game, bool byHand)
    {
        lock (_gate)
        {
            // Уже горел без игры: перезажигаем, чтобы все ступени знали, кого беречь.
            if (Mood == QuasarMood.On) _engine.Extinguish();
            Mood = QuasarMood.Igniting;
            ByHand = byHand;
            Changed?.Invoke();
            _engine.Ignite(new(game?.Game, game?.Pid ?? 0, _settings()));
            _lastTick = DateTime.UtcNow;
            Since = DateTime.UtcNow;
            Mood = QuasarMood.On;
        }
        _recorder.MarkQuasar(true);
        Changed?.Invoke();
    }

    public void Extinguish()
    {
        lock (_gate)
        {
            if (Mood == QuasarMood.Off) return;
            _refreeze?.Cancel();
            Mood = QuasarMood.Extinguishing;
            Changed?.Invoke();
            _engine.Extinguish();
            (Mood, Since, ByHand) = (QuasarMood.Off, null, false);
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _watcher.Dispose();
        Extinguish();
        _recorder.Stop();
    }
}
