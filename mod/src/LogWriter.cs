// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The mod's lines are written on a thread of their own (0.15.0, from Stobe's Foundry 0.17.44; user 2026-12-23: "logging seems to stutter and hold
// the game up"). Meitou writes a line where it is said, about a millisecond each (finding F195), and the falls say a line a body inside the
// simulation tick: a blast that drops a crowd held the frame for as many milliseconds as bodies.
using System.Collections.Concurrent;

namespace PZA.WASDControl.Meitou;

public static class LogWriter
{
    /// <summary>Lines waiting at most; past it they are counted and dropped, and the count is said once the writer has caught up.</summary>
    public const int Cap = 4096;

    static readonly ConcurrentQueue<(Action<string> Sink, string Text)> s_lines = new();
    static readonly AutoResetEvent s_wake = new(false);
    static readonly object s_start = new(), s_write = new();
    static Thread? s_thread;
    static int s_waiting;
    static long s_dropped;

    /// <summary>A sink that returns at once; <paramref name="sink"/> gets the lines in the order they were said, from the writer's thread.</summary>
    public static Action<string> To(Action<string> sink)
    {
        lock (s_start)
        {
            if (s_thread is null)
            {
                s_thread = new Thread(Run) { IsBackground = true, Name = "PZA WASD Control log" };
                s_thread.Start();
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
                AppDomain.CurrentDomain.UnhandledException += (_, _) => Flush();   // a crash keeps its last lines
            }
        }
        return text =>
        {
            if (Interlocked.Increment(ref s_waiting) > Cap)
            {
                Interlocked.Decrement(ref s_waiting);
                Interlocked.Increment(ref s_dropped);
                return;
            }
            s_lines.Enqueue((sink, text));
            s_wake.Set();
        };
    }

    /// <summary>Everything said so far is written before this returns (at most two seconds' wait for a write that hangs).</summary>
    public static void Flush()
    {
        if (!Monitor.TryEnter(s_write, 2000)) return;
        try { Drain(); }
        finally { Monitor.Exit(s_write); }
    }

    static void Run()
    {
        while (true)
        {
            s_wake.WaitOne();
            lock (s_write) Drain();
        }
    }

    static void Drain()
    {
        while (s_lines.TryDequeue(out var line))
        {
            Interlocked.Decrement(ref s_waiting);
            try
            {
                line.Sink(line.Text);
                if (s_lines.IsEmpty && Interlocked.Exchange(ref s_dropped, 0) is > 0 and var n)
                    line.Sink($"WASD Control: {n} log lines dropped (more than {Cap} waiting)");
            }
            catch { /* a log that cannot be written never stops the game */ }
        }
    }
}
