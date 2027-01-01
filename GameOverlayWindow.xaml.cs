using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using System.Diagnostics;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace DashDeck;

public partial class GameOverlayWindow : Window
{
    public event EventHandler? CloseGameRequested;
    public event EventHandler? FreezeToggleRequested;
    public event EventHandler? RestartGameRequested;
    public event EventHandler? ScreenshotRequested;
    public event EventHandler? OpenPacksRequested;
    public event EventHandler? OpenModsRequested;
    public event EventHandler? OpenScreenshotsRequested;
    public event EventHandler? OpenGameFolderRequested;
    public event EventHandler? RecordingRequested;
    public event EventHandler? RecordingPauseRequested;
    public event EventHandler? MuteRequested;
    public event Action<float>? VolumeChanged;
    public event EventHandler? HideRequested;
    private readonly DispatcherTimer _clockTimer;
    private readonly Stopwatch _stopwatch = new();
    private TimeSpan _stopwatchElapsed;
    private DateTime? _gameStartedAt;
    private bool _updatingVolume;
    private double _scale = 1.0;
    private double _baseHeight = 760;

    public GameOverlayWindow()
    {
        InitializeComponent();
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        Closed += (_, _) => _clockTimer.Stop();
        UpdateClock();
    }

    public void SetGameState(bool isRunning, bool isFrozen, string? status = null)
    {
        GameStateText.Text = isRunning
            ? isFrozen ? "Geometry Dash is frozen" : "Geometry Dash is running"
            : "Geometry Dash is closed";
        FreezeButton.Content = isFrozen ? "Thaw GD" : "Freeze GD";
        FreezeButton.IsEnabled = isRunning;
        CloseGameButton.IsEnabled = isRunning;
        if (!string.IsNullOrWhiteSpace(status))
            OverlayStatusText.Text = status;
    }

    public void SetStatus(string status) => OverlayStatusText.Text = status;

    public void SetOptions(
        bool showFps,
        bool showCpuGpu,
        bool showSessionInfo,
        bool showVolume,
        bool compact,
        string hotkey)
    {
        FrameMetricsPanel.Visibility = showFps ? Visibility.Visible : Visibility.Collapsed;
        UsageMetricsPanel.Visibility = showCpuGpu ? Visibility.Visible : Visibility.Collapsed;
        SessionMetricsPanel.Visibility = showSessionInfo ? Visibility.Visible : Visibility.Collapsed;
        VolumeControlsPanel.Visibility = showVolume ? Visibility.Visible : Visibility.Collapsed;
        StatsPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        FolderShortcutsPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _baseHeight = compact ? showVolume ? 430 : 350 : 760;
        Height = _baseHeight * _scale;
        Width = 350 * _scale;
        OverlayStatusText.Text = $"{hotkey} toggles this overlay.";
    }

    public void SetScale(double scale)
    {
        _scale = Math.Clamp(scale, 0.75, 1.5);
        Width = 350 * _scale;
        Height = _baseHeight * _scale;
    }

    public void SetGameInfo(
        DateTime? gameStartedAt,
        long? memoryBytes,
        double? cpuPercent,
        double? gpuPercent,
        double? framesPerSecond,
        double? frameTimeMilliseconds,
        string? metricsError = null)
    {
        _gameStartedAt = gameStartedAt;
        UpdateClock();
        MemoryUsageText.Text = memoryBytes is long bytes
            ? $"{bytes / (1024d * 1024d):N0} MB"
            : "—";
        CpuUsageText.Text = cpuPercent is double cpu ? $"{cpu:N0}%" : "—";
        GpuUsageText.Text = gpuPercent is double gpu ? $"{gpu:N0}%" : "—";
        FpsText.Text = framesPerSecond is double fps ? $"{fps:N0}" : "—";
        FrameTimeText.Text = frameTimeMilliseconds is double frameTime
            ? $"{frameTime:N1} ms"
            : "—";
        MetricsErrorText.Text = metricsError is null
            ? ""
            : $"Some game stats are unavailable: {metricsError}";
        MetricsErrorText.Visibility = metricsError is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetVolumeState(float volume, bool isMuted)
    {
        _updatingVolume = true;
        SystemVolumeSlider.Value = Math.Clamp(volume, 0, 1);
        MuteButton.Content = isMuted ? "Unmute" : "Mute";
        _updatingVolume = false;
    }

    public void SetRecordingState(
        bool recording, string? status = null, TimeSpan? elapsed = null, bool paused = false)
    {
        RecordButton.Content = recording
            ? $"Stop recording · {elapsed.GetValueOrDefault():hh\\:mm\\:ss}"
            : "Start recording…";
        RecordButton.Style = (Style)FindResource(recording ? "DangerButton" : "PrimaryButton");
        PauseRecordingButton.IsEnabled = recording;
        PauseRecordingButton.Content = paused ? "Resume" : "Pause";
        if (!string.IsNullOrWhiteSpace(status))
            OverlayStatusText.Text = status;
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("h:mm:ss tt");
        DateText.Text = now.ToString("ddd, MMM d");
        SessionDurationText.Text = _gameStartedAt is DateTime startedAt
            ? FormatDuration(now - startedAt)
            : "Not running";
        StopwatchText.Text = FormatDuration(_stopwatchElapsed + _stopwatch.Elapsed);
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;
        return duration.TotalDays >= 1
            ? $"{(int)duration.TotalDays}d {duration:hh\\:mm\\:ss}"
            : duration.ToString(@"hh\:mm\:ss");
    }

    private void Hide_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke(this, EventArgs.Empty);
    private void CloseGame_Click(object sender, RoutedEventArgs e) => CloseGameRequested?.Invoke(this, EventArgs.Empty);
    private void Freeze_Click(object sender, RoutedEventArgs e) => FreezeToggleRequested?.Invoke(this, EventArgs.Empty);
    private void RestartGame_Click(object sender, RoutedEventArgs e) => RestartGameRequested?.Invoke(this, EventArgs.Empty);
    private void Screenshot_Click(object sender, RoutedEventArgs e) => ScreenshotRequested?.Invoke(this, EventArgs.Empty);
    private void OpenPacks_Click(object sender, RoutedEventArgs e) => OpenPacksRequested?.Invoke(this, EventArgs.Empty);
    private void OpenMods_Click(object sender, RoutedEventArgs e) => OpenModsRequested?.Invoke(this, EventArgs.Empty);
    private void OpenScreenshots_Click(object sender, RoutedEventArgs e) => OpenScreenshotsRequested?.Invoke(this, EventArgs.Empty);
    private void OpenGameFolder_Click(object sender, RoutedEventArgs e) => OpenGameFolderRequested?.Invoke(this, EventArgs.Empty);
    private void Record_Click(object sender, RoutedEventArgs e) => RecordingRequested?.Invoke(this, EventArgs.Empty);
    private void PauseRecording_Click(object sender, RoutedEventArgs e) =>
        RecordingPauseRequested?.Invoke(this, EventArgs.Empty);
    private void Mute_Click(object sender, RoutedEventArgs e) => MuteRequested?.Invoke(this, EventArgs.Empty);

    private void SystemVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updatingVolume)
            VolumeChanged?.Invoke((float)e.NewValue);
    }

    private void StopwatchToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_stopwatch.IsRunning)
        {
            _stopwatch.Stop();
            _stopwatchElapsed += _stopwatch.Elapsed;
            _stopwatch.Reset();
            StopwatchToggleButton.Content = "Resume";
        }
        else
        {
            _stopwatch.Start();
            StopwatchToggleButton.Content = "Pause";
        }

        UpdateClock();
    }

    private void StopwatchReset_Click(object sender, RoutedEventArgs e)
    {
        _stopwatch.Reset();
        _stopwatchElapsed = TimeSpan.Zero;
        StopwatchToggleButton.Content = "Start";
        UpdateClock();
    }

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed || IsInsideButton(e.OriginalSource as DependencyObject))
            return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is Button)
                return true;

            element = element is Visual or Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }

    private void Overlay_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
