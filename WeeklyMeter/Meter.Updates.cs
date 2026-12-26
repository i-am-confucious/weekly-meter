using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;

namespace WeeklyMeter;

public partial class Meter
{
    internal const string ReleaseKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEh5NWrKNKhG4tNYgXX2asozLCV5Jp5WYNkyCcP32Jf5dW8atS/3Vxm8wogKItBYO7K2Wn5XQ3EN6xjSJUSxjDDA==";
    private DateTimeOffset nextCheck = DateTimeOffset.MinValue;
    private CancellationTokenSource? checking;
    private bool installing;
    private bool waitingToInstall, installNow, unread;
    private Version? availableUpdate;
    internal bool Upgraded { get; init; }

    // Keep these notes inside the signed app so they are available offline after restart.
    private const string Changes =
        "Smart time is now the default. The brain means the estimate accounts for tasks finishing. Hover over the time to see Continuous at your current pace.\n\n" +
        "Open the meter to see estimated time and tokens left for tasks with enough history.\n\n" +
        "A yellow bulb means an update is available. The yellow ! shows what changed after an update.";

    private void InitializeNews()
    {
        bool returning = Upgraded || Directory.Exists(Preferences.DirectoryPath);
        unread = preferences.HasNews(UpdateInstaller.Installed, returning);
        if (!unread && preferences.LastReadVersion == null)
            SetPreferences(preferences with { LastReadVersion = UpdateInstaller.Installed.ToString() });
        ShowUpdateBadge();
    }

    private void ShowUpdateBadge()
    {
        bool bulb = availableUpdate != null;
        UpdateBadge.Visibility = bulb || unread ? Visibility.Visible : Visibility.Collapsed;
        UpdateBulb.Visibility = bulb ? Visibility.Visible : Visibility.Collapsed;
        NewsMark.Visibility = !bulb && unread ? Visibility.Visible : Visibility.Collapsed;
        NewsTitle.Text = $"What’s new in v{UpdateInstaller.Installed}";
        NewsBody.Text = Changes;
        string tip = bulb ? $"Weekly Meter v{availableUpdate} available. Click for update options." : NewsTitle.Text;
        UpdateBadge.ToolTip = tip;
        AutomationProperties.SetName(UpdateBadge, tip);
    }

    private void OpenUpdateBadge(object sender, RoutedEventArgs e)
    {
        if (availableUpdate != null) { TogglePanel(); return; }
        if (!unread) return;
        Flyout.IsOpen = false;
        NewsPopup.IsOpen = true;
        ReadNews.Focus();
    }

    private void NewsKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) NewsPopup.IsOpen = false;
    }

    private void AcknowledgeNews(object sender, RoutedEventArgs e)
    {
        NewsPopup.IsOpen = false;
        SetPreferences(preferences with { LastReadVersion = UpdateInstaller.Installed.ToString() });
        unread = false;
        ShowUpdateBadge();
    }

    private void SetStatus(string? message)
    {
        StatusMessage.Text = message;
        StatusMessage.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateButtonLabel(string? action = null)
    {
        CheckButton.Content = action == null && availableUpdate != null
            ? $"Install v{availableUpdate}" : $"v{UpdateInstaller.Installed} · {action ?? "Check"}";
    }

    private void SetAvailable(Version? version)
    {
        availableUpdate = version;
        ShowUpdateBadge();
        UpdateButtonLabel();
    }

    private void ScheduleUpdate()
    {
        if (DateTimeOffset.UtcNow >= nextCheck && checking == null)
            CheckRelease(false);
    }

    private void ToggleUpdates(object sender, RoutedEventArgs e)
    {
        SetStatus(null);
        SetPreferences(preferences with { AutoUpdate = AutoUpdate.IsChecked == true });
        checking?.Cancel();
        nextCheck = DateTimeOffset.MinValue;
        ScheduleUpdate();
    }

    private void CheckNow(object sender, RoutedEventArgs e)
    {
        if (waitingToInstall) installNow = true;
        else CheckRelease(true);
    }

    private async void CheckRelease(bool manual)
    {
        if (checking != null || exit.IsCancellationRequested) return;
        // A published single-file app has no separate managed assembly on disk.
        // Never replace dotnet.exe or a developer's build output.
        if (!string.IsNullOrEmpty(typeof(Meter).Assembly.Location))
        {
            nextCheck = DateTimeOffset.MaxValue;
            if (manual) SetStatus("Updates require the standalone executable.");
            return;
        }
        nextCheck = DateTimeOffset.UtcNow.AddHours(6);
        CheckButton.IsEnabled = false;
        UpdateButtonLabel("Checking…");
        if (manual) SetStatus(null);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(exit.Token);
        checking = cancellation;
        var token = cancellation.Token;
        var client = new ReleaseClient(ReleaseKey);
        string stage = UpdateInstaller.Stage();
        bool install = manual || preferences.AutoUpdate;
        bool downloaded = false;
        try
        {
            void Announce(Version newer) => Dispatcher.Invoke(() =>
            {
                if (token.IsCancellationRequested) return;
                SetAvailable(newer);
                SetStatus(null);
                if (install) UpdateButtonLabel("Downloading…");
            });
            var version = await Task.Run(() => client.DownloadAsync(UpdateInstaller.Installed,
                install ? stage : null, token, Announce), token);
            downloaded = install && version != null;
            token.ThrowIfCancellationRequested();
            if (version == null)
            {
                SetAvailable(null);
                SetStatus(manual ? "You have the latest release." : null);
                return;
            }
            if (!install) return;
            // Allow time to see the bulb or turn off automatic installation.
            if (!manual)
            {
                waitingToInstall = true;
                UpdateButtonLabel();
                CheckButton.IsEnabled = true;
                SetStatus("Update ready. Install now or close this panel to update automatically.");
            }
            long deadline = Environment.TickCount64 + 30000;
            while (pressed != null || celebration != null || NewsPopup.IsOpen ||
                (!manual && !installNow && (Flyout.IsOpen || Environment.TickCount64 < deadline)))
                await Task.Delay(500, token);
            token.ThrowIfCancellationRequested();
            installing = true;
            CheckButton.IsEnabled = ExitButton.IsEnabled = AutoUpdate.IsEnabled = false;
            UpdateButtonLabel("Installing…");
            await Task.Run(() => UpdateInstaller.Install(stage, version, client.VerifiedHash!));
            Close();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            nextCheck = DateTimeOffset.UtcNow.AddHours(1);
            if (ex is InvalidDataException) SetAvailable(null);
            SetStatus(ex switch
            {
                InvalidDataException => "Update verification failed. Kept this version.",
                UnauthorizedAccessException => "Update blocked. Save the app in a writable folder.",
                _ when installing => "Couldn’t start the update. Check again later.",
                _ => "Couldn’t check for updates. Check your connection and retry."
            });
        }
        finally
        {
            if (downloaded)
            {
                try { File.Delete(stage); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            checking = null;
            waitingToInstall = installNow = false;
            installing = false;
            CheckButton.IsEnabled = ExitButton.IsEnabled = AutoUpdate.IsEnabled = true;
            UpdateButtonLabel();
        }
    }
}
