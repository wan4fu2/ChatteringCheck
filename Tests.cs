using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ChatteringCheck
{
    static class Tests
    {
        static readonly IntPtr Mouse = new IntPtr(1);
        static void Check(bool valid, string name)
        {
            if (!valid) throw new Exception(name);
            Console.WriteLine("PASS " + name);
        }

        static void TrialInput(Measurement m, params double[] times)
        {
            for (int i = 0; i < times.Length; i++)
                m.Input(times[i], (i % 2) == 0, Mouse, true);
            m.FinishIfQuiet(times[times.Length-1] + m.QuietMs + 1);
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                Run();
                return 0;
            }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
        }

        static void Run()
        {
            TestInputUpdates();
            TestStatistics();
            var m = new Measurement();
            m.Input(10, true, Mouse, false);
            m.Input(11, false, Mouse, true);
            Check(!m.Active, "outside clicks and orphan releases ignored");
            Check(m.UnmatchedUps == 1, "unmatched release is visible and does not fabricate a press");
            m.Reset();
            Check(m.UnmatchedUps == 0, "reset clears incomplete input count");
            m.Input(12, true, Mouse, true);
            m.Input(21, false, new IntPtr(2), true);
            Check(m.Down && !m.FinishIfQuiet(901), "long press and second device");
            m.Input(902, false, Mouse, false);
            Check(!m.FinishIfQuiet(1301) && m.FinishIfQuiet(1302) && m.Trials.Count == 1, "400 ms quiet boundary");
            Check(!m.Trials[0].Split && m.Candidate() == null, "single click has no suggestion");
            TrialInput(m, 1500, 1520, 1521.5, 1570, 1580, 1588);
            var t = m.Trials[1];
            Check(t.Split && t.Count == 3 && t.MaxGap == 10 && t.Gaps[0] == 1.5, "triple click");
            Check(!t.Covered(10) && t.Covered(11) && m.Candidate() == 11, "strict threshold");
            m.Export("test-output/test.csv", 10);
            var lines = File.ReadAllLines("test-output/test.csv");
            Check(lines.Length == 9 && lines[5] == "2,DOWN,21.5,1.5,3,1,10,10,0,raw,Single,88,2,,,,extra", "CSV timing and comparison");
            TrialInput(m, 2100, 2110, 2510, 2520);
            Check(m.Trials.Count == 4, "late timer still separates trials");
            m.Input(3000, true, Mouse, true);
            m.Input(3001, true, Mouse, true);
            Check(!m.Active && m.Discarded == 1, "invalid sequence discarded");
            m.Reset();
            TrialInput(m, 0, 1200, 1300, 3600);
            Check(m.Trials[0].Split && m.Candidate() == null, "no recommendation over 100 ms");
            for (int i = 0; i < 19; i++) TrialInput(m, 0, 10, 16.25, 88);
            Check(m.Candidate() == 7, "nearest-rank p95");
            m.Reset();
            TrialInput(m, 10, 10, 10, 50);
            Check(m.Trials[0].Split && m.Candidate() == 1, "zero-length intervals");
            var app = new App();
            Render(app, 950, 790, "empty");
            var history = (ListBox)app.Window.FindName("History");
            Check(history.Items.Count == 0 && history.ActualHeight == 5 * 28, "empty history reserves five rows");
            TrialInput(app.Data, 10, 123);
            TrialInput(app.Data, 1200, 1208, 1229, 1300);
            TrialInput(app.Data, 2200, 2240, 2251, 2261, 2294, 2300);
            TrialInput(app.Data, 3200, 5300);
            app.Refresh();
            Check(((TextBlock)app.Window.FindName("Rate")).Text.StartsWith("50"), "rate based on affected trials");
            ((Slider)app.Window.FindName("Delay")).Value = 22;
            Check(((TextBlock)app.Window.FindName("Coverage")).Text.Contains(" 1 回"), "slider recalculates");
            Render(app, 840, 610, "sample");
            Check(history.Items.Count == 4 && history.ActualHeight == 5 * 28, "four entries keep the five-row height");
            ((Button)app.Window.FindName("Undo")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(app.Data.Trials.Count == 3, "undo");
            var mode = (ComboBox)app.Window.FindName("SourceMode");
            mode.SelectedIndex = 1;
            Check(app.Data.Trials.Count == 0, "independent app mode");
            TrialInput(app.Data, 10, 113);
            app.Refresh();
            app.Data.Export("test-output/app.csv", null);
            Check(File.ReadAllLines("test-output/app.csv")[2].Contains(",,,,app,"), "no raw estimates in app export");
            Render(app, 950, 705, "verify");
            mode.SelectedIndex = 0;
            Check(app.Data.Trials.Count == 3, "raw data retained");
            var pairs = new Measurement(Operation.Double, 500);
            TrialInput(pairs, 0, 64, 500, 580);
            Check(!pairs.Trials[0].Issue && pairs.Trials[0].Gaps[0] == 436 && pairs.Trials[0].DoubleInterval == 500,
                "two intentional clicks with 436ms gap and exact time limit");
            TrialInput(pairs, 0, 70, 501, 590);
            Check(pairs.Trials[1].Late && !pairs.Trials[1].Split, "late second click");
            TrialInput(pairs, 0, 70);
            Check(pairs.Trials[2].Short && !pairs.Trials[2].Split, "missing second click");
            TrialInput(pairs, 0, 7, 13, 70, 160, 220);
            Check(pairs.Trials[3].Extra == 1 && pairs.Trials[3].Split && !pairs.Trials[3].DoubleInterval.HasValue &&
                !pairs.Trials[3].Covered(100) && pairs.Candidate() == null, "ambiguous triple excluded from recommendations");
            ((RadioButton)app.Window.FindName("Double")).IsChecked = true;
            Check(app.Data.Kind == Operation.Double && app.Data.Trials.Count == 0, "double tab");
            TrialInput(app.Data, 0, 60, 140, 200);
            TrialInput(app.Data, 0, 70, 170, 234);
            TrialInput(app.Data, 0, 70);
            TrialInput(app.Data, 0, 50, 120, 130, 136, 191);
            ((Slider)app.Window.FindName("Delay")).Value = 90;
            app.Refresh();
            Check(((TextBlock)app.Window.FindName("Coverage")).Text.Contains(" 1 組") &&
                ((TextBlock)app.Window.FindName("Extra")).Text == "1 回", "double comparison uses release gap");
            Render(app, 950, 765, "double");
            app.Data.Export("test-output/double.csv", 90);
            Check(File.ReadAllLines("test-output/double.csv")[1].Contains("90,,raw,Double,200,0,140,"), "double CSV");
            ((RadioButton)app.Window.FindName("Drag")).IsChecked = true;
            var drag = app.Data;
            drag.Input(0, true, Mouse, true, 0.21);
            Check(drag.Kind == Operation.Drag && !drag.Active, "drag requires start zone");
            drag.Input(0, true, Mouse, true, 0.20);
            drag.Input(985, false, Mouse, true, 0.80);
            drag.FinishIfQuiet(1400);
            Check(!drag.Trials[0].Issue && drag.Trials[0].Duration == 985, "complete drag");
            drag.Input(1500, true, Mouse, true, 0.1);
            drag.Input(1740, false, Mouse, true, 0.4);
            drag.Input(1755, true, Mouse, true, 0.42);
            drag.Input(2333, false, Mouse, true, 0.9);
            drag.FinishIfQuiet(2740);
            Check(drag.Trials[1].Split && !drag.Trials[1].Miss && drag.Trials[1].Duration == 833 && drag.Candidate() == 16, "interrupted drag reaching goal");
            drag.Input(2900, true, Mouse, true, 0.18);
            drag.Input(3120, false, Mouse, true, 0.79);
            drag.FinishIfQuiet(3600);
            Check(drag.Trials[2].Miss && !drag.Trials[2].Split, "release before goal");
            drag.Input(3800, true, Mouse, true, 0.1);
            drag.Input(4000, false, Mouse, false, 1.2);
            drag.FinishIfQuiet(4500);
            Check(drag.Trials[3].Miss, "outside goal");
            app.Refresh();
            Render(app, 950, 765, "drag");
            drag.Export("test-output/drag.csv", 90);
            Check(File.ReadAllLines("test-output/drag.csv")[4].EndsWith("Drag,833,1,,,1,extra"), "drag CSV");
            mode.SelectedIndex = 1;
            Check(app.Data.Kind == Operation.Drag && app.Data.Trials.Count == 0, "app drag independent");
            ((RadioButton)app.Window.FindName("Single")).IsChecked = true;
            Check(app.Data.Kind == Operation.Single && app.Data.Trials.Count == 1, "app single retained");
            mode.SelectedIndex = 0;
            Check(app.Data.Trials.Count == 3, "raw single retained after all tab changes");
            for (int i = 0; i < 9; i++) TrialInput(app.Data, 0, 80 + i);
            app.Refresh();
            Render(app, 950, 925, "history");
            var first = (ListBoxItem)history.ItemContainerGenerator.ContainerFromIndex(0);
            Check(history.Items.Count == 12 && ((Row)history.Items[0]).Index == 12 &&
                history.ActualHeight == 5 * first.ActualHeight, "five visible rows, newest first, full history retained");
            var seq = app.Data;
            int before = seq.Trials.Count;
            seq.Report(0, true, false, Mouse, true, 0.5);
            seq.Report(82, false, true, Mouse, true, 0.5);
            seq.Report(89, true, false, Mouse, true, 0.5);
            seq.Report(121, false, true, Mouse, true, 0.5);
            seq.FinishIfQuiet(522);
            app.Refresh();
            Render(app, 950, 790, "split-after-five");
            var top = (Row)history.Items[0];
            Check(top.Index == before + 1 && top.Result == "疑い" && top.Gaps == "7" && top.Count == 2,
                "7 ms re-press detected and shown as newest after 12 rows");
            seq.Report(1000, true, false, Mouse, true, 0.5);
            seq.Report(1050, true, true, Mouse, true, 0.5);
            seq.Report(1150, false, true, Mouse, true, 0.5);
            seq.FinishIfQuiet(1550);
            Check(seq.Trials[before+1].Split && seq.Trials[before+1].MaxGap == 0 && !seq.Active, "combined raw flags while held");
            seq.Report(1700, true, true, Mouse, true, 0.5);
            seq.FinishIfQuiet(2100);
            Check(!seq.Trials[before+2].Split && seq.Trials[before+2].Count == 1, "combined raw flags while released");
            app.Refresh();
            Check(history.Items.Count == before + 3 && history.Items[2] == top &&
                ((Row)history.Items[0]).Index == before + 3, "batched additions retain existing history rows in order");
            var filter = (CheckBox)app.Window.FindName("OnlySplit");
            filter.IsChecked = true;
            filter.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            int issues = history.Items.Count;
            Check(((Row)history.Items[0]).Index == before + 2, "filtered history keeps original indices");
            var undo = (Button)app.Window.FindName("Undo");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(history.Items.Count == issues, "undo hidden row");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(history.Items.Count == issues - 1 && ((Row)history.Items[0]).Index == before + 1, "undo visible row");
            seq.Reset();
            app.Refresh();
            TrialInput(seq, 0, 10, 14, 20);
            app.Refresh();
            Check(history.Items.Count == 1 && ((Row)history.Items[0]).Index == 1, "filtered history restarts after reset");
        }

        static void TestStatistics()
        {
            foreach (Operation kind in Enum.GetValues(typeof(Operation)))
            {
                var m = new Measurement(kind, 500);
                for (int i = 0; i < 240; i++)
                {
                    double gap = (i * 37 % 101) + (i % 2 == 0 ? 0 : 0.875);
                    double up = i % 7 == 0 ? 501 : 20;
                    m.Input(0, true, Mouse, true, 0.1);
                    m.Input(up, false, Mouse, true, 0.4);
                    if (i % 6 != 0)
                    {
                        m.Input(up + gap, true, Mouse, true, 0.5);
                        m.Input(up + gap + 10, false, Mouse, true, i % 3 == 0 ? 0.6 : 0.9);
                    }
                    if (i % 5 == 1)
                    {
                        m.Input(up + gap + 50, true, Mouse, true, 0.5);
                        m.Input(up + gap + 60, false, Mouse, true, 0.9);
                    }
                    m.FinishIfQuiet(1500);
                    if (i % 11 == 0 && m.Stats.Count != m.Trials.Count) throw new Exception("partial stats");
                }
                CheckStats(m, "incremental");
                m.Undo();
                m.Undo();
                TrialInput(m, 0, 10, 10, 20);
                CheckStats(m, "undo and append");
                m.Reset();
                CheckStats(m, "reset");
            }
        }

        static void CheckStats(Measurement m, string step)
        {
            var s = m.Stats;
            var trials = m.Trials;
            var splits = trials.Where(t => t.Split).Select(t => t.MaxGap).OrderBy(x => x).ToArray();
            var gaps = m.Kind == Operation.Double ?
                trials.Where(t => !t.Issue).Select(t => t.Gaps[0]).ToArray() : splits;
            double p95 = splits.Length == 0 ? 100 : splits[(int)Math.Ceiling(splits.Length * 0.95) - 1];
            int? candidate = m.Kind == Operation.Double || p95 >= 100 ? (int?)null : (int)p95 + 1;
            Check(s.Count == trials.Count && s.Splits == splits.Length && s.Good == trials.Count(t => !t.Issue) &&
                s.Extra == trials.Sum(t => t.Extra) && s.Misses == trials.Count(t => t.Miss) &&
                s.Short == trials.Count(t => t.Short) && s.Late == trials.Count(t => t.Late) &&
                s.Pairs == trials.Count(t => t.DoubleInterval.HasValue) && s.IntervalSum == trials.Sum(t => t.DoubleInterval ?? 0) &&
                s.Longest == gaps.DefaultIfEmpty(0).Max() && s.ShortestGap == gaps.DefaultIfEmpty(double.PositiveInfinity).Min() &&
                m.Candidate() == candidate && Enumerable.Range(1, 100).All(n => s.Below(n) == gaps.Count(g => g < n)),
                m.Kind + " " + step + " matches full calculation at all 100 thresholds");
        }

        static void PumpDispatcher(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var end = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            end.Tick += (s, e) => { end.Stop(); frame.Continue = false; };
            end.Start();
            Dispatcher.PushFrame(frame);
        }

        static void TestInputUpdates()
        {
            var app = new App();
            var point = new Point(10, 10);
            var visual = (FrameworkElement)app.Window.Content;
            visual.Measure(new Size(950, 705));
            visual.Arrange(new Rect(0, 0, 950, 705));
            app.Record(0, Mouse, true, false, point);
            PumpDispatcher(100);
            Check(app.Data.Down && ((TextBlock)app.Window.FindName("Prompt")).Text == "押下中",
                "held button displayed before release");
            app.Record(100, Mouse, false, true, point);
            app.Record(100.125, Mouse, true, false, point);
            app.Record(100.25, Mouse, false, true, point);
            PumpDispatcher(550);
            Check(!app.Data.Active && app.Data.Trials.Count == 1 && app.Data.Trials[0].MaxGap == 0.125 &&
                ((ListBox)app.Window.FindName("History")).Items.Count == 1, "release restarts updates and preserves fast re-press");

            // Deliver an entire burst without letting the dispatcher render a frame.
            const int transitions = 10000;
            for (int i = 0; i < transitions; i++)
                app.Record(1000 + i * 0.125, Mouse, i % 2 == 0, i % 2 != 0, point);
            app.Record(1000 + (transitions - 1) * 0.125 + 400, Mouse, true, false, point);
            var burst = app.Data.Trials[1];
            Check(app.Data.Down && burst.Times.Length == transitions && app.Data.Discarded == 0 &&
                app.Data.UnmatchedUps == 0, "10000 transitions before a UI update, next press at quiet boundary");
            for (int i = 0; i < transitions; i++)
                if (burst.Times[i] != 1000 + i * 0.125) throw new Exception("burst timestamp " + i);
            ((RadioButton)app.Window.FindName("Double")).IsChecked = true;
            Check(!app.Data.Active && app.Data.Trials.Count == 0, "switching operation cancels pending display update");
            ((RadioButton)app.Window.FindName("Drag")).IsChecked = true;
            app.Record(0, Mouse, true, false, point);
            PumpDispatcher(100);
            Check(app.Data.Down && ((TextBlock)app.Window.FindName("Prompt")).Text == "ドラッグ中", "stationary drag stays held");
            double width = ((Border)app.Window.FindName("Pad")).ActualWidth;
            app.Record(100, Mouse, false, true, point);
            app.Record(100.125, Mouse, true, false, point);
            app.Record(110, Mouse, false, true, new Point(width * 0.9, 10));
            PumpDispatcher(150);
            Check(app.Data.Trials.Count == 1 && app.Data.Trials[0].Reached && app.Data.Trials[0].MaxGap == 0.125,
                "drag release and rapid re-press retain timing and goal without move messages");
            app.Window.Close();
        }

        static void Render(App app, int width, int height, string name)
        {
            var visual = (FrameworkElement)app.Window.Content;
            var size = new Size(width, height);
            visual.Measure(size);
            visual.Arrange(new Rect(size));
            visual.UpdateLayout();
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using (var file = File.Create("test-output/" + name + ".png")) encoder.Save(file);
        }
    }
}
