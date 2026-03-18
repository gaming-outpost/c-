using System.Diagnostics;

namespace CoastalCommandCenter.Services;

/// <summary>
/// Lightweight performance instrumentation. Logs elapsed time for labelled sections
/// to the console with a [PERF] prefix. Zero overhead when disabled.
/// </summary>
public static class PerfLog
{
    public static bool Enabled { get; set; } =
#if DEBUG
        true;
#else
        false;
#endif

    /// <summary>Starts a named timing section and returns the running <see cref="Stopwatch"/>.</summary>
    public static Stopwatch Begin(string label)
    {
        if (Enabled)
        {
            Console.WriteLine($"[PERF] {label} — started");
        }

        return Stopwatch.StartNew();
    }

    /// <summary>Stops <paramref name="sw"/> and logs the elapsed time for <paramref name="label"/>.</summary>
    public static void End(string label, Stopwatch sw)
    {
        sw.Stop();
        if (Enabled)
        {
            Console.WriteLine($"[PERF] {label} — {sw.ElapsedMilliseconds}ms");
        }
    }
}
