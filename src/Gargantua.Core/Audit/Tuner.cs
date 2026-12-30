using System.Diagnostics;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Audit;

/// Итог одной пробы. Errors: сколько раз карта ошиблась в вычислениях с заранее известным ответом.
public readonly record struct Trial(int Errors, double Compute, double Bandwidth, int Temperature, double Watts, int Mhz);

public interface ITunable
{
    (int Core, int Memory) Current { get; }
    (int Min, int Max) CoreRange { get; }
    (int Min, int Max) MemoryRange { get; }
    int Temperature { get; }
    GpuPowerRange Power { get; }
    void Set(int core, int memory);
    /// Нагружает карту и сверяет ответы. Бросает GpuLostException, если драйвер перезапустился.
    Trial Run(TimeSpan time, CancellationToken stop);
}

public sealed record TuneLimits
{
    public int MaxCore { get; init; } = 360;
    public int MaxMemory { get; init; } = 2400;
    /// Точка, на которой прошлая калибровка повесила компьютер. 0, если такого не было.
    public int FrozeAtCore { get; init; }
    public int FrozeAtMemory { get; init; }
}

public enum TunePhase { Baseline, Core, Memory, Proof, Done }

/// Шаг калибровки. Ok = null, пока проба идёт.
public sealed record TuneStep(TunePhase Phase, int Core, int Memory, bool? Ok, string Note, Trial Trial, double Fraction);

public sealed record TuneResult(int Core, int Memory, double ComputeGain, double BandwidthGain, int Resets, IReadOnlyList<TuneStep> Steps, double Seconds);

/// Подбирает прибавку частот под конкретный экземпляр карты: поднимается по ступенькам, пока ответы верны, и отступает с запасом.
public sealed class Tuner(ITunable card, TuneLimits limits)
{
    /// Отступ от последней удачной точки: короткая проба мягче, чем часы игры.
    public const int CoreMargin = 45, MemoryMargin = 300;
    const int CoreStep = 45, MemoryStep = 300, CoreGrain = 15;
    const double WorthIt = 1.003; // прирост меньше 0,3 % неотличим от шума
    static readonly TimeSpan Short = TimeSpan.FromSeconds(6), Long = TimeSpan.FromSeconds(40);

    readonly List<TuneStep> _steps = [];
    int _resets;
    bool _touched;
    GpuPowerRange _power;

    // Собственный предел пробы. Настройки термозащиты карты не меняем.
    internal static void CheckTemperature(int temperature)
    {
        if (temperature <= 0) throw new InvalidOperationException("Калибровка остановлена: недоступна температура видеокарты.");
        if (temperature >= 83) throw new InvalidOperationException($"Калибровка остановлена: температура видеокарты {temperature} °C. Дайте ей остыть и проверьте охлаждение.");
    }

    void CheckPair(int core, int memory)
    {
        var (c, m) = (card.CoreRange, card.MemoryRange);
        if (core < c.Min || core > c.Max || memory < m.Min || memory > m.Max)
            throw new InvalidOperationException("Калибровка остановлена: смещения частот вне диапазона карты.");
    }

    void CheckPower()
    {
        var power = card.Power;
        if (!power.Valid || power != _power)
            throw new InvalidOperationException("Калибровка остановлена: лимиты мощности карты изменились или недоступны.");
    }

    static string? CheckGain(Trial trial, Trial start, int core, int memory)
    {
        // От каждой прибавки нужен выигрыш. Вторая величина может колебаться в пределах шума.
        if (core > 0 ? trial.Compute <= start.Compute * WorthIt : trial.Compute < start.Compute / WorthIt)
            return "вычисления не подтвердили выигрыш";
        if (memory > 0 ? trial.Bandwidth <= start.Bandwidth * WorthIt : trial.Bandwidth < start.Bandwidth / WorthIt)
            return "скорость памяти не подтвердила выигрыш";
        return null;
    }

    public TuneResult Run(Action<TuneStep>? progress, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        stop.ThrowIfCancellationRequested();
        var before = card.Current;
        CheckPair(before.Core, before.Memory);
        _power = card.Power;
        _touched = false;
        try
        {
            var start = Try(TunePhase.Baseline, 0, 0, Short, 0.02, progress, stop)
                        ?? throw new InvalidOperationException("Карта ошибается уже на заводских частотах. Калибровка невозможна: проверьте нагрев и питание.");

            var coreTop = Math.Min(limits.MaxCore, card.CoreRange.Max);
            if (limits.FrozeAtCore > 0) coreTop = Math.Min(coreTop, limits.FrozeAtCore - CoreGrain);
            var (core, fastest) = (0, start.Compute);
            for (var next = CoreStep; core < coreTop; next += CoreStep)
            {
                var at = Math.Min(next, coreTop);
                if (Try(TunePhase.Core, at, 0, Short, 0.05 + 0.4 * at / Math.Max(1, coreTop), progress, stop, t => t.Compute > fastest * WorthIt ? null : "вычисления больше не ускоряются") is not { } t) break;
                (core, fastest) = (at, t.Compute);
            }
            core = Math.Max(0, core - CoreMargin) / CoreGrain * CoreGrain;

            // Память ошибки прячет, повторяя передачу. Поэтому смотрим на скорость: перестала расти, значит пора остановиться.
            var memoryTop = Math.Min(limits.MaxMemory, card.MemoryRange.Max);
            if (limits.FrozeAtMemory > 0) memoryTop = Math.Min(memoryTop, limits.FrozeAtMemory - MemoryStep);
            var (memory, best) = (0, start.Bandwidth);
            for (var next = MemoryStep; memory < memoryTop; next += MemoryStep)
            {
                var at = Math.Min(next, memoryTop);
                if (Try(TunePhase.Memory, 0, at, Short, 0.45 + 0.3 * at / Math.Max(1, memoryTop), progress, stop, t => t.Bandwidth > best * WorthIt ? null : "скорость больше не растёт") is not { } t) break;
                (memory, best) = (at, t.Bandwidth);
            }
            memory = Math.Max(0, memory - MemoryMargin);

            // Обе прибавки вместе и надолго. Не выдержала: отступаем и доказываем заново.
            Trial? proof = null;
            while ((core, memory) != (0, 0) && (proof = Try(TunePhase.Proof, core, memory, Long, 0.8, progress, stop,
                       t => CheckGain(t, start, core, memory))) is null)
                (core, memory) = (Math.Max(0, core - CoreMargin), Math.Max(0, memory - MemoryMargin));

            // За время пробы карта прогрелась, могла закончиться сторонняя нагрузка.
            // Сравниваем с лучшим результатом без разгона по каждой величине.
            if (proof is { } tested)
            {
                var control = Try(TunePhase.Baseline, 0, 0, Short, 0.96, progress, stop)
                              ?? throw new InvalidOperationException("Не удалось повторить замер на заводских частотах. Настройки не изменены.");
                start = start with { Compute = Math.Max(start.Compute, control.Compute), Bandwidth = Math.Max(start.Bandwidth, control.Bandwidth) };
                if (CheckGain(tested, start, core, memory) is not null)
                {
                    (core, memory) = (0, 0);
                    proof = null;
                }
            }

            stop.ThrowIfCancellationRequested();
            var end = proof ?? start;
            var done = new TuneStep(TunePhase.Done, core, memory, true, "", end, 1);
            progress?.Invoke(done);
            stop.ThrowIfCancellationRequested();
            return new(core, memory, end.Compute / start.Compute - 1, end.Bandwidth / start.Bandwidth - 1, _resets, _steps, clock.Elapsed.TotalSeconds);
        }
        finally { if (_touched) card.Set(before.Core, before.Memory); }
    }

    /// null, если точка не прошла.
    Trial? Try(TunePhase phase, int core, int memory, TimeSpan time, double fraction, Action<TuneStep>? progress, CancellationToken stop, Func<Trial, string?>? judge = null)
    {
        stop.ThrowIfCancellationRequested();
        progress?.Invoke(new(phase, core, memory, null, "", default, fraction));
        stop.ThrowIfCancellationRequested();
        CheckPair(core, memory);
        CheckPower();
        CheckTemperature(card.Temperature);
        stop.ThrowIfCancellationRequested();
        Trial t = default;
        string? fault;
        try
        {
            _touched = true;
            card.Set(core, memory);
            t = card.Run(time, stop);
            CheckTemperature(t.Temperature);
            CheckPower();
            if (card.Current != (core, memory)) throw new InvalidOperationException("Калибровка остановлена: во время пробы изменились смещения частот.");
            if (!double.IsFinite(t.Compute) || t.Compute <= 0 || !double.IsFinite(t.Bandwidth) || t.Bandwidth <= 0)
                throw new InvalidOperationException("Калибровка остановлена: не удалось измерить скорость ядра и памяти.");
            fault = t.Errors > 0 ? $"ошибок в вычислениях: {t.Errors}" : judge?.Invoke(t);
        }
        catch (GpuLostException)
        {
            _resets++;
            fault = "драйвер перезапустился";
            card.Set(0, 0);
        }
        var step = new TuneStep(phase, core, memory, fault is null, fault ?? "", t, fraction);
        _steps.Add(step);
        progress?.Invoke(step);
        return fault is null ? t : null;
    }
}
