using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ChatteringCheck
{
    enum Operation { Single, Double, Drag }

    // A trial starts with the first press and ends after a quiet period following release.
    // Even indices are Down, odd indices are Up. Only complete trials are published.
    sealed class Trial
    {
        public readonly double[] Times;
        public readonly double[] Gaps;
        public readonly double MaxGap;
        public readonly Operation Kind;
        public readonly bool Reached;
        public readonly int DoubleLimit;
        public Trial(double[] times, Operation kind, bool reached, int doubleLimit)
        {
            Times = times;
            Kind = kind;
            Reached = reached;
            DoubleLimit = doubleLimit;
            Gaps = new double[Count - 1];
            for (int i = 0; i < Gaps.Length; i++)
            {
                Gaps[i] = times[2 * i + 2] - times[2 * i + 1];
                MaxGap = Math.Max(MaxGap, Gaps[i]);
            }
        }
        public int Count { get { return Times.Length / 2; } }
        public double Duration { get { return Times.Last() - Times[0]; } }
        public double? DoubleInterval { get { return Kind == Operation.Double && Count == 2 ? Times[2] - Times[0] : (double?)null; } }
        public int Extra { get { return Math.Max(0, Count - (Kind == Operation.Double ? 2 : 1)); } }
        public bool Split { get { return Extra > 0; } }
        public bool Short { get { return Kind == Operation.Double && Count < 2; } }
        public bool Late { get { return DoubleInterval > DoubleLimit; } }
        public bool Miss { get { return Kind == Operation.Drag && !Reached; } }
        public bool Issue { get { return Split || Short || Late || Miss; } }
        public bool Covered(int threshold) { return Kind != Operation.Double && Split && MaxGap < threshold; }
    }

    // Updated on demand by the UI, never while receiving a mouse report.
    sealed class TrialStats
    {
        public int Count, Splits, Good, Extra, Misses, Short, Late, Pairs;
        public double Longest, IntervalSum;
        public double ShortestGap = double.PositiveInfinity;

        // Both the slider and the recommendation use integer limits of 1..100 ms.
        // Bin n is [n,n+1), so an exact threshold is never included. The original
        // times remain in each trial for display, classification and export.
        readonly int[] gaps = new int[100];

        public void Add(Trial t)
        {
            Count++;
            Extra += t.Extra;
            if (t.Split) Splits++;
            if (t.Miss) Misses++;
            if (t.Short) Short++;
            if (t.Late) Late++;
            if (!t.Issue) Good++;
            if (t.DoubleInterval.HasValue)
            {
                Pairs++;
                IntervalSum += t.DoubleInterval.Value;
            }
            if (t.Kind == Operation.Double ? t.Issue : !t.Split) return;
            Longest = Math.Max(Longest, t.MaxGap);
            ShortestGap = Math.Min(ShortestGap, t.MaxGap);
            if (t.MaxGap < gaps.Length) gaps[(int)t.MaxGap]++;
        }

        public int Below(int threshold)
        {
            int count = 0;
            for (int i = 0; i < threshold; i++) count += gaps[i];
            return count;
        }

        public int? Candidate()
        {
            if (Splits == 0) return null;
            int rank = (int)Math.Ceiling(Splits * 0.95);
            for (int i = 0; i < gaps.Length; i++)
            {
                rank -= gaps[i];
                if (rank <= 0) return i + 1;
            }
            return null; // The 95th percentile is at least 100 ms.
        }
    }

    sealed class Measurement
    {
        public readonly Operation Kind;
        public readonly int DoubleLimit;
        public int QuietMs { get { return Kind == Operation.Double ? Math.Max(600, DoubleLimit) : 400; } }
        bool reached;
        public Measurement(Operation kind = Operation.Single, int doubleLimit = 500)
        {
            Kind = kind;
            DoubleLimit = doubleLimit;
        }
        readonly List<Trial> trials = new List<Trial>();
        public IReadOnlyList<Trial> Trials { get { return trials; } }
        TrialStats stats = new TrialStats();
        public TrialStats Stats
        {
            get
            {
                while (stats.Count < trials.Count) stats.Add(trials[stats.Count]);
                return stats;
            }
        }
        readonly List<double> pending = new List<double>();
        IntPtr device;
        public int Discarded { get; private set; }
        public int UnmatchedUps { get; private set; }
        public bool Active { get { return pending.Count > 0; } }
        public bool Down { get { return pending.Count % 2 == 1; } }
        public int Presses { get { return (pending.Count + 1) / 2; } }
        public double SinceLast(double now) { return Active ? now - pending.Last() : 0; }

        public bool FinishIfQuiet(double now)
        {
            if (!Active || Down || SinceLast(now) < QuietMs) return false;
            trials.Add(new Trial(pending.ToArray(), Kind, reached, DoubleLimit));
            pending.Clear();
            return true;
        }

        // A report can contain both transitions. Preserve the prior button state
        // and the zero-length interval instead of cancelling an ongoing press.
        public void Report(double now, bool down, bool up, IntPtr source, bool inside, double x)
        {
            if (down && up && Down)
            {
                Input(now, false, source, inside, x);
                Input(now, true, source, inside, x);
                return;
            }
            if (down) Input(now, true, source, inside, x);
            if (up) Input(now, false, source, inside, x);
        }

        // x is relative to the pad width. A split drag can resume anywhere on the pad.
        public void Input(double now, bool down, IntPtr source, bool inside, double x = 0)
        {
            FinishIfQuiet(now);
            if (!Active)
            {
                if (inside && !down && Kind != Operation.Drag) UnmatchedUps++;
                if (!inside || !down || (Kind == Operation.Drag && x > 0.20)) return;
                device = source;
                reached = false;
            }
            if (source != device) return;
            if (down && !inside)
            {
                Cancel();
                return;
            }
            if (Down == down || (Active && now < pending.Last()))
            {
                Cancel();
                return;
            }
            if (!down && Kind == Operation.Drag) reached = inside && x >= 0.80;
            pending.Add(now);
        }

        public void Cancel()
        {
            if (Active) Discarded++;
            pending.Clear();
        }
        public void Undo()
        {
            if (Active || trials.Count == 0) return;
            trials.RemoveAt(trials.Count - 1);
            stats = new TrialStats();
        }
        public void Reset()
        {
            pending.Clear();
            trials.Clear();
            stats = new TrialStats();
            Discarded = 0;
            UnmatchedUps = 0;
        }

        // Smallest whole millisecond value strictly above the 95th percentile
        // of per-trial maxima. Do not turn long gaps into an excessive delay.
        public int? Candidate()
        {
            return Kind == Operation.Double ? null : Stats.Candidate();
        }

        public void Export(string path, int? threshold)
        {
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                writer.WriteLine("trial,event,elapsed_ms,interval_ms,clicks,split,max_gap_ms,threshold_ms,covered,source,operation,duration_ms,extra,double_interval_ms,double_limit_ms,drag_reached,result");
                for (int i = 0; i < Trials.Count; i++)
                {
                    Trial t = Trials[i];
                    for (int j = 0; j < t.Times.Length; j++)
                    {
                        writer.WriteLine(string.Join(",", i + 1, j % 2 == 0 ? "DOWN" : "UP",
                            Ms(t.Times[j] - t.Times[0]), j == 0 ? "" : Ms(t.Times[j] - t.Times[j-1]),
                            t.Count, t.Split ? 1 : 0, t.Gaps.Length > 0 ? Ms(t.MaxGap) : "", threshold,
                            t.Split && threshold.HasValue && Kind != Operation.Double ? (t.Covered(threshold.Value) ? "1" : "0") : "",
                            threshold.HasValue ? "raw" : "app", Kind, Ms(t.Duration), t.Extra,
                            t.DoubleInterval.HasValue ? Ms(t.DoubleInterval.Value) : "",
                            Kind == Operation.Double ? DoubleLimit.ToString() : "",
                            Kind == Operation.Drag ? (t.Reached ? "1" : "0") : "",
                            t.Split ? "extra" : t.Short ? "missing" : t.Late ? "late" : t.Miss ? "miss" : "ok"));
                    }
                }
            }
        }
        public static string Ms(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
