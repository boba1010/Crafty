using System.Diagnostics;
using System.Text;

namespace CraftyNative;

// Temporary diagnostics. Call only from the main thread.
public static class FrameProfiler
{
    private static readonly Dictionary<string, double> _totals = [];
    private static readonly Dictionary<string, long> _gauges = [];
    private static long _windowStart = Stopwatch.GetTimestamp();
    private static int _frames;
    private static TimeSpan _lastPause = GC.GetTotalPauseDuration();
    private static int _lastGen2 = GC.CollectionCount(2);

    public static int DrawCalls;
    public static long Triangles;

    public static long Start() => Stopwatch.GetTimestamp();

    public static void Stop(string name, long start)
    {
        _totals[name] = _totals.GetValueOrDefault(name) + Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    public static void Gauge(string name, long value) => _gauges[name] = value;

    public static void EndFrame()
    {
        _frames++;
        double elapsed = Stopwatch.GetElapsedTime(_windowStart).TotalMilliseconds;

        if (elapsed < 1000)
            return;

        var text = new StringBuilder();
        double measured = 0;
        text.Append($"[prof] frame {elapsed / _frames:F2} ms");

        foreach (var (name, total) in _totals.OrderByDescending(p => p.Value))
        {
            measured += total;
            text.Append($" | {name} {total / _frames:F2}");
        }

        text.Append($" | unmeasured {(elapsed - measured) / _frames:F2}");

        var pause = GC.GetTotalPauseDuration();
        int gen2 = GC.CollectionCount(2);

        text.Append($"\n[prof] draws {DrawCalls / _frames} | tris {Triangles / _frames:N0}");

        foreach (var (name, value) in _gauges)
            text.Append($" | {name} {value}");

        text.Append($" | gcPause {(pause - _lastPause).TotalMilliseconds:F0} ms/s | gen2 {gen2 - _lastGen2}");

        Console.WriteLine(text.ToString());

        _lastPause = pause;
        _lastGen2 = gen2;
        _totals.Clear();
        DrawCalls = 0;
        Triangles = 0;
        _frames = 0;
        _windowStart = Stopwatch.GetTimestamp();
    }
}