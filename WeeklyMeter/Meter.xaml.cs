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
    private readonly ResetTracker resets = new(Preferences.DirectoryPath);
    private Preferences preferences = new();
    private LimitReading? limits;
    private LimitWindow selected = LimitWindow.Weekly;
    private string? connectionIssue;
    private bool Short => selected == LimitWindow.FiveHour;
    private string WindowName => Short ? "5-hour" : "weekly";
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
    private int? badgeTarget;
    private BadgeEffect? badgeEffect;
    private readonly ScaleTransform badgeScale = new();
    private int? ActiveTotal => codexCount + (sky?.Running == true ? 1 : 0);
    private long skyReadAt;
    private string usageTip = "";
    private long closedAt = -1000;
    private long lastRequest = -10000;
    private Task? background;

    public Meter()
    {
        InitializeComponent();
        ActiveBadge.RenderTransform = badgeScale;
        ActiveBadge.RenderTransformOrigin = new Point(.5, .5);
        LocationChanged += (_, _) => badgeEffect?.Close();
        DpiChanged += (_, _) => badgeEffect?.Close();
        UpdateButtonLabel();
        Flyout.CustomPopupPlacementCallback = (size, target, _) =>
        [
            new(new Point(target.Width - size.Width + 9, target.Height - 3), PopupPrimaryAxis.Horizontal),
            new(new Point(target.Width - size.Width + 9, -size.Height + 3), PopupPrimaryAxis.Horizontal),
            new(new Point(-9, target.Height - 3), PopupPrimaryAxis.Horizontal),
            new(new Point(-9, -size.Height + 3), PopupPrimaryAxis.Horizontal)
        ];
        NewsPopup.CustomPopupPlacementCallback = Flyout.CustomPopupPlacementCallback;
        Loaded += (_, _) =>
        {
            preferences = Preferences.Load();
            InitializeSettings();
            AutoUpdate.IsChecked = preferences.AutoUpdate;
            InitializeNews();
            selected = preferences.FiveHours ? LimitWindow.FiveHour : LimitWindow.Weekly;
            UpdateWindows();
            Desktop.Place(this, true);
            Paint();
            CheckSkydive();
            client.Changed += (reading, error) => Dispatcher.InvokeAsync(() => ApplyLimits(reading, error));
            background = Task.Run(() => client.Monitor(exit.Token));
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            SystemEvents.PowerModeChanged += PowerChanged;
            timer.Tick += Tick;
            timer.Start();
            ScheduleUpdate();
        };
        Closed += (_, _) =>
        {
            SaveVolume();
            timer.Stop();
            badgeEffect?.Close();
            ClearBalloons();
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
            Dispatcher.InvokeAsync(() => { badgeEffect?.Close(); ClearWork(); ShowSkydive(SkydiveStatus.Unknown); CheckSkydive(); Paint(); client.Refresh(); });
    }
    private void DisplayChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() => { Desktop.Place(this, true); balloonLayer?.Reposition(); });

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
        // Give the wind gesture a safe starting point over the meter itself.
        if (balloonLayer != null && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            return;
        }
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
        hoverTime = false;
        ToolTipService.SetIsEnabled(TimeSlot, false);
        ToolTipService.SetIsEnabled(Chip, false);
        Paint();
        CheckSkydive();
        UpdateActivity();
        if (last == null || (DateTimeOffset.UtcNow - last.At).TotalSeconds >= 4) RequestUsage();
    }
    private void PanelClosed(object? sender, EventArgs e)
    {
        closedAt = Environment.TickCount64;
        CloseSettings();
        ToolTipService.SetIsEnabled(Chip, true);
        ToolTipService.SetIsEnabled(TimeSlot, true);
        Rows.Children.Clear();
        TaskSummary.Visibility = Visibility.Collapsed;
        TokenTotal.Text = "";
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
        if (balloonLayer != null && !MotionEnabled) ClearBalloons();
        TryCelebrate();
        ScheduleUpdate();
        if (Environment.TickCount64 - lastRequest > 2500) RefreshButton.IsEnabled = true;
        if (last != null && (last.ResetsAt <= DateTimeOffset.UtcNow || DateTimeOffset.UtcNow - last.At > TimeSpan.FromSeconds(65)))
        {
            if (problem == null) { problem = "Waiting for a fresh reading"; Paint(); }
        }
        if (Flyout.IsOpen || Environment.TickCount64 - skyReadAt >= 3500) CheckSkydive();
        UpdateActivity();
    }

    private void ChooseWindow(object sender, RoutedEventArgs e)
    {
        bool five = sender == ShortOption;
        if ((five ? limits?.FiveHour : limits?.Weekly) == null) return;
        SetPreferences(preferences with { FiveHours = five });
        ApplyLimits(limits, connectionIssue);
    }

    private void SetPreferences(Preferences next)
    {
        preferences = next;
        if (IsLoaded && !preferences.Save()) SetStatus("Couldn’t save settings. Changes apply until you exit.");
    }

    private void UpdateWindows()
    {
        void Option(RadioButton button, Snapshot? sample, bool active, string name)
        {
            button.IsEnabled = sample != null;
            button.IsChecked = active;
            button.ToolTip = sample == null ? $"No {name} window reported by Codex."
                : sample.ResetsAt <= DateTimeOffset.UtcNow ? "Updating after reset"
                : $"{name} · {sample.Left:0.#}% left at {sample.At.ToLocalTime():t}";
        }
        Option(WeekOption, limits?.Weekly, !Short, "weekly");
        Option(ShortOption, limits?.FiveHour, Short, "5-hour");
        UpdateIcon();
    }

    internal void ApplyLimits(LimitReading? reading, string? issue)
    {
        if (exit.IsCancellationRequested) return;
        if (reading != null || issue == "Sign in to Codex") limits = reading;
        connectionIssue = issue;
        var oldWindow = selected;
        selected = limits switch
        {
            { Weekly: null, FiveHour: not null } => LimitWindow.FiveHour,
            { Weekly: not null, FiveHour: null } => LimitWindow.Weekly,
            _ => preferences.FiveHours ? LimitWindow.FiveHour : LimitWindow.Weekly
        };
        if (oldWindow != selected) resets.Pause();
        UpdateWindows();
        var sample = Short ? limits?.FiveHour : limits?.Weekly;
        var rate = Short ? limits?.FiveHourPace : limits?.WeeklyPace;
        if (reading != null && sample == null) issue = "No limit reported";
        if (sample?.ResetsAt <= DateTimeOffset.UtcNow) issue = "Updating after reset";
        Apply(sample, rate, issue);
    }

    internal void Apply(Snapshot? next, Pace? rate, string? issue)
    {
        if (exit.IsCancellationRequested) return;
        var oldAccount = last?.Account;
        if (next != null || issue is "No limit reported" or "Sign in to Codex" or "Updating after reset")
        {
            last = next;
            pace = rate;
        }
        if (oldAccount != last?.Account)
        {
            ClearBalloons();
            ClearWork();
            durations = [];
            refreshHistoryAt = default;
        }
        problem = issue;
        Paint();
        if (IsLoaded)
        {
            if (next != null && issue == null) resets.Observe(next);
            else if (issue is "Sign in to Codex" or "No limit reported" or "Updating after reset") resets.Pause();
            TryCelebrate();
        }
        if (oldAccount != last?.Account)
        {
            ShowCodexCount(null);
            if (Flyout.IsOpen) ShowTurns([], "Checking activity…");
            if (IsLoaded) UpdateActivity();
        }
    }

    private void TryCelebrate()
    {
        if (!resets.Pending || celebration != null || !IsVisible || exit.IsCancellationRequested) return;
        resets.TryDeliver(Presence.IsActive(), () => ShowCelebration(false));
    }

    private int ResetVolume => preferences.ResetSound ? preferences.Volume : 0;

    private void PreviewReset(object sender, RoutedEventArgs e)
    {
        if (!preferences.Animations && ResetVolume == 0)
        {
            SetStatus("Reset animations and sound are off in Settings.");
            return;
        }
        Flyout.IsOpen = false;
        ShowCelebration(true);
    }

    private bool ShowCelebration(bool preview)
    {
        if (celebration != null || exit.IsCancellationRequested) return false;
        if (!preferences.Animations && ResetVolume == 0) return true;
        try
        {
            var effect = new Celebration(this, preview, last?.Left, selected, MotionEnabled, ResetVolume);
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
        LeftLabel.Text = stale ? "last" : Short && sky?.Listening == true ? "5h" : "left";
        LeftLabel.Visibility = valid == null ? Visibility.Collapsed : Visibility.Visible;
        PanelLeft.Text = valid == null ? "—" : $"{percent} {(stale ? "last seen" : "left")}";
        string reset = valid?.ResetsAt is DateTimeOffset when
            ? $"Resets {when.ToLocalTime():ddd, MMM d} at {when.ToLocalTime():t}" : "Reset time unavailable";
        ResetText.Text = reset;
        ResetText.Visibility = valid == null ? Visibility.Collapsed : Visibility.Visible;
        string detail;
        Estimate.Foreground = (Brush)FindResource("Strong");
        Brain.Visibility = Clock.Visibility = Visibility.Collapsed;
        string? timeTip = null;
        if (valid == null)
        {
            Estimate.Text = problem == null || expired ? "Checking" : problem == "Sign in to Codex" ? "Sign in" : "Unavailable";
            UntilEmpty.Text = expired ? "Refreshing" : problem ?? "Checking usage";
            RateText.Text = problem == "Sign in to Codex" ? "Sign in with your ChatGPT account, then refresh."
                : problem == "No limit reported" ? "Codex did not report a weekly or five-hour limit."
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
            RateText.Text = $"No {WindowName} allowance remaining.";
            detail = RateText.Text;
        }
        else if (pace?.Remaining is TimeSpan remaining)
        {
            var smart = SmartTime(valid, pace, now);
            var projected = smart?.Remaining ?? remaining;
            string duration = Pace.Duration(projected);
            bool resetFirst = valid.ResetsAt is DateTimeOffset due && due <= valid.At + projected;
            Estimate.Text = "≈" + (hoverTime ? Pace.Duration(remaining) : duration);
            timeTip = TimeExplanation(remaining, smart, valid, pace);
            if (pace.Early) Estimate.Foreground = ColorBrush("#F2C881");
            if (smart != null && !hoverTime) Brain.Visibility = Visibility.Visible;
            else Clock.Visibility = Visibility.Visible;
            UntilEmpty.Text = smart != null ? $"Smart ≈{duration}" : $"Continuous ≈{duration}";
            string hourly = pace.PerHour < .01 ? "<0.01%/h" : $"{pace.PerHour:0.##}%/h";
            string basis = pace.Source switch
            {
                PaceSource.WindowAverage => $"{(Short ? "5-hour" : "Week")} average · {hourly}",
                PaceSource.Blended => $"Early estimate · {hourly}\nLast {Pace.Duration(pace.Span)} and the {WindowName} average.",
                _ => $"{(pace.Early ? "Early estimate · " : "")}{hourly} over {Pace.Duration(pace.Span)}"
            };
            if (pace.Source == PaceSource.WindowAverage && pace.Early)
                basis = $"Early estimate · {hourly} this {(Short ? "window" : "week")}";
            RateText.Text = basis + (resetFirst ? $"\nYour {WindowName} allowance resets first." : "");
            detail = $"{UntilEmpty.Text}\n{RateText.Text}";
        }
        else
        {
            bool full = left == 100;
            Estimate.Text = full ? "Full" : "Measuring";
            UntilEmpty.Text = full ? "No usage yet" : "Waiting for usage";
            RateText.Text = full ? "Time remaining appears as soon as usage registers."
                : "Waiting for a percentage change or a valid reset time.";
            detail = RateText.Text;
        }
        string checkedAt = valid == null ? "" : $"\nChecked {valid.At.ToLocalTime():T}";
        if (!Equals(TimeSlot.ToolTip, timeTip)) TimeSlot.ToolTip = UntilEmpty.ToolTip = timeTip;
        usageTip = $"Codex {WindowName}   ·   {PanelLeft.Text}\n{detail}" + (valid != null ? $"\n{reset}" : "");
        UpdateTip();
        RefreshButton.ToolTip = "Refresh usage" + checkedAt;
        Title = $"Weekly Meter  ·  {WindowName}  ·  {PanelLeft.Text}  ·  {Estimate.Text}";
        System.Windows.Automation.AutomationProperties.SetName(Chip, Title);
    }

    private void UpdateTip()
    {
        string activity = sky == null ? "" : sky.Running == true
            ? $"\nSkydive   ·   {sky.Caption}   ·   {sky.Status}" : $"\nSkydive   ·   {sky.Status}";
        string total = ActiveTotal is int count ? $"\nActive on this PC   ·   {count}" : "";
        Chip.ToolTip = usageTip + total + activity + "\n\nClick for activity   ·   Drag to move";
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
        bool knownChange = sky?.Running != null && status.Running != null;
        sky = status;
        SkyCaption.Text = status.Caption;
        SkyState.Text = status.Status;
        SkyRow.ToolTip = status.Explanation;
        SkyDot.Fill = status.Listening ? ColorBrush("#FFCA78") :
            (Brush)FindResource(status.Running == true ? "Accent" : "Mild");
        SkyBadge.Background = ColorBrush(status.Listening ? "#413427" : "#2B323C");
        SkyState.Foreground = status.Listening ? SkyDot.Fill : (Brush)FindResource("Secondary");
        SkyMic.Visibility = MicAlert.Visibility = status.Listening ? Visibility.Visible : Visibility.Collapsed;
        UpdateIcon();
        System.Windows.Automation.AutomationProperties.SetName(SkyRow,
            $"Skydive, {status.Caption}, {status.Status}");
        UpdateCount(knownChange);
        UpdateTip();
    }

    private void UpdateIcon()
    {
        bool mic = sky?.Listening == true;
        Terminal.Visibility = mic || Short ? Visibility.Collapsed : Visibility.Visible;
        ShortBadge.Visibility = !mic && Short ? Visibility.Visible : Visibility.Collapsed;
        if (LeftLabel.Text != "last") LeftLabel.Text = Short && mic ? "5h" : "left";
    }

    internal void ShowCodexCount(int? count)
    {
        if (count == codexCount) return;
        codexCount = count;
        UpdateCount();
        UpdateTip();
    }

    private void UpdateCount(bool animate = true)
    {
        // Both views use the same total. A listening Skydive process still counts once.
        int? total = ActiveTotal;
        Count.Text = total?.ToString() ?? "–";
        System.Windows.Automation.AutomationProperties.SetName(ActiveBadge,
            total == null ? "" : $"{total} active on this PC");
        if (total == badgeTarget) return;
        int? previous = badgeTarget;
        if (total != null && animate) badgeEffect?.FinishDepartures();
        badgeEffect?.Close();
        badgeTarget = total;
        if (animate && previous is int from && total is int to && IsVisible && IsLoaded &&
            pressed == null && celebration == null && MotionEnabled)
        {
            try
            {
                var effect = new BadgeEffect(this, new BadgeMotion(from, to), preferences.Balloons);
                badgeEffect = effect;
                effect.Closed += (_, _) =>
                {
                    if (badgeEffect != effect) return;
                    badgeEffect = null;
                    PaintBadge(badgeTarget);
                };
                effect.Show();
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // A transient effect must never make activity reporting unavailable.
                badgeEffect?.Close();
                badgeEffect = null;
            }
        }
        PaintBadge(total);
    }

    internal void PaintBadge(int? total, double scale = 1)
    {
        ActiveNumber.Text = total > 0 ? total.Value.ToString() : "";
        ActiveBadge.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        badgeScale.ScaleX = scale;
        badgeScale.ScaleY = 1 + .8 * (scale - 1);
    }

    private async void UpdateActivity()
    {
        if (scanning || exit.IsCancellationRequested) return;
        string? account = last?.Account;
        if (string.IsNullOrWhiteSpace(account))
        {
            ClearWork();
            ShowCodexCount(null);
            if (Flyout.IsOpen) ShowTurns([], last != null ? "Chat activity hidden until Codex identifies the account."
                : problem == null ? "Checking activity…" : "Waiting for an account reading.");
            return;
        }
        scanning = true;
        bool detailed = Flyout.IsOpen;
        try
        {
            if (!detailed)
            {
                int count = await Task.Run(() => Activity.CountActive(CodexClient.Home, account));
                if (exit.IsCancellationRequested || last?.Account != account) return;
                bool changed = count != codexCount;
                ShowCodexCount(count);
                if (count == 0)
                {
                    if (changed || predictions.Count > 0) SetWork([], durations, DateTimeOffset.UtcNow);
                    return;
                }
                if (!changed && DateTimeOffset.UtcNow - sampledAt < TimeSpan.FromSeconds(15)) return;
            }
            bool loadHistory = DateTimeOffset.UtcNow >= refreshHistoryAt;
            var (turns, history) = await Task.Run(() =>
            {
                var active = Activity.Read(CodexClient.Home, account, includeNames: detailed);
                var past = loadHistory && active.Count > 0 ? Activity.Completed(CodexClient.Home, account) : null;
                return (active, past);
            });
            if (exit.IsCancellationRequested || last?.Account != account) return;
            if (history != null)
            {
                durations = history;
                refreshHistoryAt = DateTimeOffset.UtcNow.AddMinutes(history.Count == 0 ? 1 : 5);
            }
            SetWork(turns, durations, DateTimeOffset.UtcNow);
            if (detailed && Flyout.IsOpen) ShowTurns(turns);
            else ShowCodexCount(turns.Count);
        }
        catch
        {
            if (exit.IsCancellationRequested || last?.Account != account) return;
            ClearWork();
            Paint();
            ShowCodexCount(null);
            if (Flyout.IsOpen) ShowTurns([], "Local activity is unavailable. Retrying…");
        }
        finally
        {
            scanning = false;
            if (last?.Account != account || (!detailed && Flyout.IsOpen)) UpdateActivity();
        }
    }

    private static string CountText(decimal count) => count switch
    {
        >= 999_950 => $"{count / 1_000_000:0.#}M",
        >= 1_000 => $"{count / 1_000:0.#}k",
        _ => $"{count:0}"
    };

    // Each bar compares new tokens reported by the visible tasks only.
    // Account-wide percent changes cannot be assigned to a single thread.
    private FrameworkElement TaskUsage(RecentTokens? tokens, decimal total, out string explanation)
    {
        var stats = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right };
        var mild = (Brush)FindResource("Mild");
        if (tokens == null)
        {
            explanation = "No reliable token count for the last 60s.";
            stats.Children.Add(new TextBlock { Text = "—", Foreground = mild, FontSize = 11.5 });
            return stats;
        }
        decimal share = total > 0 ? tokens.Fresh / total : 0;
        string percent = share switch
        {
            > 0 and < .01m => "<1%",
            > .99m and < 1 => ">99%",
            _ => $"{share * 100:0}%"
        };
        explanation = $"Last 60s · {tokens.Fresh:N0} new tokens" +
            (total > 0 ? $" · {percent} of tracked task tokens" : "") +
            $"\n{tokens.Input - tokens.Cached:N0} new input + {tokens.Output:N0} output" +
            $"\n{tokens.Cached:N0} cached input excluded. Quota costs vary by model and token type.";
        var count = new TextBlock { Text = CountText(tokens.Fresh), Foreground = (Brush)FindResource("Secondary"),
            FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var track = new Border { Width = 38, Height = 4, CornerRadius = new CornerRadius(2),
            Background = ColorBrush("#39434C"), Margin = new Thickness(6, 1, 0, 0) };
        track.Child = new Border { Width = share > 0 ? Math.Max(2, (double)share * track.Width) : 0,
            CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left,
            Background = (Brush)FindResource("Accent") };
        stats.Children.Add(count);
        stats.Children.Add(track);
        stats.Children.Add(new TextBlock { Text = total > 0 ? percent : "—", FontSize = 11.5,
            TextAlignment = TextAlignment.Right, Width = 35, FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(share > 0 ? "Accent" : "Mild") });
        return stats;
    }

    internal void ShowTurns(IReadOnlyList<LocalTurn> turns, string? failure = null)
    {
        ActivityMessage.Text = failure ?? "No active Codex chats or agents detected.";
        ShowCodexCount(failure == null ? turns.Count : null);
        ActivityMessage.Visibility = turns.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ActivityScroll.Visibility = turns.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        TaskSummary.Visibility = ActivityScroll.Visibility;
        int tracked = turns.Count(t => t.Tokens != null);
        decimal total = turns.Sum(t => (decimal)(t.Tokens?.Fresh ?? 0));
        TokenTotal.Text = tracked == 0 ? "No reports" : tracked == turns.Count
            ? $"{CountText(total)} total" : $"{CountText(total)} · {tracked}/{turns.Count} tasks";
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
            var drain = TaskUsage(turn.Tokens, total, out var explanation);
            var estimate = predictions.GetValueOrDefault((turn.Id, turn.TurnId));
            if (estimate != null) explanation += "\n\n" + TaskExplanation(estimate);
            else if (turn.Tokens?.Fresh > 0) explanation += (now - turn.Started).TotalSeconds < 10
                ? "\nTiming starts after 10 seconds." : "\nToo few similar turns to predict a finish.";
            hint += "\n\n" + explanation;
            var line = new Grid { Margin = new Thickness(0, 9, 0, 2), ToolTip = hint, Background = Brushes.Transparent };
            System.Windows.Automation.AutomationProperties.SetName(line, $"{turn.Title}, {time}. {explanation}");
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
            var label = new StackPanel { Margin = new Thickness(7, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            label.Children.Add(new TextBlock { Text = time, FontSize = 11.5, Foreground = (Brush)FindResource("Mild"),
                HorizontalAlignment = HorizontalAlignment.Right });
            label.Children.Add(drain);
            Grid.SetColumn(info, 1);
            Grid.SetColumn(label, 2);
            line.Children.Add(bullet);
            line.Children.Add(info);
            line.Children.Add(label);
            if (estimate != null)
            {
                line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var forecast = new TextBlock { Text = TaskLine(estimate), FontSize = 11.5,
                    Foreground = (Brush)FindResource("Secondary"), Margin = new Thickness(0, 2, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(forecast, 1);
                Grid.SetColumnSpan(forecast, 2);
                Grid.SetRow(forecast, 1);
                line.Children.Add(forecast);
            }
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
