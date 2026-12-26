using System.Windows;
using System.Windows.Threading;

namespace WeeklyMeter;

public partial class Meter
{
    private DispatcherTimer? volumeSave;

    private void InitializeSettings()
    {
        AnimationsToggle.IsChecked = preferences.Animations;
        BalloonsToggle.IsEnabled = preferences.Animations;
        BalloonsToggle.IsChecked = preferences.Animations && preferences.Balloons;
        BalloonsToggle.Opacity = preferences.Animations ? 1 : .5;
        BalloonsToggle.ToolTip = preferences.Animations
            ? "Sweep to pop. Hold Ctrl to aim, then hold the left button for wind. Start on the meter to avoid clicking another app."
            : "Turn on Animations to use task balloons.";
        bool canPop = preferences.Animations && preferences.Balloons;
        RubSoundToggle.IsEnabled = canPop;
        RubSoundToggle.IsChecked = canPop && preferences.RubSound;
        RubSoundToggle.Opacity = canPop ? 1 : .5;
        RubSoundToggle.ToolTip = canPop
            ? "Play a soft rustle when balloons brush against each other."
            : "Turn on Animations and Task balloons to use rub sounds.";
        PopSoundToggle.IsEnabled = canPop;
        PopSoundToggle.IsChecked = canPop && preferences.PopSound;
        PopSoundToggle.Opacity = canPop ? 1 : .5;
        PopSoundToggle.ToolTip = canPop
            ? "Play a soft pop when you sweep the pointer over a balloon."
            : "Turn on Animations and Task balloons to use pop sounds.";
        MergeSoundToggle.IsEnabled = preferences.Animations;
        MergeSoundToggle.IsChecked = preferences.Animations && preferences.MergeSound;
        MergeSoundToggle.Opacity = preferences.Animations ? 1 : .5;
        MergeSoundToggle.ToolTip = preferences.Animations
            ? "Play a sound when a new task merges into the red count."
            : "Turn on Animations to use merge sounds.";
        SplitSoundToggle.IsEnabled = preferences.Animations;
        SplitSoundToggle.IsChecked = preferences.Animations && preferences.SplitSound;
        SplitSoundToggle.Opacity = preferences.Animations ? 1 : .5;
        SplitSoundToggle.ToolTip = preferences.Animations
            ? "Play a sound when a task splits off the red count."
            : "Turn on Animations to use split sounds.";
        ResetSoundToggle.IsChecked = preferences.ResetSound;
        VolumeSlider.Value = preferences.Volume;
    }

    private void ChangeVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int value = (int)Math.Round(e.NewValue);
        if (preferences.Volume == value) return;
        // Apply the level immediately, then persist once after the last adjustment.
        preferences = preferences with { Volume = value };
        if (volumeSave == null)
        {
            volumeSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            volumeSave.Tick += (_, _) => SaveVolume();
        }
        volumeSave.Stop();
        volumeSave.Start();
    }

    private void SaveVolume()
    {
        if (volumeSave?.IsEnabled != true) return;
        volumeSave.Stop();
        SetPreferences(preferences);
    }

    private void ToggleSettings(object sender, RoutedEventArgs e)
    {
        if (SettingsSection.Visibility == Visibility.Visible)
        {
            CloseSettings();
            SettingsButton.Focus();
            return;
        }
        ActivitySection.Visibility = Visibility.Collapsed;
        SettingsSection.Visibility = Visibility.Visible;
    }

    private void CloseSettings()
    {
        SaveVolume();
        SettingsSection.Visibility = Visibility.Collapsed;
        ActivitySection.Visibility = Visibility.Visible;
    }

    private void ChangeMotionSetting(object sender, RoutedEventArgs e)
    {
        // Preserve masked choices when a parent switch is off.
        SetPreferences(preferences with
        {
            Animations = AnimationsToggle.IsChecked == true,
            Balloons = sender == BalloonsToggle ? BalloonsToggle.IsChecked == true : preferences.Balloons,
            PopSound = sender == PopSoundToggle ? PopSoundToggle.IsChecked == true : preferences.PopSound,
            MergeSound = sender == MergeSoundToggle ? MergeSoundToggle.IsChecked == true : preferences.MergeSound,
            SplitSound = sender == SplitSoundToggle ? SplitSoundToggle.IsChecked == true : preferences.SplitSound,
            RubSound = sender == RubSoundToggle ? RubSoundToggle.IsChecked == true : preferences.RubSound,
            ResetSound = ResetSoundToggle.IsChecked == true
        });
        InitializeSettings();
        MotionSettingsChanged();
    }

    private void ClearBalloonsClicked(object sender, RoutedEventArgs e)
    {
        badgeEffect?.Close();
        ClearBalloons();
    }
}
