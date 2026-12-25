using System.IO;
using System.Windows;

namespace WeeklyMeter;

public partial class Meter
{
    internal const string ReleaseKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEh5NWrKNKhG4tNYgXX2asozLCV5Jp5WYNkyCcP32Jf5dW8atS/3Vxm8wogKItBYO7K2Wn5XQ3EN6xjSJUSxjDDA==";
    private DateTimeOffset nextCheck = DateTimeOffset.MinValue;
    private CancellationTokenSource? checking;
    private bool installing;

    private void SetStatus(string? message)
    {
        StatusMessage.Text = message;
        StatusMessage.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateButtonLabel(string action = "Check") =>
        CheckButton.Content = $"v{UpdateInstaller.Installed} · {action}";

    private void ScheduleUpdate()
    {
        if (preferences.AutoUpdate && DateTimeOffset.UtcNow >= nextCheck && checking == null)
            CheckRelease(false);
    }

    private void ToggleUpdates(object sender, RoutedEventArgs e)
    {
        SetStatus(null);
        SetPreferences(preferences with { AutoUpdate = AutoUpdate.IsChecked == true });
        if (!preferences.AutoUpdate) checking?.Cancel();
        else
        {
            nextCheck = DateTimeOffset.MinValue;
            ScheduleUpdate();
        }
    }

    private void CheckNow(object sender, RoutedEventArgs e) => CheckRelease(true);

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
        bool downloaded = false;
        try
        {
            var version = await Task.Run(() => client.DownloadAsync(UpdateInstaller.Installed, stage, token), token);
            if (version == null)
            {
                SetStatus(manual ? "You have the latest release." : null);
                return;
            }
            downloaded = true;
            UpdateButtonLabel("Ready");
            // Do not interrupt someone using the panel, dragging the chip or watching an alert.
            while (pressed != null || celebration != null || (!manual && Flyout.IsOpen))
                await Task.Delay(500, token);
            token.ThrowIfCancellationRequested();
            installing = true;
            ExitButton.IsEnabled = AutoUpdate.IsEnabled = false;
            UpdateButtonLabel("Installing…");
            await Task.Run(() => UpdateInstaller.Install(stage, version, client.VerifiedHash!));
            Close();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            nextCheck = DateTimeOffset.UtcNow.AddHours(1);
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
            installing = false;
            CheckButton.IsEnabled = ExitButton.IsEnabled = AutoUpdate.IsEnabled = true;
            UpdateButtonLabel();
        }
    }
}
