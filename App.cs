using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyVersion("0.5.0.0")]
[assembly: AssemblyInformationalVersion("0.5.0")]

namespace ChatteringCheck
{
    sealed class Row
    {
        public int Index { get; private set; }
        public int Count { get; private set; }
        public string Result { get; private set; }
        public string Color { get; private set; }
        public string Gaps { get; private set; }
        public string Holds { get; private set; }
        public string Detail { get; private set; }
        public Row(int index, Trial t)
        {
            Index = index;
            Count = t.Count;
            Result = t.Kind == Operation.Drag ? (t.Miss ? (t.Split ? "分割・未達" : "未到達") : t.Split ? "分割" : "完走") :
                t.Kind == Operation.Double ? (t.Short ? "1 回のみ" : t.Split ? "過剰" : t.Late ? "時間超過" : "時間内") :
                t.Split ? "疑い" : "単発";
            Color = t.Issue ? "#BC481B" : "#137565";
            Gaps = t.Gaps.Length > 0 ? string.Join("  /  ", t.Gaps.Select(Measurement.Ms)) : "—";
            Holds = string.Join("  /  ", Enumerable.Range(0, t.Count)
                .Select(i => Measurement.Ms(t.Times[2*i+1] - t.Times[2*i])));
            Detail = "押下時間 (ms)   " + Holds + "\n再押下間隔 (ms)   " + Gaps;
            if (t.Kind == Operation.Drag) Holds = Measurement.Ms(t.Duration);
            if (t.Kind == Operation.Double) Holds = t.DoubleInterval.HasValue ? Measurement.Ms(t.DoubleInterval.Value) : "—";
        }
    }

    sealed class App
    {
        public readonly Window Window;
        readonly Measurement[,] sessions = new Measurement[2, 3];
        Operation operation;
        bool DoubleMode { get { return operation == Operation.Double; } }
        bool DragMode { get { return operation == Operation.Drag; } }
        Measurement Raw { get { return sessions[0, (int)operation]; } }
        TrialStats RawPairs { get { return sessions[0, (int)Operation.Double].Stats; } }
        bool verifying;
        public Measurement Data { get { return sessions[verifying ? 1 : 0, (int)operation]; } }
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        readonly DispatcherTimer warningTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        readonly Border pad;
        readonly TranslateTransform markerOffset = new TranslateTransform();
        readonly ScaleTransform progressScale = new ScaleTransform(0, 1);
        readonly ComboBox mode;
        readonly Slider delay;
        readonly CheckBox onlySplit;
        readonly ListBox history;
        readonly ObservableCollection<Row> rows = new ObservableCollection<Row>();
        Measurement historySource;
        int historyCount;
        bool historyIssuesOnly;
        readonly RawMouse mouse;
        static readonly Brush Ready = MakeBrush("#1459C8"), Pressed = MakeBrush("#087568"), Waiting = MakeBrush("#304969");
        int threshold { get { return (int)delay.Value; } }
        double Now { get { return clock.Elapsed.TotalMilliseconds; } }
        bool failed, warningPending, checkingWarning, cancelerRunning;
        string displayedWarning;
        T Find<T>(string name) where T : class { return (T)Window.FindName(name); }
        TextBlock Label(string name) { return Find<TextBlock>(name); }
        Button Btn(string name) { return Find<Button>(name); }
        static Brush MakeBrush(string color)
        {
            var brush = (Brush)new BrushConverter().ConvertFromString(color);
            brush.Freeze();
            return brush;
        }

        [STAThread]
        public static void Main()
        {
            var application = new Application();
            var app = new App();
            application.Run(app.Window);
        }

        public App()
        {
            int limit = System.Windows.Forms.SystemInformation.DoubleClickTime;
            for (int source = 0; source < 2; source++)
                foreach (Operation kind in Enum.GetValues(typeof(Operation)))
                    sessions[source, (int)kind] = new Measurement(kind, limit);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Window = (Window)XamlReader.Load(stream);
            Window.Title += "  v" + Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            Window.MaxHeight = Math.Max(Window.MinHeight, SystemParameters.WorkArea.Height);
            pad = Find<Border>("Pad");
            Find<FrameworkElement>("Marker").RenderTransform = markerOffset;
            Find<Border>("Progress").RenderTransform = progressScale;
            delay = Find<Slider>("Delay");
            history = Find<ListBox>("History");
            history.ItemsSource = rows;
            onlySplit = Find<CheckBox>("OnlySplit");
            onlySplit.Click += (s, e) => UpdateHistory();
            delay.ValueChanged += (s, e) => Compare();
            Btn("Undo").Click += (s, e) => Undo();
            Window.PreviewKeyDown += (s, e) => {
                if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && !e.IsRepeat)
                {
                    Undo();
                    e.Handled = true;
                }
            };
            Btn("Clear").Click += (s, e) => {
                if (MessageBox.Show(Window, "現在のモードの測定履歴を消去しますか？", "測定のリセット",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                {
                    Data.Reset();
                    Refresh();
                    UpdatePad();
                }
            };
            Btn("Save").Click += (s, e) => Save();
            foreach (Operation kind in Enum.GetValues(typeof(Operation)))
            {
                Find<RadioButton>(kind.ToString()).Checked += (s, e) => {
                    Data.Cancel();
                    operation = kind;
                    onlySplit.IsChecked = false;
                    ShowOperation();
                    Refresh();
                    UpdatePad();
                };
            }
            pad.SizeChanged += (s, e) => PositionMarker();
            mode = Find<ComboBox>("SourceMode");
            mode.SelectionChanged += (s, e) => {
                Data.Cancel();
                verifying = mode.SelectedIndex == 1;
                Find<StackPanel>("Simulate").Visibility = verifying ? Visibility.Collapsed : Visibility.Visible;
                Find<StackPanel>("Verify").Visibility = verifying ? Visibility.Visible : Visibility.Collapsed;
                CheckCanceler();
                Refresh();
                UpdatePad();
            };
            Window.PreviewMouseDown += DeliveredClick;
            Window.PreviewMouseUp += DeliveredClick;
            mouse = new RawMouse(Receive, () => !verifying || InputObserved != null);
            Window.SourceInitialized += (s, e) => {
                failed = !mouse.Start(Window);
                UpdatePad();
            };
            warningTimer.Tick += (s, e) => CheckCanceler();
            Window.Activated += (s, e) => {
                CheckCanceler();
                warningTimer.Start();
            };
            Window.Deactivated += (s, e) => {
                warningTimer.Stop();
                if (pad.IsMouseCaptured) pad.ReleaseMouseCapture();
                if (!Data.Active) return;
                Data.Cancel();
                Refresh();
                UpdatePad();
            };
            Window.Closed += (s, e) => {
                timer.Stop();
                warningTimer.Stop();
            };
            timer.Tick += Tick;
            ShowOperation();
            Refresh();
        }

        // Timestamp receipt immediately, and keep layout and statistics out of the input hook.
        internal event Action<double, bool, bool, bool, IntPtr> InputObserved;
        bool historyDirty, padDirty;
        void Receive(IntPtr device, bool down, bool up, Point screen)
        {
            var now = Now;
            if (!Window.IsActive || !pad.IsVisible || mode.IsDropDownOpen) return;
            Point p = pad.PointFromScreen(screen);
            if (InputObserved != null && new Rect(pad.RenderSize).Contains(p)) InputObserved(now, true, down, up, device);
            if (verifying) return;
            Record(now, device, down, up, p);
        }

        void DeliveredClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || (!verifying && InputObserved == null)) return;
            bool down = e.RoutedEvent == Mouse.PreviewMouseDownEvent;
            double now = Now;
            Point p = e.GetPosition(pad);
            if (InputObserved != null && new Rect(pad.RenderSize).Contains(p)) InputObserved(now, false, down, !down, IntPtr.Zero);
            if (!verifying) return;
            Record(now, IntPtr.Zero, down, !down, p);
            if (down && Data.Down) pad.CaptureMouse();
            if (!down && pad.IsMouseCaptured) pad.ReleaseMouseCapture();
        }

        internal void Record(double now, IntPtr device, bool down, bool up, Point point)
        {
            bool inside = new Rect(pad.RenderSize).Contains(point);
            double x = point.X / Math.Max(1, pad.ActualWidth);
            if (!Data.Active && !inside) return;
            int count = Data.Trials.Count;
            int lost = Data.Discarded + Data.UnmatchedUps;
            Data.Report(now, down, up, device, inside, x);
            historyDirty |= count != Data.Trials.Count || lost != Data.Discarded + Data.UnmatchedUps;
            if (!Data.Active && !historyDirty) return;
            padDirty = true;
            if (!timer.IsEnabled) timer.Start();
        }

        void Tick(object sender, EventArgs e)
        {
            bool finished = Data.FinishIfQuiet(Now);
            if (finished || historyDirty) Refresh();
            if (finished || padDirty) UpdatePad();
            else UpdateAnimation();
            if (Data.Down) timer.Stop();
        }

        // Only schedule a visual update. Button transitions always go through Record.
        void DragMoved(object sender, MouseEventArgs e)
        {
            if (Data.Down && !timer.IsEnabled) timer.Start();
        }

        static bool IsCancelerRunning()
        {
            var processes = Process.GetProcessesByName("ChatteringCanceler");
            foreach (var process in processes) process.Dispose();
            return processes.Length > 0;
        }

        void CheckCanceler()
        {
            if (!Window.IsActive || checkingWarning) return;
            warningPending = Data.Active;
            if (warningPending) return;
            checkingWarning = true;
            var dispatcher = Window.Dispatcher;
            ThreadPool.QueueUserWorkItem(delegate {
                // Only process enumeration runs off the UI thread. On failure
                // keep the last known status until the next check.
                bool? running = null;
                try { running = IsCancelerRunning(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
                    checkingWarning = false;
                    if (running.HasValue) cancelerRunning = running.Value;
                    if (Window.IsActive && !Data.Active) UpdateWarning();
                }));
            });
        }

        void UpdateWarning()
        {
            string warning = "";
            if (verifying && !cancelerRunning)
                warning = "ChatteringCanceler の起動を確認できません。補正の効果を見るときは起動してください。";
            if (!verifying && cancelerRunning)
                warning = "ChatteringCanceler が起動中です。補正の影響を避けるため、測定中は一時終了し、測定後に再起動してください。";
            if (!verifying && failed)
                warning = "マウスの Raw Input を登録できませんでした。アプリ入力モードは利用できます。";
            if (displayedWarning == warning) return;
            displayedWarning = warning;
            Label("WarningText").Text = warning;
            Find<Border>("Warning").Visibility = warning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void PositionMarker()
        {
            if (!DragMode) return;
            double x = Data.Active ? Mouse.GetPosition(pad).X : pad.ActualWidth * 0.1;
            markerOffset.X = Math.Round(Math.Max(0, Math.Min(x - 9, pad.ActualWidth - 18)));
        }

        void UpdateAnimation()
        {
            PositionMarker();
            progressScale.ScaleX = Data.Active && !Data.Down ?
                Math.Max(0, Math.Min(1, Data.SinceLast(Now) / Data.QuietMs)) : 0;
        }

        void UpdatePad()
        {
            padDirty = false;
            if (!Data.Active)
            {
                timer.Stop();
                UpdateWarning();
                if (warningPending) CheckCanceler();
            }
            UpdateAnimation();
            if (failed && !verifying)
            {
                Label("Prompt").Text = "測定できません";
                Label("Instruction").Text = "";
                pad.Background = Waiting;
            }
            else if (!Data.Active)
            {
                pad.Background = Ready;
                Label("Prompt").Text = DragMode ? "左から右へ" : DoubleMode ? "ここをダブルクリック" :
                    Data.Trials.Count == 0 ? "ここを左クリック" : "次のクリックをどうぞ";
                Label("Instruction").Text = DragMode ? "「開始」で押し、ゴールで離す" :
                    DoubleMode ? "普段の速さで 2 回。青色に戻ったら次の組へ" :
                    Data.Trials.Count >= 50 ? "50 回に到達しました。続けて測定できます" :
                    "約 1 秒おきに 1 回ずつ。まずは 50 回が目安です";
            }
            else
            {
                pad.Background = Data.Down ? Pressed : Waiting;
                bool awaitingSecond = DoubleMode && Data.Presses == 1;
                Label("Prompt").Text = Data.Down ? (DragMode ? "ドラッグ中" : "押下中") : awaitingSecond ? "もう 1 回クリック" : "判定中…";
                Label("Instruction").Text = DragMode ? "再押下 " + (Data.Presses - 1) + " 回" :
                    awaitingSecond ? "いつもの速さで 2 回目を押してください" :
                    "押下を " + Data.Presses + " 回検出  ·  青色に戻るまでお待ちください";
            }
        }

        void Undo()
        {
            if (Data.Active || Data.Trials.Count == 0) return;
            Data.Undo();
            Refresh();
            UpdatePad();
        }

        void Compare()
        {
            int limit = threshold;
            Label("Threshold").Text = limit + " ms";
            var pairs = RawPairs;
            int merged = pairs.Below(limit);
            if (DoubleMode)
            {
                Label("Coverage").Text = pairs.Good == 0 ? "時間内の 2 回押しを測定してください" :
                    "時間内 " + pairs.Good + " 組のうち " + merged + " 組が設定値未満";
                Label("ComparisonNote").Text = "離してから再び押すまでが設定値未満だと、意図した 2 回目も消える可能性があります。";
                return;
            }
            var stats = Data.Stats;
            Label("ComparisonNote").Text = pairs.Good == 0 ?
                "1 操作内の再押下間隔がすべて設定値未満なら対象とする概算です。" :
                "ダブルクリックの " + merged + " / " + pairs.Good + " 組も設定値未満です。";
            Label("Coverage").Text = stats.Splits == 0 ? "比較できる再押下はまだありません" :
                "疑い " + stats.Splits + " 回のうち " + stats.Below(limit) + " 回が設定値の範囲内";
        }

        static string Rate(int count, int total)
        {
            return total == 0 ? "—" : (100.0 * count / total).ToString("0.0") + " %";
        }

        void ShowOperation()
        {
            Window.PreviewMouseMove -= DragMoved;
            Window.MouseLeave -= DragMoved;
            if (DragMode)
            {
                Window.PreviewMouseMove += DragMoved;
                Window.MouseLeave += DragMoved;
            }
            Find<Grid>("DragTrack").Visibility = Find<Viewbox>("Arrow").Visibility = DragMode ? Visibility.Visible : Visibility.Collapsed;
            Find<Canvas>("MouseIcon").Visibility = DragMode ? Visibility.Collapsed : Visibility.Visible;
            Label("Prompt").FontSize = DragMode ? 20 : 23;
            Label("Instruction").FontSize = DragMode ? 13 : 14;
            Label("TimeHeader").Text = DoubleMode ? "押し始めの間隔  (ms)" : DragMode ? "所要時間  (ms)" : "押していた時間  (ms)";
            Label("RateTitle").Text = DoubleMode ? "2 回押し・時間内" : DragMode ? "途中の再押下あり" : "チャタリング疑い";
            Label("ExtraTitle").Text = DoubleMode ? "余分な押下" : DragMode ? "ゴール未到達" : "余分なクリック";
            Label("LongestTitle").Text = DoubleMode ? "平均押下間隔" : "最長の再押下間隔";
            onlySplit.Content = DoubleMode || DragMode ? "要確認のみ" : "疑いのみ";
            Label("Footer").Text = DoubleMode ?
                "2 回の押し始めが " + Data.DoubleLimit + " ms 以内なら時間内です。位置ずれは判定しません。最後に離して " + Data.QuietMs + " ms 後に確定します。" :
                DragMode ? "左端の帯から右端の帯まで押したまま移動します。400 ms 未満で押し直すと分割、最後に右端以外で離すと未到達です。" :
                "離してから 400 ms 未満の再押下は同じ操作に含めます。意図的な連打は避けてください。";
        }

        public void Refresh()
        {
            historyDirty = false;
            var stats = Data.Stats;
            int total = stats.Count;
            int split = stats.Splits;
            Label("Total").Text = total + " 回";
            Label("Rate").Text = Rate(DoubleMode ? stats.Good : split, total);
            Label("Extra").Text = (DragMode ? stats.Misses : stats.Extra) + " 回";
            Label("Longest").Text = DoubleMode ?
                (stats.Pairs == 0 ? "—" : (stats.IntervalSum / stats.Pairs).ToString("0.0") + " ms") :
                (split == 0 ? "—" : Measurement.Ms(stats.Longest) + " ms");
            Label("Summary").Text = (DoubleMode ? "1 回のみ " + stats.Short + "　時間超過 " +
                stats.Late + "　過剰 " + split : DragMode ?
                "完走 " + stats.Good + " / " + total + " 回　分割 " + split + " 回" :
                "疑い " + split + " / " + total + " 回") +
                (Data.Discarded > 0 ? "   ·   中断 " + Data.Discarded + " 回を除外" : "") +
                (Data.UnmatchedUps > 0 ? "   ·   解放のみ " + Data.UnmatchedUps + " 回を除外" : "");
            var candidate = Data.Candidate();
            Label("AdviceTitle").Text = "設定の目安" + (candidate.HasValue ? "    " + candidate + " ms" +
                (total < 50 || split < 20 ? "（暫定）" : "") : "");
            Label("Advice").Text = split == 0 ?
                (total < 50 ? "再押下を検出すると、間隔から設定の候補を計算します。長押しでも測れます。" :
                "今回の測定では分割がありません。長押し中にも分割がないか試してください。") :
                !candidate.HasValue ? "100 ms 以上の長い間隔が含まれます。連打を避けて再測定してください。" :
                "疑いのある操作の 95 % 以上を範囲に含む最小の整数です。設定後はダブルクリックも試してください。";
            Label("Caution").Text = "値を上げると、ボタンを離したときの反応が遅くなります。";
            if (candidate.HasValue && RawPairs.ShortestGap < candidate.Value)
                Label("Caution").Text = "この目安より短い間隔のダブルクリックがあります。2 回目が消えないか、低い値から試してください。";
            if (DragMode && split == 0)
                Label("Advice").Text = "再押下があると候補を表示します。未到達だけの場合は、途中で入力が切れていないか再確認してください。";
            if (DoubleMode)
            {
                Label("AdviceTitle").Text = "意図した 2 回目を残すには";
                Label("Advice").Text = stats.Good == 0 ? "時間内に 2 回押せた組から、最短の再押下間隔を求めます。" :
                    stats.ShortestGap <= 1 ? "再押下間隔が 1 ms 以下の組があります。2 回とも意図した入力か、もう一度測ってください。" :
                    "離してから次に押すまでの最短は " + Measurement.Ms(stats.ShortestGap) + " ms です。これより短い設定値を試してください。";
                Label("Caution").Text = "平均は押下がちょうど 2 回の組で計算します。過剰な組は各間隔を履歴で確認してください。";
            }
            if (verifying)
            {
                Label("AdviceTitle").Text = DoubleMode ? "調査時の時間内の組" : DragMode ? "調査時の分割" : "調査時のチャタリング疑い";
                int n = Raw.Trials.Count;
                int k = DoubleMode ? Raw.Stats.Good : Raw.Stats.Splits;
                Label("Advice").Text = n == 0 ? "マウス入力モードで測ると、ここに比較用の数値が表示されます。" :
                    k + " / " + n + " 回   (" + (100.0 * k / n).ToString("0.0") + " %)";
                Label("Caution").Text = "履歴は操作別です。設定を変えたら効果確認の履歴をリセットしてください。";
            }
            Compare();
            Btn("Clear").IsEnabled = total > 0 || Data.Discarded > 0 || Data.UnmatchedUps > 0;
            Btn("Save").IsEnabled = Btn("Undo").IsEnabled = total > 0;
            UpdateHistory();
        }

        void UpdateHistory()
        {
            bool issuesOnly = onlySplit.IsChecked == true;
            int total = Data.Trials.Count;
            // A session only appends trials, undoes the newest one, or resets.
            if (historySource != Data || historyIssuesOnly != issuesOnly || total == 0)
            {
                rows.Clear();
                historySource = Data;
                historyIssuesOnly = issuesOnly;
                historyCount = 0;
            }
            while (rows.Count > 0 && rows[0].Index > total) rows.RemoveAt(0);
            int insertAt = 0;
            for (int i = total - 1; i >= historyCount; i--)
                if (!issuesOnly || Data.Trials[i].Issue)
                    rows.Insert(insertAt++, new Row(i+1, Data.Trials[i]));
            historyCount = total;
            if (rows.Count != 0) history.ScrollIntoView(rows[0]);
            Label("Empty").Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Label("Empty").Text = onlySplit.IsChecked == true ? "要確認の操作はありません" : "ここに 1 回ごとの測定結果が表示されます";
        }

        void Save()
        {
            var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv",
                FileName = "ChatteringCheck-" + operation + (verifying ? "-app-" : "-raw-") + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv" };
            if (dialog.ShowDialog(Window) != true) return;
            try { Data.Export(dialog.FileName, verifying ? (int?)null : threshold); }
            catch (Exception error) { MessageBox.Show(Window, error.Message, "CSV を保存できませんでした"); }
        }
    }
}
