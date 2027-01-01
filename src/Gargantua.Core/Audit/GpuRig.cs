using System.Diagnostics;
using System.Runtime.InteropServices;
using Gargantua.Core.Platform;

namespace Gargantua.Core.Audit;

/// Испытательный стенд: гоняет на видеокарте вычисления с известным ответом и сверяет каждое число.
public sealed class GpuRig(Nvml gpu) : ITunable, IDisposable
{
    const int Answers = 1 << 18;          // по одному числу на поток шейдера
    const uint MemoryBytes = 384u << 20;  // заведомо больше кэша карты

    /// Полная загрузка вычислителей: целые и дробные вперемешку. Ответ зависит от каждого шага.
    const string Heat = """
        RWByteAddressBuffer Answer : register(u0);
        cbuffer C : register(b0) { uint Seed; uint Loops; uint2 Pad; };
        [numthreads(64, 1, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            uint n = id.x;
            uint4 a = uint4(n, n ^ Seed, n * 747796405u + Seed, ~n);
            float4 f = float4(a & 0xFFFF) / 65536.0 + 1.0;
            [loop] for (uint i = 0; i < Loops; i++)
            {
                a = a * 1664525u + 1013904223u;
                a ^= a.yzwx >> 15;
                f = mad(f, f.wxyz, 0.375);
                f = f - floor(f) + 1.0;
                a += asuint(f.zwxy) >> 9;
            }
            a ^= asuint(f);
            Answer.Store(n * 4, a.x ^ a.y ^ a.z ^ a.w);
        }
        """;

    /// Полная загрузка шины памяти: перекладывает буфер, меняя его, а в конце считает контрольную сумму.
    const string Pour = """
        RWByteAddressBuffer From : register(u0);
        RWByteAddressBuffer To : register(u1);
        RWByteAddressBuffer Sum : register(u2);
        cbuffer C : register(b0) { uint Key; uint Mode; uint2 Pad; };
        [numthreads(256, 1, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            uint at = (id.x + id.y * 256 * 1024) * 64;
            if (Mode == 0)
                for (uint i = 0; i < 4; i++) To.Store4(at + i * 16, uint4(at, i, at ^ Key, Key) * 2654435761u);
            else if (Mode == 1)
                for (uint i = 0; i < 4; i++) To.Store4(at + i * 16, From.Load4(at + i * 16).yzwx + Key);
            else
            {
                uint4 s = 0;
                for (uint i = 0; i < 4; i++) s += From.Load4(at + i * 16) * (i * 2 + 1);
                Sum.InterlockedAdd(0, s.x ^ s.z);
                Sum.InterlockedAdd(4, s.y ^ s.w);
            }
        }
        """;

    sealed class Kit : IDisposable
    {
        public readonly Direct3D D3d = new();
        public readonly nint Heat, Pour, Constants, Readback;
        public readonly Direct3D.Store Answer, A, B, Sum;

        public Kit()
        {
            Heat = D3d.Shader(GpuRig.Heat);
            Pour = D3d.Shader(GpuRig.Pour);
            Constants = D3d.Constants(16);
            Readback = D3d.Readback(Answers * 4);
            Answer = D3d.Storage(Answers * 4);
            Sum = D3d.Storage(Answers * 4); // размер как у Answer: общий буфер чтения требует равенства
            A = D3d.Storage(MemoryBytes);
            B = D3d.Storage(MemoryBytes);
        }

        public void Dispose() => D3d.Dispose();
    }

#pragma warning disable CS0649 // На Linux стенд не запускается: набор всегда остаётся null
    Kit? _kit;
#pragma warning restore CS0649
    uint[]? _heatTruth;
    readonly Dictionary<int, ulong> _pourTruth = [];
    readonly uint[] _answer = new uint[Answers];

    public (int Core, int Memory) Current => (gpu.Offset(false).Mhz, gpu.Offset(true).Mhz);
    public (int Min, int Max) CoreRange => gpu.Offset(false) is var o ? (o.Min, o.Max) : default;
    public (int Min, int Max) MemoryRange => gpu.Offset(true) is var o ? (o.Min, o.Max) : default;
    public int Temperature => gpu.Read().Temperature;
    public GpuPowerRange Power => gpu.Power();

    public void Set(int core, int memory)
    {
        gpu.SetOffset(false, core);
        gpu.SetOffset(true, memory);
        if (Current != (core, memory)) throw new InvalidOperationException("Драйвер не подтвердил пробные частоты");
    }

    public Trial Run(TimeSpan time, CancellationToken stop)
    {
#if !WINDOWS
        // На Linux нет D3D11: сверять ответы вычислителей нечем. Наблюдение за картой — через MangoHud.
        throw new InvalidOperationException("На Linux нет D3D11; для наблюдения используйте MangoHud");
#else
        try
        {
            stop.ThrowIfCancellationRequested();
            Tuner.CheckTemperature(gpu.Read().Temperature);
            _kit ??= new();
            var clock = Stopwatch.StartNew();
            var (errors, heatRuns, heatTime, pourBytes, pourTime) = (0, 0L, 0.0, 0.0, 0.0);
            var (hottest, watts, mhz, readings) = (0, 0.0, 0, 0);
            while (clock.Elapsed < time)
            {
                stop.ThrowIfCancellationRequested();
                var (e1, t1) = HeatRound(loops: 1500, rounds: 24);
                errors += e1; heatRuns += 24; heatTime += t1;

                var r = gpu.Read();
                Tuner.CheckTemperature(r.Temperature);
                (hottest, watts, mhz, readings) = (Math.Max(hottest, r.Temperature), watts + r.Watts, mhz + r.CoreMhz, readings + 1);

                // Лёгкая нагрузка с паузами: карта уходит на самые высокие частоты, где нестабильность проявляется первой.
                for (var i = 0; i < 6; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    errors += HeatRound(loops: 1500, rounds: 1).Errors;
                    Thread.Sleep(4);
                }

                var (e2, t2) = PourRound(passes: 24);
                errors += e2; pourBytes += 24.0 * MemoryBytes * 2; pourTime += t2;
            }
            return new(errors, heatRuns / heatTime, pourBytes / pourTime / 1e9, hottest, watts / Math.Max(1, readings), mhz / Math.Max(1, readings));
        }
        catch (GpuLostException)
        {
            // Устройство мертво, следующая проба начнёт с нового. Драйверу нужно время прийти в себя.
            _kit?.Dispose();
            _kit = null;
            Thread.Sleep(3000);
            throw;
        }
#endif
    }

    (int Errors, double Seconds) HeatRound(uint loops, int rounds)
    {
        var k = _kit!;
        k.D3d.Write(k.Constants, [12345, loops, 0, 0]);
        var from = Stopwatch.GetTimestamp();
        for (var i = 0; i < rounds; i++) k.D3d.Dispatch(k.Heat, k.Constants, Answers / 64, 1, k.Answer);
        k.D3d.Read(k.Answer, k.Readback, MemoryMarshal.AsBytes(_answer.AsSpan()));
        var seconds = Stopwatch.GetElapsedTime(from).TotalSeconds;
        if (_heatTruth is null) { _heatTruth = [.. _answer]; return (0, seconds); }
        var errors = 0;
        for (var i = 0; i < Answers; i++) if (_answer[i] != _heatTruth[i]) errors++;
        return (errors, seconds);
    }

    (int Errors, double Seconds) PourRound(int passes)
    {
        var k = _kit!;
        const uint groupsX = 1024, groupsY = MemoryBytes / 64 / 256 / groupsX;
        void Step(uint key, uint mode, Direct3D.Store from, Direct3D.Store to)
        {
            k.D3d.Write(k.Constants, [key, mode, 0, 0]);
            k.D3d.Dispatch(k.Pour, k.Constants, groupsX, groupsY, from, to, k.Sum);
        }

        k.D3d.Fill(k.Sum, 0);
        Step(99, 0, k.B, k.A);
        k.D3d.Read(k.Sum, k.Readback, MemoryMarshal.AsBytes(_answer.AsSpan())); // дожидаемся заливки, она в замер не входит
        var from = Stopwatch.GetTimestamp();
        for (var i = 0; i < passes; i++) Step((uint)i * 77 + 1, 1, i % 2 == 0 ? k.A : k.B, i % 2 == 0 ? k.B : k.A);
        k.D3d.Read(k.Sum, k.Readback, MemoryMarshal.AsBytes(_answer.AsSpan()));
        var seconds = Stopwatch.GetElapsedTime(from).TotalSeconds;
        Step(0, 2, passes % 2 == 0 ? k.A : k.B, passes % 2 == 0 ? k.B : k.A);
        k.D3d.Read(k.Sum, k.Readback, MemoryMarshal.AsBytes(_answer.AsSpan()));
        var sum = _answer[0] | (ulong)_answer[1] << 32;
        if (_pourTruth.TryAdd(passes, sum)) return (0, seconds);
        return (_pourTruth[passes] == sum ? 0 : 1, seconds);
    }

    public void Dispose() => _kit?.Dispose();
}
