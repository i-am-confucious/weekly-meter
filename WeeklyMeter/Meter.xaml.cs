using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WeeklyMeter;

public partial class Meter : Window
{
    private readonly CancellationTokenSource exit = new();
    private readonly CodexClient client = new();
    private readonly ResetTracker resets = new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WeeklyMeter"));
    private Celebration? celebration;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Snapshot? last;
    private Pace? pace;
    private string? problem;
    private Point? pressed;
    private bool scanning;
    private bool checkingSky;
    private SkydiveStatus? sky;
    private int? codexCount;
    private long skyReadAt;
    private string usageTip = "";
    private long closedAt = -1000;
    private long lastRequest = -10000;
    private Task? background;

    public Meter()
    {
        InitializeComponent();
        Flyout.CustomPopupPlacementCallback = (size, target, _) =>
        [
            new(new Point(target.Width - size.Width + 9, target.Height - 3), PopupPrimaryAxis.Horizontal),
            new(new Point(target.Width - size.Width + 9, -size.Height + 3), PopupPrimaryAxis.Horizontal),
            new(new Point(-9, target.Height - 3), PopupPrimaryAxis.Horizontal),
            new(new Point(-9, -size.Height + 3), PopupPrimaryAxis.Horizontal)
        ];
        Loaded += (_, _) =>
        {
            Desktop.Place(this, true);
            Paint();
            CheckSkydive();
            client.Changed += (s, p, error) => Dispatcher.InvokeAsync(() => Apply(s, p, error));
            background = Task.Run(() => client.Monitor(exit.Token));
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            SystemEvents.PowerModeChanged += PowerChanged;
            timer.Tick += Tick;
            timer.Start();
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            celebration?.Close();
            SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            exit.Cancel();
            try { background?.Wait(1600); } catch (AggregateException) { }
        };
    }

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatcher.InvokeAsync(() => { ShowSkydive(SkydiveStatus.Unknown); CheckSkydive(); Paint(); client.Refresh(); });
    }
    private void DisplayChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() => Desktop.Place(this, true));

    internal void Reveal()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Desktop.Place(this, true);
        Activate();
        Flyout.IsOpen = true;
    }

    private void Pressed(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        pressed = e.GetPosition(this);
        Chip.CaptureMouse();
    }

    private void Moved(object sender, MouseEventArgs e)
    {
        if (pressed is not Point start || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        pressed = null;
        Chip.ReleaseMouseCapture();
        Flyout.IsOpen = false;
        try { DragMove(); } catch (InvalidOperationException) { }
        Desktop.Place(this, false);
    }

    private void Released(object sender, MouseButtonEventArgs e)
    {
        if (pressed == null) return;
        pressed = null;
        Chip.ReleaseMouseCapture();
        TogglePanel();
    }
    private void RightClick(object sender, MouseButtonEventArgs e) => TogglePanel();
    private void TogglePanel()
    {
        if (Environment.TickCount64 - closedAt < 250) return;
        Flyout.IsOpen = !Flyout.IsOpen;
    }
    private void PanelOpened(object? sender, EventArgs e)
    {
        Launch.IsChecked = Desktop.AutoStart;
        ToolTipService.SetIsEnabled(Chip, false);
        Paint();
        CheckSkydive();
        UpdateActivity();
        if (last == null || (DateTimeOffset.UtcNow - last.At).TotalSeconds >= 4) RequestUsage();
    }
    private void PanelClosed(object? sender, EventArgs e)
    {
        closedAt = Environment.TickCount64;
        ToolTipService.SetIsEnabled(Chip, true);
        Rows.Children.Clear();
        codexCount = null;
        Count.Text = "–";
        ActivityMessage.Text = "Checking activity…";
        ActivityMessage.Visibility = Visibility.Visible;
        ActivityScroll.Visibility = Visibility.Collapsed;
    }
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Flyout.IsOpen = false;
        else if (e.Key == Key.F5) RequestUsage();
    }
    private void CollapsePanel(object sender, RoutedEventArgs e) => Flyout.IsOpen = false;
    private void ExitApp(object sender, RoutedEventArgs e) => Close();
    private void ToggleStartup(object sender, RoutedEventArgs e)
    {
        try { Desktop.AutoStart = Launch.IsChecked == true; }
        catch
        {
            Launch.IsChecked = Desktop.AutoStart;
            MessageBox.Show(this, "Windows could not change the startup setting.", "Weekly Meter",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private void RefreshNow(object sender, RoutedEventArgs e)
    {
        RequestUsage();
        CheckSkydive();
        UpdateActivity();
    }
    private void RequestUsage()
    {
        if (Environment.TickCount64 - lastRequest < 2500) return;
        lastRequest = Environment.TickCount64;
        RefreshButton.IsEnabled = false;
        RefreshButton.ToolTip = "Refreshing…";
        client.Refresh();
    }
    private void Tick(object? sender, EventArgs e)
    {
        TryCelebrate();
        if (Environment.TickCount64 - lastRequest > 2500) RefreshButton.IsEnabled = true;
        if (last != null && (last.ResetsAt <= DateTimeOffset.UtcNow || DateTimeOffset.UtcNow - last.At > TimeSpan.FromSeconds(65)))
        {
            if (problem == null) { problem = "Waiting for a fresh reading"; Paint(); }
        }
        if (Flyout.IsOpen || Environment.TickCount64 - skyReadAt >= 3500) CheckSkydive();
        if (Flyout.IsOpen) UpdateActivity();
    }

    internal void Apply(Snapshot? next, Pace? rate, string? issue)
    {
        if (exit.IsCancellationRequested) return;
        var oldAccount = last?.Account;
        if (next != null || issue is "No weekly limit reported" or "Sign in to Codex" or "Updating after reset")
        {
            last = next;
            pace = rate;
        }
        problem = issue;
        Paint();
        if (IsLoaded)
        {
            if (next != null) resets.Observe(next);
            else if (issue is "Sign in to Codex" or "No weekly limit reported") resets.Pause();
            TryCelebrate();
        }
        if (Flyout.IsOpen && oldAccount != last?.Account)
        {
            Rows.Children.Clear();
            UpdateActivity();
        }
    }

    private void TryCelebrate()
    {
        if (!resets.Pending || celebration != null || !IsVisible || exit.IsCancellationRequested) return;
        resets.TryDeliver(Presence.IsActive(), () => ShowCelebration(false));
    }

    private void PreviewReset(object sender, RoutedEventArgs e)
    {
        Flyout.IsOpen = false;
        ShowCelebration(true);
    }

    private bool ShowCelebration(bool preview)
    {
        if (celebration != null || exit.IsCancellationRequested) return false;
        try
        {
            var effect = new Celebration(this, preview, last?.Left);
            effect.Closed += (_, _) => celebration = null;
            celebration = effect;
            effect.Show();
            return true;
        }
        catch
        {
            celebration = null;
            return false;
        }
    }

    private static Brush ColorBrush(string rgb) => (SolidColorBrush)new BrushConverter().ConvertFromString(rgb)!;

    private void Paint()
    {
        var now = DateTimeOffset.UtcNow;
        bool expired = last?.ResetsAt <= now;
        var valid = expired ? null : last;
        bool stale = valid != null && (problem != null || now - valid.At > TimeSpan.FromSeconds(65));
        var left = valid?.Left;
        string percent = left is double pct ? $"{pct:0.#}%" : "—";
        var color = left switch
        {
            null => (Brush)FindResource("Mild"),
            _ when stale => ColorBrush("#F0BC70"),
            <= 5 => ColorBrush("#FF8686"),
            <= 15 => ColorBrush("#FAC472"),
            _ => (Brush)FindResource("Accent")
        };
        Gauge.Stroke = Fill.Background = UntilEmpty.Foreground = color;
        Gauge.Data = Arc(left ?? 0);
        Fill.Width = 292 * (left ?? 0) / 100;
        Percent.Text = percent;
        LeftLabel.Text = stale ? "last" : "left";
        LeftLabel.Visibility = valid == null ? Visibility.Collapsed : Visibility.Visible;
        PanelLeft.Text = valid == null ? "—" : $"{percent} {(stale ? "last seen" : "left")}";
        string reset = valid?.ResetsAt is DateTimeOffset when
            ? $"Resets {when.ToLocalTime():ddd, MMM d} at {when.ToLocalTime():t}" : "Reset time unavailable";
        ResetText.Text = reset;
        ResetText.Visibility = valid == null ? Visibility.Collapsed : Visibility.Visible;
        string detail;
        Estimate.Foreground = (Brush)FindResource("Strong");
        Clock.Visibility = Visibility.Collapsed;
        if (valid == null)
        {
            Estimate.Text = problem == null || expired ? "Checking" : problem == "Sign in to Codex" ? "Sign in" : "Unavailable";
            UntilEmpty.Text = expired ? "Refreshing" : problem ?? "Checking usage";
            RateText.Text = problem == "Sign in to Codex" ? "Sign in with your ChatGPT account, then refresh."
                : problem == "No weekly limit reported" ? "Codex did not report a seven-day window."
                : "Waiting for an account reading…";
            detail = UntilEmpty.Text;
        }
        else if (stale)
        {
            Estimate.Text = "Offline";
            UntilEmpty.Text = "Last reading";
            RateText.Text = $"Update failed. Last checked {valid.At.ToLocalTime():g}. Retrying…";
            detail = RateText.Text;
        }
        else if (left == 0)
        {
            Estimate.Text = "Empty";
            UntilEmpty.Text = "Limit reached";
            RateText.Text = "No weekly allowance remaining.";
            detail = RateText.Text;
        }
        else if (pace?.Remaining is TimeSpan remaining)
        {
            string duration = Pace.Duration(remaining);
            bool resetFirst = valid.ResetsAt is DateTimeOffset due && due <= valid.At + remaining;
            Estimate.Text = "≈" + duration;
            if (pace.Early) Estimate.Foreground = ColorBrush("#F2C881");
            Clock.Visibility = Visibility.Visible;
            UntilEmpty.Text = resetFirst ? $"≈{duration} of usage" : $"≈{duration} until empty";
            string hourly = pace.PerHour < .01 ? "<0.01%/h" : $"{pace.PerHour:0.##}%/h";
            string basis = pace.Source switch
            {
                PaceSource.WeekAverage => $"Week average · {hourly}",
                PaceSource.Blended => $"Early estimate · {hourly}\nBased on the last {Pace.Duration(pace.Span)} and this week’s average.",
                _ => $"{(pace.Early ? "Early estimate · " : "")}{hourly} over {Pace.Duration(pace.Span)}"
            };
            if (pace.Source == PaceSource.WeekAverage && pace.Early)
                basis = $"Early estimate · {hourly} this week";
            RateText.Text = basis + (resetFirst ? "\nYour weekly allowance resets first." : "");
            detail = $"{UntilEmpty.Text}\n{RateText.Text}";
        }
        else
        {
            bool full = left == 100;
            Estimate.Text = full ? "Full" : "Measuring";
            UntilEmpty.Text = full ? "No usage yet" : "Waiting for usage";
            RateText.Text = full ? "Time remaining appears as soon as usage registers."
                : "Waiting for a percentage change or a valid weekly reset time.";
            detail = RateText.Text;
        }
        string checkedAt = valid == null ? "" : $"\nChecked {valid.At.ToLocalTime():T}";
        usageTip = $"Codex weekly   ·   {PanelLeft.Text}\n{detail}" + (valid != null ? $"\n{reset}" : "");
        UpdateTip();
        RefreshButton.ToolTip = "Refresh usage" + checkedAt;
        Title = $"Weekly Meter  ·  {PanelLeft.Text}  ·  {Estimate.Text}";
        System.Windows.Automation.AutomationProperties.SetName(Chip, Title);
    }

    private void UpdateTip()
    {
        string activity = sky == null ? "" : sky.Running == true
            ? $"\nSkydive   ·   {sky.Caption}   ·   {sky.Status}" : $"\nSkydive   ·   {sky.Status}";
        Chip.ToolTip = usageTip + activity + "\n\nClick for activity   ·   Drag to move";
    }

    // Read the OS signal independently of account/network and chat-list errors.
    private async void CheckSkydive()
    {
        if (checkingSky)
        {
            if (Environment.TickCount64 - skyReadAt > 10000 && sky != SkydiveStatus.Unknown)
                ShowSkydive(SkydiveStatus.Unknown);
            return;
        }
        checkingSky = true;
        skyReadAt = Environment.TickCount64;
        try
        {
            var status = await Task.Run(Skydive.Read);
            if (!exit.IsCancellationRequested && (sky != status || SkyCaption.Text != status.Caption))
                ShowSkydive(status);
        }
        finally { checkingSky = false; }
    }

    internal void ShowSkydive(SkydiveStatus status)
    {
        sky = status;
        SkyCaption.Text = status.Caption;
        SkyState.Text = status.Status;
        SkyRow.ToolTip = status.Explanation;
        SkyDot.Fill = status.Listening ? ColorBrush("#FFCA78") :
            (Brush)FindResource(status.Running == true ? "Accent" : "Mild");
        SkyBadge.Background = ColorBrush(status.Listening ? "#413427" : "#2B323C");
        SkyState.Foreground = status.Listening ? SkyDot.Fill : (Brush)FindResource("Secondary");
        SkyMic.Visibility = MicAlert.Visibility = status.Listening ? Visibility.Visible : Visibility.Collapsed;
        Terminal.Visibility = status.Listening ? Visibility.Collapsed : Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetName(SkyRow,
            $"Skydive, {status.Caption}, {status.Status}");
        UpdateCount();
        UpdateTip();
    }

    private void UpdateCount() => Count.Text = codexCount is int n && sky?.Running is bool running
        ? (n + (running ? 1 : 0)).ToString() : "–";

    private async void UpdateActivity()
    {
        if (scanning || !Flyout.IsOpen) return;
        string? account = last?.Account;
        if (last == null)
        {
            ShowTurns([], problem == null ? "Checking activity…" : "Waiting for an account reading.");
            return;
        }
        if (string.IsNullOrWhiteSpace(account))
        {
            ShowTurns([], "Chat activity hidden until Codex identifies the account.");
            return;
        }
        scanning = true;
        try
        {
            var turns = await Task.Run(() => Activity.Read(CodexClient.Home, account));
            if (Flyout.IsOpen && last?.Account == account) ShowTurns(turns);
        }
        catch
        {
            if (Flyout.IsOpen) ShowTurns([], "Local activity is unavailable. Retrying…");
        }
        finally { scanning = false; }
    }

    internal void ShowTurns(IReadOnlyList<LocalTurn> turns, string? failure = null)
    {
        ActivityMessage.Text = failure ?? "No active Codex chats or agents detected.";
        codexCount = failure == null ? turns.Count : null;
        UpdateCount();
        ActivityMessage.Visibility = turns.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ActivityScroll.Visibility = turns.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var now = DateTimeOffset.UtcNow;
        var previous = ActivityScroll.VerticalOffset;
        Rows.Children.Clear();
        foreach (var turn in turns.OrderBy(t => t.Started).ThenBy(t => t.Id))
        {
            var age = now - (turn.Reported ?? turn.Updated);
            bool quiet = age.TotalSeconds > 90;
            string time = turn.Reported == null ? (quiet ? "Quiet" : "Open") : age.TotalSeconds < 3 ? "AI now" :
                age.TotalMinutes < 1 ? $"AI {(int)age.TotalSeconds}s ago" : $"AI {(int)age.TotalMinutes}m ago";
            string model = turn.Model.Replace("gpt-", "GPT-").Replace("-astra", " Astra");
            string meta = turn.Kind + (model.Length > 0 ? "  ·  " + model : "");
            string hint = turn.Title + (string.IsNullOrWhiteSpace(turn.ParentTitle) ? "" : $"\nFrom {turn.ParentTitle}")
                + $"\nStarted {turn.Started.ToLocalTime():g}\nLast activity {turn.Updated.ToLocalTime():T}"
                + (turn.Reported is DateTimeOffset at ? $"\nLast token report {at.ToLocalTime():T}" : "\nNo recent token report found.");
            var line = new Grid { Margin = new Thickness(0, 9, 0, 2), ToolTip = hint, Background = Brushes.Transparent };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bullet = new System.Windows.Shapes.Ellipse
            {
                Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, 6, 0, 0),
                Fill = (Brush)FindResource(quiet || turn.Reported == null ? "Mild" : "Accent")
            };
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = turn.Title, FontSize = 13, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = meta, FontSize = 12, Foreground = (Brush)FindResource("Mild"),
                Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var label = new TextBlock { Text = time, FontSize = 11.5, Foreground = (Brush)FindResource("Mild"),
                Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(info, 1);
            Grid.SetColumn(label, 2);
            line.Children.Add(bullet);
            line.Children.Add(info);
            line.Children.Add(label);
            Rows.Children.Add(line);
        }
        if (previous > 0) ActivityScroll.ScrollToVerticalOffset(previous);
    }

    private static Geometry Arc(double value)
    {
        if (value <= 0) return Geometry.Empty;
        if (value >= 100) return new EllipseGeometry(new Point(13, 13), 10.5, 10.5);
        double angle = Math.PI * 2 * value / 100;
        var end = new Point(13 + 10.5 * Math.Sin(angle), 13 - 10.5 * Math.Cos(angle));
        var arc = new StreamGeometry();
        using var path = arc.Open();
        path.BeginFigure(new Point(13, 2.5), false, false);
        path.ArcTo(end, new Size(10.5, 10.5), 0, value > 50, SweepDirection.Clockwise, true, false);
        return arc;
    }
}
