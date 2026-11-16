using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace SAIN.Helpers;

/// <summary>
/// Opt-in stopwatch profiler. Logs where SAIN's main thread time goes every few seconds.
/// </summary>
public static class SainProfiler
{
    public static bool Enabled;

    // Mirrored from the BepInEx config, lives here so the vision hot path reads a plain static.
    public static bool SkipIdleLooks = true;

    private const float REPORT_INTERVAL = 10f;

    public enum Section
    {
        WorldTick,
        Players,
        SoundCaches,
        WorldMisc,
        ManagerMisc,
        Bots,
        DirectionJob,
        VisionFind,
        VisionCommands,
        VisionWait,
        VisionAnalyze,
        EftLook,
        PlaceJob,
        CoverFinder,
        Count,
    }

    public enum Counter
    {
        Looks,
        LooksSkipped,
        VisionPairs,
        VisionRays,
        EnemyTicks,
        Count,
    }

    // Sections that run inside WorldTick, the rest are coroutines and add to the total.
    private static readonly bool[] _insideWorldTick = new bool[(int)Section.Count];
    private static readonly long[] _ticks = new long[(int)Section.Count];
    private static readonly long[] _counters = new long[(int)Counter.Count];
    private static readonly Dictionary<Type, int> _classSlots = [];
    private static readonly List<string> _classNames = [];
    private static readonly List<long> _classTicks = [];
    private static readonly List<KeyValuePair<string, double>> _sorted = [];
    private static readonly StringBuilder _sb = new();
    private static int _frames;
    private static float _frameTime;
    private static float _nextReportTime;

    static SainProfiler()
    {
        _insideWorldTick[(int)Section.Players] = true;
        _insideWorldTick[(int)Section.SoundCaches] = true;
        _insideWorldTick[(int)Section.WorldMisc] = true;
        _insideWorldTick[(int)Section.ManagerMisc] = true;
        _insideWorldTick[(int)Section.Bots] = true;
    }

    public static long Start()
    {
        return Enabled ? Stopwatch.GetTimestamp() : 0L;
    }

    public static void Stop(Section section, long start)
    {
        if (start != 0L)
        {
            _ticks[(int)section] += Stopwatch.GetTimestamp() - start;
        }
    }

    public static void StopClass(object botClass, long start)
    {
        if (start == 0L)
        {
            return;
        }
        long elapsed = Stopwatch.GetTimestamp() - start;
        Type type = botClass.GetType();
        if (!_classSlots.TryGetValue(type, out int slot))
        {
            slot = _classNames.Count;
            _classSlots.Add(type, slot);
            _classNames.Add(type.Name);
            _classTicks.Add(0L);
        }
        _classTicks[slot] += elapsed;
    }

    public static void Count(Counter counter, int amount = 1)
    {
        if (Enabled)
        {
            _counters[(int)counter] += amount;
        }
    }

    public static void FrameEnd(int bots, int activeBots, int enemyPairs)
    {
        if (!Enabled)
        {
            if (_frames != 0)
            {
                Reset();
            }
            return;
        }
        _frames++;
        _frameTime += Time.unscaledDeltaTime;
        float now = Time.realtimeSinceStartup;
        if (_nextReportTime == 0f)
        {
            _nextReportTime = now + REPORT_INTERVAL;
            return;
        }
        if (now >= _nextReportTime)
        {
            _nextReportTime = now + REPORT_INTERVAL;
            Report(bots, activeBots, enemyPairs);
            Reset();
        }
    }

    private static void Reset()
    {
        Array.Clear(_ticks, 0, _ticks.Length);
        Array.Clear(_counters, 0, _counters.Length);
        for (int i = 0; i < _classTicks.Count; i++)
        {
            _classTicks[i] = 0L;
        }
        _frames = 0;
        _frameTime = 0f;
    }

    private static double MsPerFrame(long ticks)
    {
        return ticks * 1000.0 / Stopwatch.Frequency / _frames;
    }

    private static void Report(int bots, int activeBots, int enemyPairs)
    {
        if (_frames == 0 || _frameTime <= 0f)
        {
            return;
        }
        CultureInfo inv = CultureInfo.InvariantCulture;
        double frameMs = _frameTime * 1000.0 / _frames;

        long total = _ticks[(int)Section.WorldTick];
        for (int i = 0; i < (int)Section.Count; i++)
        {
            if (i != (int)Section.WorldTick && !_insideWorldTick[i])
            {
                total += _ticks[i];
            }
        }
        double totalMs = MsPerFrame(total);

        _sb.Clear();
        _sb.Append("[SAIN perf] ")
            .Append(_frameTime.ToString("F1", inv))
            .Append(" s, ")
            .Append(frameMs.ToString("F2", inv))
            .Append(" ms/frame (")
            .Append((1000.0 / frameMs).ToString("F0", inv))
            .Append(" fps). Bots ")
            .Append(bots)
            .Append(" (")
            .Append(activeBots)
            .Append(" active), enemy pairs ")
            .Append(enemyPairs)
            .Append(". SAIN measured ")
            .Append(totalMs.ToString("F3", inv))
            .Append(" ms/frame (")
            .Append((totalMs / frameMs * 100.0).ToString("F1", inv))
            .AppendLine("%)");

        _sorted.Clear();
        for (int i = 0; i < (int)Section.Count; i++)
        {
            if (i != (int)Section.WorldTick)
            {
                _sorted.Add(new(((Section)i).ToString(), MsPerFrame(_ticks[i])));
            }
        }
        AppendSorted("  Sections (ms/frame): ", inv, 0.0005);

        _sorted.Clear();
        for (int i = 0; i < _classNames.Count; i++)
        {
            _sorted.Add(new(_classNames[i], MsPerFrame(_classTicks[i])));
        }
        AppendSorted("  Bot classes (ms/frame): ", inv, 0.002);

        double seconds = _frameTime;
        _sb.Append("  Per second: ");
        for (int i = 0; i < (int)Counter.Count; i++)
        {
            if (i > 0)
            {
                _sb.Append(", ");
            }
            _sb.Append((Counter)i).Append(' ').Append((_counters[i] / seconds).ToString("F0", inv));
        }
        Logger.LogInfo(_sb.ToString());
    }

    private static void AppendSorted(string title, CultureInfo inv, double min)
    {
        _sorted.Sort((a, b) => b.Value.CompareTo(a.Value));
        _sb.Append(title);
        bool first = true;
        foreach (var pair in _sorted)
        {
            if (pair.Value < min)
            {
                continue;
            }
            if (!first)
            {
                _sb.Append(", ");
            }
            first = false;
            _sb.Append(pair.Key).Append(' ').Append(pair.Value.ToString("F3", inv));
        }
        _sb.AppendLine();
    }
}
