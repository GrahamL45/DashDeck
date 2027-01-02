using DashDeck.Models;
using DashDeck.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DashDeck;

public partial class MainWindow : Window
{
    private sealed record GameMetrics(
        DateTime? StartedAt,
        long? MemoryBytes,
        double? CpuPercent,
        double? GpuPercent,
        double? FramesPerSecond,
        double? FrameTimeMilliseconds,
        string? Error);

    private static readonly HttpClient Http = new();
    private readonly AppSettings _settings;
    private readonly ModProfileStore _modProfileStore = new();
    private readonly TexturePackBackupService _texturePackBackupService = new();
    private readonly TexturePackInstallerService _texturePackInstallerService = new(Http);
    private readonly GeodeModService _geodeModService = new(Http);
    private readonly GameProcessController _gameProcessController = new();
    private readonly GamePerformanceMonitor _gamePerformanceMonitor = new();
    private readonly GameSessionStore _gameSessionStore = new();
    private readonly PracticeLevelStore _practiceLevelStore = new();
    private readonly AudioVolumeController _audioVolumeController = new();
    private readonly GameOverlayWindow _gameOverlay;
    private readonly FullBackupService _fullBackupService = new();
    private readonly DispatcherTimer _gameStatusTimer;
    private readonly DispatcherTimer _notificationTimer;
    private readonly DispatcherTimer _focusTimer;
    private GlobalOverlayHotkeyHook? _globalOverlayHotkey;
    private GlobalOverlayHotkeyHook? _recordingHotkey;
    private GlobalOverlayHotkeyHook? _recordingPauseHotkey;
    private CancellationTokenSource? _modSearchCancellation;
    private CancellationTokenSource? _texturePackCancellation;
    private List<GeodeMod> _catalogMods = [];
    private List<ModUpdate> _availableModUpdates = [];
    private List<ManagedItem> _modItems = [];
    private List<ManagedItem> _packItems = [];
    private ScreenshotItem[] _screenshotItems = [];
    private RecordingItem[] _recordingItems = [];
    private List<GameSessionEntry> _gameSessions = [];
    private List<PracticeLevel> _practiceLevels = [];
    private readonly Queue<(double Cpu, double Gpu)> _performanceHistory = new();
    private double? _peakCpuPercent;
    private double? _peakGpuPercent;
    private long? _peakMemoryBytes;
    private DateTime? _activeGameSessionStartedAt;
    private DateTime? _focusTimerEndsAt;
    private TimeSpan _focusTimerRemaining;
    private string? _gameSessionStoreError;
    private string? _practiceLevelStoreError;
    private string _modCatalogQuery = "";
    private int _modCatalogPage;
    private int _modCatalogTotalCount;
    private int _packCatalogPage = 1;
    private int _packCatalogTotalPages = 1;
    private IReadOnlyList<TexturePackCategory> _packCatalogCategories = [];
    private bool _updatingPackCatalogCategories;
    private int _packCatalogCategoryId;
    private string _packCatalogQuery = "";
    private const int ModCatalogPageSize = 30;
    private bool _busy;
    private bool _modCatalogBusy;
    private bool _texturePackInstallerBusy;
    private bool _modInstallBusy;
    private bool _modUpdateCheckBusy;
    private bool _modCatalogLoaded;
    private bool _gameRunning;
    private bool _sayoDeviceInitialized;
    private bool _sayoDeviceInitializing;
    private bool _youTubeMusicInitialized;
    private bool _youTubeMusicInitializing;
    private bool _sayoDeviceFullscreen;
    private WindowStyle _windowStyleBeforeSayoFullscreen;
    private WindowState _windowStateBeforeSayoFullscreen;
    private GridLength _sidebarWidthBeforeSayoFullscreen;
    private Thickness _contentMarginBeforeSayoFullscreen;
    private Process? _recordingProcess;
    private string? _recordingPath;
    private string? _recordingVideoPath;
    private readonly List<string> _recordingAudioPaths = [];
    private readonly List<string> _recordingVideoPaths = [];
    private Task<string>? _recordingErrorOutput;
    private readonly List<AudioLoopbackRecorder> _audioLoopbackRecorders = [];
    private readonly Stopwatch _recordingStopwatch = new();
    private RecordingCaptureTarget _recordingCaptureTarget;
    private RecordingQuality _recordingQuality;
    private int _recordingFrameRate;
    private bool _recordingPaused;
    private bool _allowClose;
    private bool _recordingStopping;
    private DateTime? _recordingStartedAt;
    private bool _gameSessionStoreAvailable = true;
    private bool _practiceLevelStoreAvailable = true;
    private bool _updatingPracticeEditor;
    private bool _updatingPracticeView;
    private bool _focusTimerRunning;
    private bool _focusTimerOnBreak;

    public MainWindow()
    {
        InitializeComponent();
        var currentVersion = typeof(MainWindow).Assembly.GetName().Version ?? new Version(1, 1, 0);
        AppUpdateStatusText.Text = $"Installed version: {FormatVersion(currentVersion)}";
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("DashDeck/1.0");
        _notificationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _notificationTimer.Tick += (_, _) =>
        {
            _notificationTimer.Stop();
            NotificationBanner.Visibility = Visibility.Collapsed;
        };
        _gameOverlay = new GameOverlayWindow();
        _gameOverlay.CloseGameRequested += Overlay_CloseGameRequested;
        _gameOverlay.FreezeToggleRequested += Overlay_FreezeToggleRequested;
        _gameOverlay.RestartGameRequested += Overlay_RestartGameRequested;
        _gameOverlay.ScreenshotRequested += Overlay_ScreenshotRequested;
        _gameOverlay.OpenPacksRequested += Overlay_OpenPacksRequested;
        _gameOverlay.OpenModsRequested += Overlay_OpenModsRequested;
        _gameOverlay.OpenScreenshotsRequested += Overlay_OpenScreenshotsRequested;
        _gameOverlay.OpenGameFolderRequested += Overlay_OpenGameFolderRequested;
        _gameOverlay.RecordingRequested += Overlay_RecordingRequested;
        _gameOverlay.RecordingPauseRequested += Overlay_RecordingPauseRequested;
        _gameOverlay.VolumeChanged += Overlay_VolumeChanged;
        _gameOverlay.MuteRequested += Overlay_MuteRequested;
        _gameOverlay.HideRequested += (_, _) => HideGameOverlay();
        SourceInitialized += MainWindow_SourceInitialized;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
        SizeChanged += MainWindow_SizeChanged;
        _gameStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _gameStatusTimer.Tick += (_, _) => UpdateGameStatus();
        _gameStatusTimer.Start();
        _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _focusTimer.Tick += FocusTimer_Tick;

        AppSettings loaded;
        string? settingsError = null;
        try
        {
            loaded = SettingsStore.Load();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            loaded = new AppSettings();
            settingsError = $"Could not read settings: {error.Message}";
        }

        _settings = loaded;
        FocusMinutesBox.Text = _settings.FocusDurationMinutes.ToString();
        BreakMinutesBox.Text = _settings.BreakDurationMinutes.ToString();
        FocusCompletedCountText.Text = _settings.FocusCyclesCompleted.ToString("N0");
        _focusTimerRemaining = TimeSpan.FromMinutes(_settings.FocusDurationMinutes);
        UpdateFocusTimerDisplay();
        try
        {
            _gameSessions = _gameSessionStore.Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _gameSessionStoreAvailable = false;
            _gameSessionStoreError = error.Message;
            SessionTrackingStatusText.Text = $"Session history could not be loaded: {error.Message}";
        }
        try
        {
            _practiceLevels = _practiceLevelStore.Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _practiceLevelStoreAvailable = false;
            _practiceLevelStoreError = error.Message;
            PracticeEmptyText.Text = $"Practice tracker data could not be loaded: {error.Message}";
            PracticeEmptyState.Visibility = Visibility.Visible;
        }
        ApplyTheme(_settings.Theme, _settings.AccentColor);
        if (string.IsNullOrWhiteSpace(_settings.GeodeInstallerDirectory))
            _settings.GeodeInstallerDirectory = SettingsStore.GetDefaultGeodeInstallerDirectory();
        if (string.IsNullOrWhiteSpace(_settings.RecordingDirectory))
            _settings.RecordingDirectory = SettingsStore.GetDefaultRecordingDirectory();
        if (!Directory.Exists(_settings.GameDirectory))
            _settings.GameDirectory = GamePaths.FindGameDirectory();
        if (string.IsNullOrWhiteSpace(_settings.ModsDirectory))
            _settings.ModsDirectory = GamePaths.FindModsDirectory(_settings.GameDirectory);
        if (string.IsNullOrWhiteSpace(_settings.TexturePacksDirectory))
            _settings.TexturePacksDirectory = GamePaths.FindTexturePacksDirectory(_settings.GameDirectory);
        if (string.IsNullOrWhiteSpace(_settings.ScreenshotDirectory))
            _settings.ScreenshotDirectory = SettingsStore.GetDefaultScreenshotDirectory();

        SettingsScreenshotPathBox.Text = _settings.ScreenshotDirectory;
        SettingsGeodeInstallerPathBox.Text = _settings.GeodeInstallerDirectory;
        SettingsRecordingPathBox.Text = _settings.RecordingDirectory;
        RecordingQualitySettingBox.SelectedIndex = _settings.RecordingQuality switch
        {
            "High" => 0,
            "Small" => 2,
            _ => 1
        };
        RecordingFrameRateSettingBox.SelectedIndex = _settings.RecordingFrameRate == 30 ? 0 : 1;
        PackDirectUrlBox.Text = _settings.TexturePackDirectDownloadUrl;
        SetupGamePathBox.Text = _settings.GameDirectory;
        SetupModsPathBox.Text = _settings.ModsDirectory;
        SetupPacksPathBox.Text = _settings.TexturePacksDirectory;
        SetupScreenshotPathBox.Text = _settings.ScreenshotDirectory;
        ScreenshotFormatBox.SelectedIndex = _settings.ScreenshotFormat switch
        {
            "JPEG" => 1,
            "SVG" => 2,
            _ => 0
        };
        OverlayOpacitySlider.Value = _settings.OverlayOpacity;
        OverlayOpacityValue.Text = $"{_settings.OverlayOpacity:P0}";
        OverlayScaleSlider.Value = _settings.OverlayScale;
        OverlayScaleValue.Text = $"{_settings.OverlayScale:P0}";
        OverlayCornerBox.SelectedItem = OverlayCornerBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag?.ToString() == _settings.OverlayCorner);
        LaunchAtStartupCheckBox.IsChecked = _settings.LaunchAtStartup;
        ThemeBox.SelectedIndex = _settings.Theme switch
        {
            "Ocean" => 1,
            "Graphite" => 2,
            _ => 0
        };
        AccentColorBox.SelectedIndex = _settings.AccentColor switch
        {
            "Cyan" => 1,
            "Violet" => 2,
            "Amber" => 3,
            "Rose" => 4,
            _ => 0
        };
        OverlayHotkeyBox.SelectedIndex = _settings.OverlayHotkey switch
        {
            "F8" => 0,
            "F9" => 1,
            "F11" => 3,
            "F12" => 4,
            _ => 2
        };
        OverlayShowFpsCheckBox.IsChecked = _settings.OverlayShowFps;
        OverlayShowCpuGpuCheckBox.IsChecked = _settings.OverlayShowCpuGpu;
        OverlayShowSessionInfoCheckBox.IsChecked = _settings.OverlayShowSessionInfo;
        OverlayShowVolumeCheckBox.IsChecked = _settings.OverlayShowVolume;
        OverlayCompactCheckBox.IsChecked = _settings.OverlayCompact;
        _gameOverlay.Opacity = _settings.OverlayOpacity;
        _gameOverlay.SetScale(_settings.OverlayScale);
        _gameOverlay.SetOptions(
            _settings.OverlayShowFps,
            _settings.OverlayShowCpuGpu,
            _settings.OverlayShowSessionInfo,
            _settings.OverlayShowVolume,
            _settings.OverlayCompact,
            _settings.OverlayHotkey);
        if (_settings.OverlayShowVolume)
            UpdateOverlayVolume();

        ModsPathBox.Text = _settings.ModsDirectory;
        PacksPathBox.Text = _settings.TexturePacksDirectory;
        GamePathBox.Text = _settings.GameDirectory;
        SettingsModsPathBox.Text = _settings.ModsDirectory;
        SettingsPacksPathBox.Text = _settings.TexturePacksDirectory;
        RefreshAll(updateStatus: settingsError is null);
        UpdateSessionHistoryView();
        UpdatePracticeTrackerView();
        if (!_settings.HasCompletedSetup)
            ShowPage(SetupPage, DashboardNav);
        else if (settingsError is not null)
            SetStatus(settingsError, true);
    }

    private void DashboardNav_Click(object sender, RoutedEventArgs e) => ShowPage(DashboardPage, DashboardNav);
    private void ModsNav_Click(object sender, RoutedEventArgs e) => ShowPage(ModsPage, ModsNav);
    private async void ModDownloaderNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(ModDownloaderPage, ModDownloaderNav);
        if (!_modCatalogLoaded)
            await SearchModCatalogAsync();
    }
    private void PacksNav_Click(object sender, RoutedEventArgs e) => ShowPage(PacksPage, PacksNav);
    private void PackInstallerNav_Click(object sender, RoutedEventArgs e) =>
        ShowPage(PackInstallerPage, PackInstallerNav);
    private void ToolkitNav_Click(object sender, RoutedEventArgs e) => ShowPage(ToolkitPage, ToolkitNav);
    private async void SayoDeviceNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(SayoDevicePage, SayoDeviceNav);
        await InitializeSayoDeviceAsync();
    }
    private async void YouTubeMusicNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(YouTubeMusicPage, YouTubeMusicNav);
        await InitializeYouTubeMusicAsync();
    }
    private void ScreenshotsNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(ScreenshotsPage, ScreenshotsNav);
        RefreshScreenshotGallery();
    }
    private void SettingsNav_Click(object sender, RoutedEventArgs e) => ShowPage(SettingsPage, SettingsNav);
    private void RecordingsNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(RecordingsPage, RecordingsNav);
        RefreshRecordingLibrary();
    }

    private void PerformanceNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(PerformancePage, PerformanceNav);
        UpdateGameStatus();
    }

    private void InsightsNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(InsightsPage, InsightsNav);
        UpdateInsightsPage();
    }

    private void FocusTimerNav_Click(object sender, RoutedEventArgs e) =>
        ShowPage(FocusTimerPage, FocusTimerNav);

    private void SessionsNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(SessionsPage, SessionsNav);
        UpdateSessionHistoryView();
    }

    private void PracticeNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(PracticePage, PracticeNav);
        UpdatePracticeTrackerView();
    }

    private async Task InitializeSayoDeviceAsync()
    {
        if (_sayoDeviceInitialized || _sayoDeviceInitializing)
            return;

        _sayoDeviceInitializing = true;
        SayoDeviceStatusText.Text = "Starting the embedded browser…";
        try
        {
            var userDataFolder = GetWebView2UserDataFolder();
            Directory.CreateDirectory(userDataFolder);
            var environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: userDataFolder);
            await SayoDeviceWebView.EnsureCoreWebView2Async(environment);
            var coreWebView = SayoDeviceWebView.CoreWebView2
                ?? throw new InvalidOperationException("The embedded browser did not initialize.");
            coreWebView.NavigationStarting += SayoDevice_NavigationStarting;
            coreWebView.NavigationCompleted += SayoDevice_NavigationCompleted;
            coreWebView.HistoryChanged += SayoDevice_HistoryChanged;
            _sayoDeviceInitialized = true;
            coreWebView.Navigate("https://sayodevice.com");
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException
            or IOException or ArgumentException or System.ComponentModel.Win32Exception
            or System.Runtime.InteropServices.COMException)
        {
            SayoDeviceStatusText.Text = $"Could not start the embedded browser: {error.Message}";
        }
        finally
        {
            _sayoDeviceInitializing = false;
            UpdateSayoDeviceNavigationButtons();
        }
    }

    private static string GetWebView2UserDataFolder()
    {
        var userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DashDeck",
            "WebView2");
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
            return userDataFolder;

        var legacyUserDataFolder = $"{processPath}.WebView2";
        if (Directory.Exists(legacyUserDataFolder) && !Directory.Exists(userDataFolder))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(userDataFolder)!);
            Directory.Move(legacyUserDataFolder, userDataFolder);
        }

        return userDataFolder;
    }

    private async Task InitializeYouTubeMusicAsync()
    {
        if (_youTubeMusicInitialized || _youTubeMusicInitializing)
            return;

        _youTubeMusicInitializing = true;
        YouTubeMusicStatusText.Text = "Starting the YouTube Music player…";
        try
        {
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DashDeck", "YouTubeMusicWebView2");
            Directory.CreateDirectory(userDataFolder);
            var environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: userDataFolder);
            await YouTubeMusicWebView.EnsureCoreWebView2Async(environment);
            var coreWebView = YouTubeMusicWebView.CoreWebView2
                ?? throw new InvalidOperationException("The YouTube Music browser did not initialize.");
            coreWebView.NavigationStarting += YouTubeMusic_NavigationStarting;
            coreWebView.NavigationCompleted += YouTubeMusic_NavigationCompleted;
            coreWebView.HistoryChanged += YouTubeMusic_HistoryChanged;
            coreWebView.NewWindowRequested += YouTubeMusic_NewWindowRequested;
            _youTubeMusicInitialized = true;
            coreWebView.Navigate("https://music.youtube.com/");
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException
            or IOException or ArgumentException or System.ComponentModel.Win32Exception
            or System.Runtime.InteropServices.COMException)
        {
            YouTubeMusicStatusText.Text = $"Could not start YouTube Music: {error.Message}";
        }
        finally
        {
            _youTubeMusicInitializing = false;
            UpdateYouTubeMusicNavigationButtons();
        }
    }

    private void YouTubeMusic_NavigationStarting(
        object? sender,
        CoreWebView2NavigationStartingEventArgs e)
    {
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)
            && IsYouTubeMusicTrustedUri(uri))
        {
            YouTubeMusicStatusText.Text = "Loading YouTube Music…";
            return;
        }

        e.Cancel = true;
        YouTubeMusicStatusText.Text = "Blocked navigation outside YouTube and Google. Use Open in browser if intended.";
    }

    private void YouTubeMusic_NavigationCompleted(
        object? sender,
        CoreWebView2NavigationCompletedEventArgs e)
    {
        YouTubeMusicStatusText.Text = e.IsSuccess
            ? "YouTube Music is ready. Sign in if needed; playback follows YouTube Music account and region availability."
            : $"Could not load YouTube Music ({e.WebErrorStatus}). Check your connection or open it in your browser.";
        UpdateYouTubeMusicNavigationButtons();
    }

    private void YouTubeMusic_HistoryChanged(object? sender, object e) =>
        UpdateYouTubeMusicNavigationButtons();

    private void YouTubeMusic_NewWindowRequested(
        object? sender,
        CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)
            && IsYouTubeMusicTrustedUri(uri))
        {
            YouTubeMusicWebView.CoreWebView2?.Navigate(uri.AbsoluteUri);
            return;
        }

        YouTubeMusicStatusText.Text = "A new window outside YouTube and Google was blocked.";
    }

    private static bool IsYouTubeMusicTrustedUri(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
            return false;
        var host = uri.IdnHost;
        return host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("google.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase);
    }

    private void YouTubeMusicBack_Click(object sender, RoutedEventArgs e)
    {
        if (YouTubeMusicWebView.CoreWebView2?.CanGoBack == true)
            YouTubeMusicWebView.CoreWebView2.GoBack();
    }

    private void YouTubeMusicForward_Click(object sender, RoutedEventArgs e)
    {
        if (YouTubeMusicWebView.CoreWebView2?.CanGoForward == true)
            YouTubeMusicWebView.CoreWebView2.GoForward();
    }

    private void YouTubeMusicReload_Click(object sender, RoutedEventArgs e) =>
        YouTubeMusicWebView.CoreWebView2?.Reload();

    private void OpenYouTubeMusicInBrowser_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://music.youtube.com/")
            {
                UseShellExecute = true
            });
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException
            or System.ComponentModel.Win32Exception)
        {
            ShowError("Could not open YouTube Music in your browser", error);
        }
    }

    private void UpdateYouTubeMusicNavigationButtons()
    {
        var coreWebView = YouTubeMusicWebView.CoreWebView2;
        YouTubeMusicBackButton.IsEnabled = coreWebView?.CanGoBack == true;
        YouTubeMusicForwardButton.IsEnabled = coreWebView?.CanGoForward == true;
        YouTubeMusicReloadButton.IsEnabled = _youTubeMusicInitialized;
    }

    private void SayoDevice_NavigationStarting(
        object? sender,
        CoreWebView2NavigationStartingEventArgs e)
    {
        SayoDeviceStatusText.Text = "Loading SayoDevice…";
    }

    private void SayoDevice_NavigationCompleted(
        object? sender,
        CoreWebView2NavigationCompletedEventArgs e)
    {
        SayoDeviceStatusText.Text = e.IsSuccess
            ? "SayoDevice is ready."
            : $"Could not load SayoDevice ({e.WebErrorStatus}). Check your connection and reload.";
        UpdateSayoDeviceNavigationButtons();
    }

    private void SayoDevice_HistoryChanged(object? sender, object e) =>
        UpdateSayoDeviceNavigationButtons();

    private void SayoDeviceBack_Click(object sender, RoutedEventArgs e)
    {
        if (SayoDeviceWebView.CoreWebView2?.CanGoBack == true)
            SayoDeviceWebView.CoreWebView2.GoBack();
    }

    private void SayoDeviceForward_Click(object sender, RoutedEventArgs e)
    {
        if (SayoDeviceWebView.CoreWebView2?.CanGoForward == true)
            SayoDeviceWebView.CoreWebView2.GoForward();
    }

    private void SayoDeviceReload_Click(object sender, RoutedEventArgs e) =>
        SayoDeviceWebView.CoreWebView2?.Reload();

    private void OpenSayoDeviceInBrowser_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://sayodevice.com")
            {
                UseShellExecute = true
            });
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException
            or System.ComponentModel.Win32Exception)
        {
            ShowError("Could not open SayoDevice in your browser", error);
        }
    }

    private void UpdateSayoDeviceNavigationButtons()
    {
        var coreWebView = SayoDeviceWebView.CoreWebView2;
        SayoDeviceBackButton.IsEnabled = coreWebView?.CanGoBack == true;
        SayoDeviceForwardButton.IsEnabled = coreWebView?.CanGoForward == true;
        SayoDeviceReloadButton.IsEnabled = _sayoDeviceInitialized;
    }

    private void ToggleSayoDeviceFullscreen_Click(object sender, RoutedEventArgs e)
    {
        if (_sayoDeviceFullscreen)
        {
            ExitSayoDeviceFullscreen();
            return;
        }

        _windowStyleBeforeSayoFullscreen = WindowStyle;
        _windowStateBeforeSayoFullscreen = WindowState;
        _sidebarWidthBeforeSayoFullscreen = SidebarColumn.Width;
        _contentMarginBeforeSayoFullscreen = ContentAreaGrid.Margin;
        _sayoDeviceFullscreen = true;
        SidebarPanel.Visibility = Visibility.Collapsed;
        SidebarColumn.Width = new GridLength(0);
        ContentAreaGrid.Margin = new Thickness(0);
        SayoDeviceHeader.Visibility = Visibility.Collapsed;
        SayoDeviceToolbar.Visibility = Visibility.Collapsed;
        ExitSayoDeviceFullscreenButton.Visibility = Visibility.Visible;
        WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Maximized;
        UpdateFullscreenPageSize();
    }

    private void ExitSayoDeviceFullscreen()
    {
        if (!_sayoDeviceFullscreen)
            return;

        _sayoDeviceFullscreen = false;
        SayoDevicePage.Height = 660;
        SidebarPanel.Visibility = Visibility.Visible;
        SidebarColumn.Width = _sidebarWidthBeforeSayoFullscreen;
        ContentAreaGrid.Margin = _contentMarginBeforeSayoFullscreen;
        SayoDeviceHeader.Visibility = Visibility.Visible;
        SayoDeviceToolbar.Visibility = Visibility.Visible;
        ExitSayoDeviceFullscreenButton.Visibility = Visibility.Collapsed;
        WindowState = WindowState.Normal;
        WindowStyle = _windowStyleBeforeSayoFullscreen;
        WindowState = _windowStateBeforeSayoFullscreen;
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_sayoDeviceFullscreen)
            UpdateFullscreenPageSize();
    }

    private void UpdateFullscreenPageSize()
    {
        var height = ContentAreaGrid.ActualHeight;
        if (height > 0)
            SayoDevicePage.Height = height;
    }

    private async void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_sayoDeviceFullscreen && e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            ExitSayoDeviceFullscreen();
            return;
        }

        if (e.KeyboardDevice.Modifiers
            == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift))
        {
            if (e.Key == System.Windows.Input.Key.J)
            {
                e.Handled = true;
                ShowPage(SessionsPage, SessionsNav);
                UpdateSessionHistoryView();
            }
            else if (e.Key == System.Windows.Input.Key.L)
            {
                e.Handled = true;
                ShowPage(PracticePage, PracticeNav);
                UpdatePracticeTrackerView();
            }
            else if (e.Key == System.Windows.Input.Key.M)
            {
                e.Handled = true;
                ShowPage(YouTubeMusicPage, YouTubeMusicNav);
                await InitializeYouTubeMusicAsync();
            }
            return;
        }

        if (e.KeyboardDevice.Modifiers != System.Windows.Input.ModifierKeys.Control)
            return;

        var page = e.Key switch
        {
            System.Windows.Input.Key.D1 or System.Windows.Input.Key.NumPad1 =>
                (DashboardPage, DashboardNav),
            System.Windows.Input.Key.D2 or System.Windows.Input.Key.NumPad2 =>
                (ModsPage, ModsNav),
            System.Windows.Input.Key.D3 or System.Windows.Input.Key.NumPad3 =>
                (ModDownloaderPage, ModDownloaderNav),
            System.Windows.Input.Key.D4 or System.Windows.Input.Key.NumPad4 =>
                (PacksPage, PacksNav),
            System.Windows.Input.Key.D5 or System.Windows.Input.Key.NumPad5 =>
                (PackInstallerPage, PackInstallerNav),
            System.Windows.Input.Key.D6 or System.Windows.Input.Key.NumPad6 =>
                (ToolkitPage, ToolkitNav),
            System.Windows.Input.Key.D7 or System.Windows.Input.Key.NumPad7 =>
                (SayoDevicePage, SayoDeviceNav),
            System.Windows.Input.Key.D8 or System.Windows.Input.Key.NumPad8 =>
                (ScreenshotsPage, ScreenshotsNav),
            System.Windows.Input.Key.D9 or System.Windows.Input.Key.NumPad9 =>
                (PerformancePage, PerformanceNav),
            System.Windows.Input.Key.D0 or System.Windows.Input.Key.NumPad0 =>
                (RecordingsPage, RecordingsNav),
            System.Windows.Input.Key.OemComma => (SettingsPage, SettingsNav),
            _ => ((Grid Page, Button Button)?)null
        };
        if (page is { } selectedPage)
        {
            e.Handled = true;
            ShowPage(selectedPage.Page, selectedPage.Button);
        }
        else if (e.Key == System.Windows.Input.Key.R)
        {
            e.Handled = true;
            RefreshAll();
            SetStatus("DashDeck refreshed.");
        }
    }

    private static void ApplyTheme(string theme, string accent)
    {
        var palette = theme switch
        {
            "Ocean" => (
                Canvas: Color.FromRgb(7, 18, 27),
                Panel: Color.FromRgb(11, 33, 45),
                PanelRaised: Color.FromRgb(16, 43, 57),
                Line: Color.FromRgb(31, 65, 78),
                Muted: Color.FromRgb(147, 177, 190)),
            "Graphite" => (
                Canvas: Color.FromRgb(16, 17, 20),
                Panel: Color.FromRgb(28, 29, 34),
                PanelRaised: Color.FromRgb(39, 41, 47),
                Line: Color.FromRgb(62, 65, 73),
                Muted: Color.FromRgb(166, 170, 179)),
            _ => (
                Canvas: Color.FromRgb(11, 16, 24),
                Panel: Color.FromRgb(17, 26, 37),
                PanelRaised: Color.FromRgb(23, 34, 48),
                Line: Color.FromRgb(39, 53, 69),
                Muted: Color.FromRgb(145, 163, 181))
        };
        var accentColor = accent switch
        {
            "Cyan" => Color.FromRgb(103, 221, 255),
            "Violet" => Color.FromRgb(199, 153, 255),
            "Amber" => Color.FromRgb(255, 190, 96),
            "Rose" => Color.FromRgb(255, 132, 170),
            _ => Color.FromRgb(154, 255, 200)
        };
        var resources = Application.Current.Resources;
        resources["CanvasBrush"] = new SolidColorBrush(palette.Canvas);
        resources["PanelBrush"] = new SolidColorBrush(palette.Panel);
        resources["PanelRaisedBrush"] = new SolidColorBrush(palette.PanelRaised);
        resources["LineBrush"] = new SolidColorBrush(palette.Line);
        resources["MutedBrush"] = new SolidColorBrush(palette.Muted);
        resources["AccentBrush"] = new SolidColorBrush(accentColor);
        resources["DashboardHeroBrush"] = new LinearGradientBrush(
            Color.FromRgb(
                (byte)Math.Min(255, palette.Panel.R + accentColor.R * 0.035),
                (byte)Math.Min(255, palette.Panel.G + accentColor.G * 0.08),
                (byte)Math.Min(255, palette.Panel.B + accentColor.B * 0.045)),
            palette.PanelRaised,
            new Point(0, 0),
            new Point(1, 1));
        resources["DashboardCardBrush"] = new LinearGradientBrush(
            palette.PanelRaised,
            palette.Panel,
            new Point(0, 0),
            new Point(1, 1));
        resources["AccentDarkBrush"] = new SolidColorBrush(Color.FromRgb(
            (byte)(accentColor.R * 0.16),
            (byte)(accentColor.G * 0.16),
            (byte)(accentColor.B * 0.16)));
    }

    private void UpdateOverlayHotkey()
    {
        var virtualKey = _settings.OverlayHotkey switch
        {
            "F8" => 0x77,
            "F9" => 0x78,
            "F11" => 0x7A,
            "F12" => 0x7B,
            _ => 0x79
        };
        try
        {
            var hook = new GlobalOverlayHotkeyHook(virtualKey)
            {
                IsEnabled = () => _gameRunning
            };
            hook.HotkeyPressed += (_, _) =>
                Dispatcher.BeginInvoke(new Action(ToggleGameOverlay));
            _globalOverlayHotkey?.Dispose();
            _globalOverlayHotkey = hook;
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            SetStatus($"Could not enable the {_settings.OverlayHotkey} overlay hotkey: {error.Message}", true);
        }
    }

    private void BrowseSetupGamePath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your Geometry Dash folder", SetupGamePathBox.Text);
        if (path is null)
            return;

        SetupGamePathBox.Text = path;
        if (string.IsNullOrWhiteSpace(SetupModsPathBox.Text) || !Directory.Exists(SetupModsPathBox.Text))
            SetupModsPathBox.Text = GamePaths.FindModsDirectory(path);
        if (string.IsNullOrWhiteSpace(SetupPacksPathBox.Text) || !Directory.Exists(SetupPacksPathBox.Text))
            SetupPacksPathBox.Text = GamePaths.FindTexturePacksDirectory(path);
    }

    private void BrowseSetupModsPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your Geode mods folder", SetupModsPathBox.Text);
        if (path is not null)
            SetupModsPathBox.Text = path;
    }

    private void BrowseSetupPacksPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your Texture Loader packs folder", SetupPacksPathBox.Text);
        if (path is not null)
            SetupPacksPathBox.Text = path;
    }

    private void BrowseSetupScreenshotPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your screenshot folder", SetupScreenshotPathBox.Text);
        if (path is not null)
            SetupScreenshotPathBox.Text = path;
    }

    private void FinishSetup_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SetupGamePathBox.Text)
            && !Directory.Exists(SetupGamePathBox.Text.Trim()))
        {
            MessageBox.Show(this, "The Geometry Dash folder does not exist. Choose a valid folder or leave it blank until the game is installed.",
                "Invalid game folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(SetupModsPathBox.Text)
            || string.IsNullOrWhiteSpace(SetupPacksPathBox.Text)
            || string.IsNullOrWhiteSpace(SetupScreenshotPathBox.Text))
        {
            MessageBox.Show(this, "Choose a Geode mods folder, a texture packs folder, and a screenshot folder.",
                "Folders required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            _settings.GameDirectory = string.IsNullOrWhiteSpace(SetupGamePathBox.Text)
                ? ""
                : Path.GetFullPath(SetupGamePathBox.Text.Trim());
            _settings.ModsDirectory = Path.GetFullPath(SetupModsPathBox.Text.Trim());
            _settings.TexturePacksDirectory = Path.GetFullPath(SetupPacksPathBox.Text.Trim());
            _settings.ScreenshotDirectory = Path.GetFullPath(SetupScreenshotPathBox.Text.Trim());
            _settings.HasCompletedSetup = true;

            GamePathBox.Text = _settings.GameDirectory;
            ModsPathBox.Text = _settings.ModsDirectory;
            PacksPathBox.Text = _settings.TexturePacksDirectory;
            SettingsModsPathBox.Text = _settings.ModsDirectory;
            SettingsPacksPathBox.Text = _settings.TexturePacksDirectory;
            SettingsScreenshotPathBox.Text = _settings.ScreenshotDirectory;

            SaveCurrentSettings();
            RefreshAll();
            ShowPage(DashboardPage, DashboardNav);
            SetStatus("Setup complete—welcome to DashDeck.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            ShowError("Could not save your setup", error);
        }
    }

    private void SetupLater_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(DashboardPage, DashboardNav);
        SetStatus("Setup is not finished yet. You can restart it from Settings.");
    }

    private void RestartTour_Click(object sender, RoutedEventArgs e)
    {
        SetupGamePathBox.Text = GamePathBox.Text;
        SetupModsPathBox.Text = SettingsModsPathBox.Text;
        SetupPacksPathBox.Text = SettingsPacksPathBox.Text;
        SetupScreenshotPathBox.Text = SettingsScreenshotPathBox.Text;
        try
        {
            _settings.HasCompletedSetup = false;
            SaveCurrentSettings();
            ShowPage(SetupPage, DashboardNav);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _settings.HasCompletedSetup = true;
            ShowError("Could not restart the setup tour", error);
        }
    }

    private bool RefreshModProfiles()
    {
        var selectedId = ModProfilesBox.SelectedValue as string;
        try
        {
            ModProfilesBox.ItemsSource = _modProfileStore.GetProfiles();
            if (selectedId is not null)
                ModProfilesBox.SelectedValue = selectedId;
            if (ModProfilesBox.SelectedIndex < 0 && ModProfilesBox.Items.Count > 0)
                ModProfilesBox.SelectedIndex = 0;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ModProfilesBox.ItemsSource = Array.Empty<ModProfile>();
            SetStatus($"Could not load mod profiles: {error.Message}", true);
            return false;
        }
    }

    private void SaveModProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = Microsoft.VisualBasic.Interaction.InputBox(
            "Enter a name for this mod setup:", "Save mod profile").Trim();
        if (name.Length == 0)
            return;

        try
        {
            var profile = _modProfileStore.Create(name, _settings.ModsDirectory);
            RefreshModProfiles();
            ModProfilesBox.SelectedValue = profile.Id;
            SetStatus($"Saved mod profile \"{profile.Name}\" with {profile.ModCount} package(s).");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            ShowError("Could not save mod profile", error);
        }
    }

    private void ApplyModProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ModProfilesBox.SelectedItem is not ModProfile profile)
        {
            SetStatus("Save or select a mod profile first.", true);
            return;
        }

        var answer = MessageBox.Show(this,
            $"Replace the .geode packages in the configured mods folder with \"{profile.Name}\"?\n\n" +
            "Other files and data folders will be left untouched. Restart Geometry Dash for the changes to take effect.",
            "Apply mod profile", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
            return;

        try
        {
            _modProfileStore.Apply(profile, _settings.ModsDirectory);
            RefreshAll();
            SetStatus($"Applied mod profile \"{profile.Name}\". Restart Geometry Dash to load it.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AggregateException)
        {
            ShowError("Could not apply mod profile", error);
        }
    }

    private void DeleteModProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ModProfilesBox.SelectedItem is not ModProfile profile)
        {
            SetStatus("Select a mod profile first.", true);
            return;
        }

        if (MessageBox.Show(this, $"Delete the saved profile \"{profile.Name}\"?",
            "Delete mod profile", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            _modProfileStore.Delete(profile);
            RefreshModProfiles();
            SetStatus($"Deleted mod profile \"{profile.Name}\".");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("Could not delete mod profile", error);
        }
    }

    private async void CheckModUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_modUpdateCheckBusy || _modInstallBusy)
            return;

        var installedMods = GetModItems()
            .Where(item => !item.IsDirectory
                && Path.GetExtension(item.Name).Equals(".geode", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        _availableModUpdates = [];
        ModUpdatesList.ItemsSource = _availableModUpdates;
        if (installedMods.Length == 0)
        {
            ToolkitStatusText.Text = "No .geode packages found in the configured mods folder.";
            return;
        }

        _modUpdateCheckBusy = true;
        CheckModUpdatesButton.IsEnabled = false;
        var unsupported = new List<string>();
        try
        {
            for (var index = 0; index < installedMods.Length; index++)
            {
                var installed = installedMods[index];
                ToolkitStatusText.Text = $"Checking {index + 1} of {installedMods.Length}: {installed.Name}";
                var installedVersion = ReadInstalledModVersion(installed.FullPath);
                if (installedVersion is null)
                {
                    unsupported.Add(installed.Name);
                    continue;
                }

                var id = Path.GetFileNameWithoutExtension(installed.Name);
                var (results, _) = await _geodeModService.SearchAsync(id, 1, CancellationToken.None);
                var latest = results.FirstOrDefault(mod => mod.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (latest is not null && IsNewerModVersion(installedVersion, latest.Version))
                    _availableModUpdates.Add(new ModUpdate(installedVersion, latest));
            }

            ModUpdatesList.ItemsSource = null;
            ModUpdatesList.ItemsSource = _availableModUpdates.ToArray();
            ToolkitStatusText.Text = _availableModUpdates.Count == 0
                ? $"All comparable packages are up to date.{FormatSkippedMods(unsupported)}"
                : $"Found {_availableModUpdates.Count} update(s). Updating replaces the package; restart Geometry Dash afterward."
                    + FormatSkippedMods(unsupported);
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            or InvalidDataException or JsonException or OperationCanceledException)
        {
            ToolkitStatusText.Text = $"Could not finish the mod update check: {error.Message}";
        }
        finally
        {
            _modUpdateCheckBusy = false;
            CheckModUpdatesButton.IsEnabled = true;
        }
    }

    private static string? ReadInstalledModVersion(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var metadata = archive.GetEntry("mod.json");
        if (metadata is null)
            return null;

        using var stream = metadata.Open();
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.TryGetProperty("version", out var version)
            && version.ValueKind == JsonValueKind.String
            ? version.GetString()
            : null;
    }

    private static bool IsNewerModVersion(string installed, string latest)
    {
        static Version? ParseCore(string value)
        {
            var core = value.Split('-', '+')[0];
            return Version.TryParse(core, out var version) ? version : null;
        }

        var installedCore = ParseCore(installed);
        var latestCore = ParseCore(latest);
        if (installedCore is null || latestCore is null)
            return false;
        var comparison = latestCore.CompareTo(installedCore);
        if (comparison != 0)
            return comparison > 0;

        var installedIsPreview = installed.Contains('-', StringComparison.Ordinal);
        var latestIsPreview = latest.Contains('-', StringComparison.Ordinal);
        return installedIsPreview && !latestIsPreview;
    }

    private static string FormatSkippedMods(IReadOnlyCollection<string> unsupported) =>
        unsupported.Count == 0
            ? ""
            : $" {unsupported.Count} package(s) could not be version-checked: {string.Join(", ", unsupported.Take(5))}"
                + (unsupported.Count > 5 ? ", …" : "") + ".";

    private void ExportTexturePacks_Click(object sender, RoutedEventArgs e)
    {
        var selected = PacksList.SelectedItems.Cast<ManagedItem>().ToArray();
        if (selected.Length == 0)
        {
            ToolkitStatusText.Text = "Select one or more packs on the Texture Packs page first.";
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Back up selected texture packs",
            FileName = $"DashDeck-TexturePacks-{DateTime.Now:yyyyMMdd}.zip",
            Filter = "DashDeck texture pack backup (*.zip)|*.zip",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            _texturePackBackupService.Export(selected, dialog.FileName);
            ToolkitStatusText.Text = $"Backed up {selected.Length} texture pack(s) to {dialog.FileName}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidDataException)
        {
            ShowError("Could not back up texture packs", error);
        }
    }

    private void ImportTexturePacks_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Restore a DashDeck texture pack backup",
            Filter = "ZIP backups (*.zip)|*.zip"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var count = _texturePackBackupService.Import(dialog.FileName, _settings.TexturePacksDirectory);
            RefreshAll(updateStatus: false);
            ToolkitStatusText.Text = $"Restored {count} texture pack(s).";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidDataException or NotSupportedException)
        {
            ShowError("Could not restore texture packs", error);
        }
    }

    private void RunGeodeDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var gamePath = _settings.GameDirectory;
        var modsPath = _settings.ModsDirectory;
        var packsPath = _settings.TexturePacksDirectory;
        var gameExe = Path.Combine(gamePath, "GeometryDash.exe");
        var geodeDll = Path.Combine(gamePath, "Geode.dll");
        var geodeUninstaller = Path.Combine(gamePath, "GeodeUninstaller.exe");
        var curlExe = Path.Combine(Environment.SystemDirectory, "curl.exe");
        var gameRunning = Process.GetProcessesByName("GeometryDash");
        var runningCount = gameRunning.Length;
        foreach (var process in gameRunning)
            process.Dispose();

        GeodeDiagnosticsText.Text = string.Join(Environment.NewLine,
            $"Geometry Dash: {FormatDiagnostic(File.Exists(gameExe), gamePath)}",
            $"Geode loader: {FormatDiagnostic(File.Exists(geodeDll), geodeDll)}",
            $"Geode uninstaller: {FormatDiagnostic(File.Exists(geodeUninstaller), geodeUninstaller)}",
            $"Game process: {(runningCount > 0 ? $"running ({runningCount})" : "not running")}",
            $"Mods folder: {FormatDiagnostic(Directory.Exists(modsPath), modsPath)}",
            $"Texture packs folder: {FormatDiagnostic(Directory.Exists(packsPath), packsPath)}",
            $"curl.exe: {FormatDiagnostic(File.Exists(curlExe), curlExe)}");
        ToolkitStatusText.Text = "Diagnostics completed. No files were changed.";
    }

    private static string FormatDiagnostic(bool exists, string path) =>
        $"{(exists ? "OK" : "Missing")} — {path}";

    private void ExportModProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ModProfilesBox.SelectedItem is not ModProfile profile)
        {
            SetStatus("Select a mod profile to export.", true);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export mod profile backup",
            FileName = $"{profile.Name}.dashdeck-profile.zip",
            Filter = "DashDeck mod profile (*.dashdeck-profile.zip)|*.dashdeck-profile.zip|ZIP archive (*.zip)|*.zip",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            _modProfileStore.Export(profile, dialog.FileName);
            SetStatus($"Exported mod profile backup to {dialog.FileName}.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("Could not export mod profile", error);
        }
    }

    private void ImportModProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import mod profile backup",
            Filter = "DashDeck mod profile (*.dashdeck-profile.zip;*.zip)|*.dashdeck-profile.zip;*.zip"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var profile = _modProfileStore.Import(dialog.FileName);
            RefreshModProfiles();
            ModProfilesBox.SelectedValue = profile.Id;
            SetStatus($"Imported mod profile \"{profile.Name}\" with {profile.ModCount} package(s).");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or JsonException or NotSupportedException)
        {
            ShowError("Could not import mod profile", error);
        }
    }

    private void ShowPage(Grid page, Button activeButton)
    {
        SetupPage.Visibility = Visibility.Collapsed;
        DashboardPage.Visibility = Visibility.Collapsed;
        ModsPage.Visibility = Visibility.Collapsed;
        ModDownloaderPage.Visibility = Visibility.Collapsed;
        PacksPage.Visibility = Visibility.Collapsed;
        PackInstallerPage.Visibility = Visibility.Collapsed;
        ToolkitPage.Visibility = Visibility.Collapsed;
        SayoDevicePage.Visibility = Visibility.Collapsed;
        YouTubeMusicPage.Visibility = Visibility.Collapsed;
        ScreenshotsPage.Visibility = Visibility.Collapsed;
        RecordingsPage.Visibility = Visibility.Collapsed;
        PerformancePage.Visibility = Visibility.Collapsed;
        InsightsPage.Visibility = Visibility.Collapsed;
        FocusTimerPage.Visibility = Visibility.Collapsed;
        SessionsPage.Visibility = Visibility.Collapsed;
        PracticePage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        DashboardNav.Background = Brushes.Transparent;
        ModsNav.Background = Brushes.Transparent;
        ModDownloaderNav.Background = Brushes.Transparent;
        PacksNav.Background = Brushes.Transparent;
        PackInstallerNav.Background = Brushes.Transparent;
        ToolkitNav.Background = Brushes.Transparent;
        SayoDeviceNav.Background = Brushes.Transparent;
        YouTubeMusicNav.Background = Brushes.Transparent;
        ScreenshotsNav.Background = Brushes.Transparent;
        SettingsNav.Background = Brushes.Transparent;
        RecordingsNav.Background = Brushes.Transparent;
        PerformanceNav.Background = Brushes.Transparent;
        InsightsNav.Background = Brushes.Transparent;
        FocusTimerNav.Background = Brushes.Transparent;
        SessionsNav.Background = Brushes.Transparent;
        PracticeNav.Background = Brushes.Transparent;
        page.Visibility = Visibility.Visible;
        activeButton.Background = new SolidColorBrush(Color.FromRgb(27, 43, 52));
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshAll();

    private void ModLibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateModLibraryView();
    }

    private void ModLibrarySortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateModLibraryView();
    }

    private void PackLibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            UpdatePackLibraryView();
    }

    private void PackLibraryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            UpdatePackLibraryView();
    }

    private async void ModSearchButton_Click(object sender, RoutedEventArgs e) =>
        await SearchModCatalogAsync();

    private async void ModPreviousPage_Click(object sender, RoutedEventArgs e) =>
        await LoadModCatalogPageAsync(_modCatalogPage - 1);

    private async void ModNextPage_Click(object sender, RoutedEventArgs e) =>
        await LoadModCatalogPageAsync(_modCatalogPage + 1);

    private async void ModSearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            await SearchModCatalogAsync();
        }
    }

    private async Task SearchModCatalogAsync()
    {
        if (_modCatalogBusy || _modInstallBusy)
            return;

        _modCatalogQuery = ModSearchBox.Text.Trim();
        _modCatalogLoaded = false;
        _modCatalogPage = 0;
        _modCatalogTotalCount = 0;
        _catalogMods = [];
        ModCatalogList.ItemsSource = _catalogMods;
        ModPageText.Text = "";
        await LoadModCatalogPageAsync(1);
    }

    private async Task LoadModCatalogPageAsync(int page)
    {
        var totalPages = Math.Max(1, (int)Math.Ceiling(_modCatalogTotalCount / (double)ModCatalogPageSize));
        if (_modCatalogBusy || _modInstallBusy || page < 1
            || (_modCatalogTotalCount > 0 && page > totalPages)
            || (page == _modCatalogPage && _modCatalogLoaded))
            return;

        _modSearchCancellation?.Cancel();
        _modSearchCancellation?.Dispose();
        _modSearchCancellation = new CancellationTokenSource();
        var cancellationToken = _modSearchCancellation.Token;
        _modCatalogBusy = true;
        ModSearchButton.IsEnabled = false;
        ModPreviousPageButton.IsEnabled = false;
        ModNextPageButton.IsEnabled = false;
        ModCatalogStatusText.Text = "Searching the official Geode catalog…";
        ModCatalogEmptyText.Text = "Searching the official Geode mod catalog…";
        ModCatalogEmptyState.Visibility = Visibility.Visible;
        try
        {
            var (results, totalCount) = await _geodeModService.SearchAsync(
                _modCatalogQuery, page, cancellationToken);
            foreach (var mod in results)
                mod.IsInstalled = File.Exists(Path.Combine(_settings.ModsDirectory, $"{mod.Id}.geode"));
            _catalogMods = results.ToList();
            ModCatalogList.ItemsSource = _catalogMods;
            _modCatalogPage = page;
            _modCatalogTotalCount = totalCount;
            _modCatalogLoaded = true;
            ModCatalogEmptyState.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ModCatalogEmptyText.Text = "No Windows-compatible mods found. Try a different search.";
            totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)ModCatalogPageSize));
            ModPageText.Text = $"{page} / {totalPages}";
            ModPreviousPageButton.IsEnabled = page > 1;
            ModNextPageButton.IsEnabled = page < totalPages;
            ModCatalogStatusText.Text = $"Showing {results.Count} Windows-compatible mod(s) on page {page} of {totalPages} ({totalCount:N0} catalog entries). Restart Geometry Dash after installing.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            or InvalidDataException or JsonException or OperationCanceledException)
        {
            ModCatalogEmptyText.Text = "Could not load mods. Check your connection and try again.";
            ModCatalogEmptyState.Visibility = Visibility.Visible;
            ModCatalogStatusText.Text = $"Could not load Geode mods: {error.Message}";
        }
        finally
        {
            _modCatalogBusy = false;
            ModSearchButton.IsEnabled = true;
            if (_modCatalogLoaded)
            {
                ModPreviousPageButton.IsEnabled = _modCatalogPage > 1;
                ModNextPageButton.IsEnabled = _modCatalogPage
                    < Math.Max(1, (int)Math.Ceiling(_modCatalogTotalCount / (double)ModCatalogPageSize));
            }
        }
    }

    private void RefreshAll(bool updateStatus = true)
    {
        UpdateGameToggleButton();
        ModsPathBox.Text = _settings.ModsDirectory;
        PacksPathBox.Text = _settings.TexturePacksDirectory;
        var geodeInstalled = !string.IsNullOrWhiteSpace(_settings.GameDirectory)
            && File.Exists(Path.Combine(_settings.GameDirectory, "Geode.dll"));
        GeodeStatusText.Text = geodeInstalled ? "Geode is installed" : "Geode is not installed";
        GeodeBadge.Text = geodeInstalled ? "READY" : "NOT DETECTED";
        GeodeBadge.Foreground = geodeInstalled
            ? new SolidColorBrush(Color.FromRgb(154, 255, 200))
            : new SolidColorBrush(Color.FromRgb(255, 183, 132));
        GeodePathSummary.Text = string.IsNullOrWhiteSpace(_settings.GameDirectory)
            ? "Select your Geometry Dash folder in Settings."
            : _settings.GameDirectory;
        UninstallGeodeButton.IsEnabled = !string.IsNullOrWhiteSpace(_settings.GameDirectory)
            && File.Exists(Path.Combine(_settings.GameDirectory, "GeodeUninstaller.exe"));
        var healthItems = new[]
        {
            !string.IsNullOrWhiteSpace(_settings.GameDirectory) && File.Exists(Path.Combine(_settings.GameDirectory, "GeometryDash.exe")),
            !string.IsNullOrWhiteSpace(_settings.ModsDirectory),
            !string.IsNullOrWhiteSpace(_settings.TexturePacksDirectory),
            !string.IsNullOrWhiteSpace(_settings.ScreenshotDirectory)
        };
        SetupHealthText.Text = $"{healthItems.Count(ready => ready)}/{healthItems.Length} locations ready  •  "
            + (geodeInstalled ? "Geode installed" : "Geode not detected");

        var hasReadError = false;
        try
        {
            _modItems = GetModItems();
            ModCountText.Text = _modItems.Count.ToString();
            UpdateModLibraryView();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _modItems = [];
            ModsList.ItemsSource = Array.Empty<ManagedItem>();
            ModCountText.Text = "—";
            ModLibraryCountText.Text = "—";
            ModsEmptyText.Text = $"Could not read this folder: {error.Message}";
            ModsEmptyText.Visibility = Visibility.Visible;
            SetStatus($"Could not read mods folder: {error.Message}", true);
            hasReadError = true;
        }

        try
        {
            _packItems = GetPackItems();
            PackCountText.Text = _packItems.Count.ToString();
            UpdatePackLibraryView();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _packItems = [];
            PacksList.ItemsSource = Array.Empty<ManagedItem>();
            PackCountText.Text = "—";
            PackLibraryCountText.Text = "—";
            PacksEmptyText.Text = $"Could not read this folder: {error.Message}";
            PacksEmptyText.Visibility = Visibility.Visible;
            SetStatus($"Could not read texture packs folder: {error.Message}", true);
            hasReadError = true;
        }

        hasReadError |= !RefreshModProfiles();
        if (updateStatus && !hasReadError)
            SetStatus("Ready");
    }

    private void UpdateModLibraryView()
    {
        var query = ModLibrarySearchBox.Text.Trim();
        IEnumerable<ManagedItem> filtered = _modItems.Where(item =>
            item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileNameWithoutExtension(item.Name).Contains(query, StringComparison.OrdinalIgnoreCase));
        filtered = ModLibrarySortBox.SelectedIndex == 1
            ? filtered.OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase)
            : filtered.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
        var result = filtered.ToArray();
        ModsList.ItemsSource = result;
        ModLibraryCountText.Text = $"{result.Length} / {_modItems.Count}";
        ModsEmptyText.Text = _modItems.Count == 0
            ? "No mods found. Install a .geode package to get started."
            : "No installed mods match this filter.";
        ModsEmptyText.Visibility = result.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePackLibraryView()
    {
        var query = PackLibrarySearchBox.Text.Trim();
        IEnumerable<ManagedItem> filtered = _packItems.Where(item =>
            item.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        filtered = PackLibraryStateBox.SelectedIndex switch
        {
            1 => filtered.Where(item => item.IsEnabled),
            2 => filtered.Where(item => !item.IsEnabled),
            _ => filtered
        };
        filtered = PackLibrarySortBox.SelectedIndex == 1
            ? filtered.OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase)
            : filtered.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
        var result = filtered.ToArray();
        PacksList.ItemsSource = result;
        PackLibraryCountText.Text = $"{result.Length} / {_packItems.Count}";
        PacksEmptyText.Text = _packItems.Count == 0
            ? "No packs found. Add a texture pack folder or ZIP."
            : "No texture packs match these filters.";
        PacksEmptyText.Visibility = result.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectFilteredMods_Click(object sender, RoutedEventArgs e)
    {
        ModsList.SelectAll();
        SetStatus($"Selected {ModsList.SelectedItems.Count} mod(s) in the current view.");
    }

    private void ClearModFilter_Click(object sender, RoutedEventArgs e) =>
        ModLibrarySearchBox.Clear();

    private void ShowSelectedMods_Click(object sender, RoutedEventArgs e) =>
        ShowSelectedInExplorer(ModsList.SelectedItems.Cast<ManagedItem>().Select(item => item.FullPath));

    private void CopySelectedModPaths_Click(object sender, RoutedEventArgs e) =>
        CopyPathsToClipboard(ModsList.SelectedItems.Cast<ManagedItem>().Select(item => item.FullPath));

    private void SelectFilteredPacks_Click(object sender, RoutedEventArgs e)
    {
        PacksList.SelectAll();
        SetStatus($"Selected {PacksList.SelectedItems.Count} texture pack(s) in the current view.");
    }

    private void ClearPackFilters_Click(object sender, RoutedEventArgs e)
    {
        PackLibrarySearchBox.Clear();
        PackLibraryStateBox.SelectedIndex = 0;
        PackLibrarySortBox.SelectedIndex = 0;
    }

    private void ShowSelectedPacks_Click(object sender, RoutedEventArgs e) =>
        ShowSelectedInExplorer(PacksList.SelectedItems.Cast<ManagedItem>().Select(item => item.FullPath));

    private void CopySelectedPackPaths_Click(object sender, RoutedEventArgs e) =>
        CopyPathsToClipboard(PacksList.SelectedItems.Cast<ManagedItem>().Select(item => item.FullPath));

    private void ResetPerformancePeaks_Click(object sender, RoutedEventArgs e)
    {
        _peakCpuPercent = null;
        _peakGpuPercent = null;
        _peakMemoryBytes = null;
        PerformanceCpuPeakText.Text = "Peak —";
        PerformanceGpuPeakText.Text = "Peak —";
        PerformanceMemoryPeakText.Text = "Peak —";
        SetStatus("Performance peaks reset.");
    }

    private void PerformanceHistoryCanvas_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RenderPerformanceHistory();

    private void UpdatePerformanceMetrics(GameMetrics metrics)
    {
        PerformanceGameStatusText.Text = "Geometry Dash running";
        PerformanceSessionText.Text = metrics.StartedAt is DateTime startedAt
            ? $"Session {FormatDuration(DateTime.Now - startedAt)}"
            : "Session time unavailable";
        PerformanceCpuText.Text = FormatPercent(metrics.CpuPercent);
        PerformanceGpuText.Text = FormatPercent(metrics.GpuPercent);
        PerformanceMemoryText.Text = metrics.MemoryBytes is long memory
            ? FormatByteSize(memory)
            : "—";
        PerformanceDisplayText.Text = metrics.FramesPerSecond is double refreshRate
            ? $"{refreshRate:0.#} Hz"
            : "—";
        PerformanceFrameTimeText.Text = metrics.FrameTimeMilliseconds is double frameTime
            ? $"{frameTime:0.##} ms / frame"
            : "—";

        if (metrics.CpuPercent is double cpu)
            _peakCpuPercent = Math.Max(_peakCpuPercent ?? 0, cpu);
        if (metrics.GpuPercent is double gpu)
            _peakGpuPercent = Math.Max(_peakGpuPercent ?? 0, gpu);
        if (metrics.MemoryBytes is long memoryBytes)
            _peakMemoryBytes = Math.Max(_peakMemoryBytes ?? 0, memoryBytes);
        PerformanceCpuPeakText.Text = _peakCpuPercent is double peakCpu
            ? $"Peak {peakCpu:0}%"
            : "Peak —";
        PerformanceGpuPeakText.Text = _peakGpuPercent is double peakGpu
            ? $"Peak {peakGpu:0}%"
            : "Peak —";
        PerformanceMemoryPeakText.Text = _peakMemoryBytes is long peakMemory
            ? $"Peak {FormatByteSize(peakMemory)}"
            : "Peak —";

        if (metrics.CpuPercent is double cpuSample && metrics.GpuPercent is double gpuSample)
        {
            _performanceHistory.Enqueue((cpuSample, gpuSample));
            while (_performanceHistory.Count > 60)
                _performanceHistory.Dequeue();
        }
        RenderPerformanceHistory();
        PerformanceMetricStatusText.Text = metrics.Error
            ?? "Live process measurements update every two seconds.";
    }

    private void SetPerformanceNotRunning()
    {
        PerformanceGameStatusText.Text = "Not running";
        PerformanceSessionText.Text = "No active session";
        PerformanceCpuText.Text = "—";
        PerformanceGpuText.Text = "—";
        PerformanceMemoryText.Text = "—";
        PerformanceDisplayText.Text = "—";
        PerformanceFrameTimeText.Text = "—";
        PerformanceMetricStatusText.Text = "Open Geometry Dash to start collecting performance samples.";
    }

    private void CompleteActiveGameSession(DateTime endedAt)
    {
        if (_activeGameSessionStartedAt is not DateTime startedAt)
            return;

        _activeGameSessionStartedAt = null;
        if (endedAt < startedAt)
            endedAt = startedAt;
        _gameSessions.Insert(0, new GameSessionEntry(Guid.NewGuid(), startedAt, endedAt));
        if (_gameSessionStoreAvailable)
        {
            try
            {
                _gameSessionStore.Save(_gameSessions);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                _gameSessionStoreError = error.Message;
                SessionTrackingStatusText.Text = $"Could not save session history: {error.Message}";
                SetStatus($"Could not save game session history: {error.Message}", true);
            }
        }
        if (SessionsPage.Visibility == Visibility.Visible)
            UpdateSessionHistoryView();
        if (InsightsPage.Visibility == Visibility.Visible)
            UpdateInsightsPage();
    }

    private void RefreshSessions_Click(object sender, RoutedEventArgs e) =>
        UpdateSessionHistoryView();

    private void SessionSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateSessionHistoryView();
    }

    private void SessionSortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateSessionHistoryView();
    }

    private void UpdateSessionHistoryView()
    {
        var query = SessionSearchBox.Text.Trim();
        IEnumerable<GameSessionEntry> filtered = _gameSessions.Where(session =>
            session.StartedAt.ToString("g", System.Globalization.CultureInfo.CurrentCulture)
                .Contains(query, StringComparison.OrdinalIgnoreCase)
            || session.StartedAt.ToString("D", System.Globalization.CultureInfo.CurrentCulture)
                .Contains(query, StringComparison.OrdinalIgnoreCase));
        filtered = SessionSortBox.SelectedIndex switch
        {
            1 => filtered.OrderBy(session => session.StartedAt),
            2 => filtered.OrderByDescending(session => session.Duration),
            _ => filtered.OrderByDescending(session => session.StartedAt)
        };
        var visible = filtered.ToArray();
        SessionHistoryList.ItemsSource = visible;
        var totalSeconds = _gameSessions.Sum(session => session.Duration.TotalSeconds);
        var averageSeconds = _gameSessions.Count == 0 ? 0 : totalSeconds / _gameSessions.Count;
        var longest = _gameSessions.Count == 0
            ? TimeSpan.Zero
            : _gameSessions.Max(session => session.Duration);
        SessionCountText.Text = _gameSessions.Count.ToString("N0");
        SessionTotalTimeText.Text = FormatDuration(TimeSpan.FromSeconds(totalSeconds));
        SessionAverageText.Text = FormatDuration(TimeSpan.FromSeconds(averageSeconds));
        SessionLongestText.Text = FormatDuration(longest);
        SessionEmptyText.Text = _gameSessions.Count == 0
            ? "No completed sessions yet. Keep DashDeck open while you play."
            : "No sessions match that search.";
        SessionEmptyState.Visibility = visible.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        SessionTrackingStatusText.Text = _gameSessionStoreError is not null
            ? $"Session history storage error: {_gameSessionStoreError}"
            : _activeGameSessionStartedAt is DateTime startedAt
                ? $"Tracking active session since {startedAt:g}. The session is saved when Geometry Dash closes."
                : "Session tracking runs locally while DashDeck is open.";
    }

    private void ClearSessions_Click(object sender, RoutedEventArgs e)
    {
        if (_gameSessions.Count == 0)
        {
            SetStatus("There is no completed session history to clear.");
            return;
        }
        if (!_gameSessionStoreAvailable)
        {
            SetStatus("Session history could not be loaded, so it cannot be safely cleared.", true);
            return;
        }
        if (MessageBox.Show(this,
                "Clear all completed session history? An active session will still be saved when it ends.",
                "Clear session history", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var previousSessions = _gameSessions;
        _gameSessions = [];
        try
        {
            _gameSessionStore.Save(_gameSessions);
            _gameSessionStoreError = null;
            UpdateSessionHistoryView();
            if (InsightsPage.Visibility == Visibility.Visible)
                UpdateInsightsPage();
            SetStatus("Session history cleared.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _gameSessions = previousSessions;
            _gameSessionStoreError = error.Message;
            UpdateSessionHistoryView();
            if (InsightsPage.Visibility == Visibility.Visible)
                UpdateInsightsPage();
            ShowError("Could not clear session history", error);
        }
    }

    private void ExportSessions_Click(object sender, RoutedEventArgs e)
    {
        if (_gameSessions.Count == 0)
        {
            SetStatus("There is no session history to export.", true);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export game session history",
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"DashDeck-Sessions-{DateTime.Now:yyyyMMdd}.csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var rows = new List<string>
            {
                "Started,Ended,DurationSeconds"
            };
            rows.AddRange(_gameSessions.OrderBy(session => session.StartedAt).Select(session =>
                $"{EscapeCsvField(session.StartedAt.ToString("O"))},"
                + $"{EscapeCsvField(session.EndedAt.ToString("O"))},"
                + session.Duration.TotalSeconds.ToString("0.##",
                    System.Globalization.CultureInfo.InvariantCulture)));
            File.WriteAllText(dialog.FileName, string.Join(Environment.NewLine, rows),
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            SetStatus($"Exported {_gameSessions.Count} game session(s).");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("Could not export session history", error);
        }
    }

    private void InsightsPeriodBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateInsightsPage();
    }

    private void InsightsChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsLoaded && InsightsPage.Visibility == Visibility.Visible)
            DrawInsightsChart();
    }

    private void UpdateInsightsPage()
    {
        var today = DateTime.Today;
        var periodIndex = InsightsPeriodBox.SelectedIndex;
        var periodDays = periodIndex switch
        {
            0 => 7,
            1 => 30,
            _ => 0
        };
        var start = periodDays == 0
            ? _gameSessions.Count == 0 ? today : _gameSessions.Min(session => session.StartedAt.Date)
            : today.AddDays(1 - periodDays);
        var end = today.AddDays(1);
        var periodSessions = _gameSessions
            .Where(session => session.StartedAt >= start && session.StartedAt < end)
            .ToArray();
        var total = TimeSpan.FromTicks(periodSessions.Sum(session => session.Duration.Ticks));
        var average = periodSessions.Length == 0
            ? TimeSpan.Zero
            : TimeSpan.FromTicks(total.Ticks / periodSessions.Length);
        var activeDays = periodSessions.Select(session => session.StartedAt.Date).Distinct().Count();

        InsightPlaytimeText.Text = FormatDuration(total);
        InsightSessionCountText.Text = periodSessions.Length.ToString("N0");
        InsightAverageText.Text = FormatDuration(average);
        InsightActiveDaysText.Text = activeDays.ToString("N0");
        InsightBestDayText.Text = periodSessions.Length == 0
            ? "—"
            : periodSessions.GroupBy(session => session.StartedAt.DayOfWeek)
                .OrderByDescending(group => group.Sum(session => session.Duration.Ticks))
                .Select(group => group.Key.ToString())
                .First();
        InsightPracticeAverageText.Text = _practiceLevels.Count == 0
            ? "—"
            : $"{_practiceLevels.Average(level => level.BestPercent):0.#}%";
        InsightCompletedLevelsText.Text = _practiceLevels.Count(level => level.IsCompleted).ToString("N0");

        if (periodDays == 0)
        {
            InsightChangeText.Text = "All time";
        }
        else
        {
            var previousStart = start.AddDays(-periodDays);
            var previousTotal = _gameSessions
                .Where(session => session.StartedAt >= previousStart && session.StartedAt < start)
                .Sum(session => session.Duration.Ticks);
            InsightChangeText.Text = previousTotal == 0
                ? total.Ticks == 0 ? "—" : "New this period"
                : $"{(double)(total.Ticks - previousTotal) / previousTotal:+0%;-0%;0%}";
        }

        InsightsStatusText.Text = _gameSessionStoreError is not null
            ? $"Session history storage error: {_gameSessionStoreError}"
            : _gameSessionStoreAvailable
                ? $"Showing {periodSessions.Length:N0} completed session(s). Tracking works while DashDeck is open; data stays on this PC."
                : "Session history could not be loaded, so these playtime insights may be incomplete.";
        DrawInsightsChart();
    }

    private void DrawInsightsChart()
    {
        var width = InsightsChartCanvas.ActualWidth;
        var height = InsightsChartCanvas.ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        InsightsChartCanvas.Children.Clear();
        var days = Enumerable.Range(0, 14)
            .Select(offset => DateTime.Today.AddDays(offset - 13))
            .ToArray();
        var values = days.Select(day => _gameSessions
                .Where(session => session.StartedAt.Date == day)
                .Sum(session => session.Duration.TotalHours))
            .ToArray();
        var maxHours = Math.Max(1, values.Max());
        const double left = 8;
        const double right = 8;
        const double top = 14;
        const double bottomMargin = 25;
        var plotHeight = Math.Max(1, height - top - bottomMargin);
        var plotWidth = Math.Max(1, width - left - right);
        for (var index = 0; index <= 4; index++)
        {
            var y = top + plotHeight * index / 4;
            InsightsChartCanvas.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = left,
                X2 = width - right,
                Y1 = y,
                Y2 = y,
                Stroke = new SolidColorBrush(Color.FromRgb(45, 59, 71)),
                StrokeThickness = 1
            });
        }

        var slotWidth = plotWidth / days.Length;
        var barWidth = Math.Max(4, slotWidth * 0.56);
        var accent = (Brush)FindResource("AccentBrush");
        for (var index = 0; index < days.Length; index++)
        {
            var barHeight = plotHeight * values[index] / maxHours;
            if (barHeight > 0)
            {
                var bar = new System.Windows.Shapes.Rectangle
                {
                    Width = barWidth,
                    Height = Math.Max(2, barHeight),
                    RadiusX = 3,
                    RadiusY = 3,
                    Fill = accent,
                    ToolTip = $"{days[index]:dddd, MMM d}: {FormatDuration(TimeSpan.FromHours(values[index]))}"
                };
                Canvas.SetLeft(bar, left + slotWidth * index + (slotWidth - barWidth) / 2);
                Canvas.SetTop(bar, top + plotHeight - bar.Height);
                InsightsChartCanvas.Children.Add(bar);
            }

            var label = new TextBlock
            {
                Text = days[index].ToString("M/d"),
                Width = slotWidth,
                TextAlignment = TextAlignment.Center,
                FontSize = 9,
                Foreground = (Brush)FindResource("MutedBrush")
            };
            Canvas.SetLeft(label, left + slotWidth * index);
            Canvas.SetTop(label, top + plotHeight + 5);
            InsightsChartCanvas.Children.Add(label);
        }
    }

    private void ExportInsights_Click(object sender, RoutedEventArgs e)
    {
        var startDate = InsightsPeriodBox.SelectedIndex switch
        {
            0 => DateTime.Today.AddDays(-6),
            1 => DateTime.Today.AddDays(-29),
            _ => DateTime.MinValue
        };
        var selectedSessions = _gameSessions
            .Where(session => session.StartedAt >= startDate
                && session.StartedAt < DateTime.Today.AddDays(1))
            .OrderBy(session => session.StartedAt)
            .ToArray();
        if (selectedSessions.Length == 0)
        {
            SetStatus("There are no completed sessions in this period to export.", true);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export playtime insights",
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"DashDeck-Insights-{DateTime.Now:yyyyMMdd}.csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var rows = new List<string> { "Started,Ended,DurationSeconds" };
            rows.AddRange(selectedSessions.Select(session =>
                $"{EscapeCsvField(session.StartedAt.ToString("O"))},"
                + $"{EscapeCsvField(session.EndedAt.ToString("O"))},"
                + session.Duration.TotalSeconds.ToString("0.##",
                    System.Globalization.CultureInfo.InvariantCulture)));
            File.WriteAllText(dialog.FileName, string.Join(Environment.NewLine, rows),
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            SetStatus($"Exported {selectedSessions.Length} insight session(s).");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("Could not export playtime insights", error);
        }
    }

    private void FocusPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }
            || !int.TryParse(tag, out var minutes)
            || _focusTimerRunning)
            return;

        _settings.FocusDurationMinutes = minutes;
        FocusMinutesBox.Text = minutes.ToString();
        _focusTimerOnBreak = false;
        _focusTimerRemaining = TimeSpan.FromMinutes(minutes);
        UpdateFocusTimerDisplay();
        SaveFocusTimerSettings();
    }

    private void ApplyFocusDurations_Click(object sender, RoutedEventArgs e)
    {
        if (_focusTimerRunning)
        {
            SetStatus("Pause or reset the focus timer before changing its durations.", true);
            return;
        }
        if (!int.TryParse(FocusMinutesBox.Text, out var focusMinutes)
            || focusMinutes is < 5 or > 180
            || !int.TryParse(BreakMinutesBox.Text, out var breakMinutes)
            || breakMinutes is < 1 or > 60)
        {
            SetStatus("Focus must be 5–180 minutes and break must be 1–60 minutes.", true);
            return;
        }

        _settings.FocusDurationMinutes = focusMinutes;
        _settings.BreakDurationMinutes = breakMinutes;
        _focusTimerOnBreak = false;
        _focusTimerRemaining = TimeSpan.FromMinutes(focusMinutes);
        UpdateFocusTimerDisplay();
        SaveFocusTimerSettings();
    }

    private void FocusTimerToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_focusTimerRunning)
        {
            if (_focusTimerEndsAt is DateTime endsAt)
                _focusTimerRemaining = endsAt - DateTime.Now;
            _focusTimer.Stop();
            _focusTimerEndsAt = null;
            _focusTimerRunning = false;
            FocusTimerStatusText.Text = "Paused. Resume when you’re ready.";
        }
        else
        {
            if (_focusTimerRemaining <= TimeSpan.Zero)
                _focusTimerRemaining = TimeSpan.FromMinutes(_focusTimerOnBreak
                    ? _settings.BreakDurationMinutes
                    : _settings.FocusDurationMinutes);
            _focusTimerEndsAt = DateTime.Now + _focusTimerRemaining;
            _focusTimerRunning = true;
            _focusTimer.Start();
            FocusTimerStatusText.Text = "Timer running. It stays active while DashDeck is open.";
        }
        UpdateFocusTimerDisplay();
    }

    private void FocusTimerReset_Click(object sender, RoutedEventArgs e)
    {
        _focusTimer.Stop();
        _focusTimerEndsAt = null;
        _focusTimerRunning = false;
        _focusTimerOnBreak = false;
        _focusTimerRemaining = TimeSpan.FromMinutes(_settings.FocusDurationMinutes);
        FocusTimerStatusText.Text = "Timer reset. Choose a duration and start when ready.";
        UpdateFocusTimerDisplay();
    }

    private void FocusSkipBreak_Click(object sender, RoutedEventArgs e)
    {
        if (!_focusTimerOnBreak)
            return;

        _focusTimerOnBreak = false;
        _focusTimerRemaining = TimeSpan.FromMinutes(_settings.FocusDurationMinutes);
        if (_focusTimerRunning)
            _focusTimerEndsAt = DateTime.Now + _focusTimerRemaining;
        FocusTimerStatusText.Text = "Break skipped. Starting the next focus round.";
        UpdateFocusTimerDisplay();
    }

    private void FocusTimer_Tick(object? sender, EventArgs e)
    {
        if (_focusTimerEndsAt is not DateTime endsAt)
            return;
        _focusTimerRemaining = endsAt - DateTime.Now;
        if (_focusTimerRemaining > TimeSpan.Zero)
        {
            UpdateFocusTimerDisplay();
            return;
        }

        if (_focusTimerOnBreak)
        {
            _focusTimerOnBreak = false;
            _focusTimerRemaining = TimeSpan.FromMinutes(_settings.FocusDurationMinutes);
            FocusTimerStatusText.Text = "Break finished. Starting the next focus round.";
            SetStatus("Break finished. Your next focus round has started.");
        }
        else
        {
            _settings.FocusCyclesCompleted++;
            FocusCompletedCountText.Text = _settings.FocusCyclesCompleted.ToString("N0");
            SaveFocusTimerSettings();
            _focusTimerOnBreak = true;
            _focusTimerRemaining = TimeSpan.FromMinutes(_settings.BreakDurationMinutes);
            FocusTimerStatusText.Text = "Focus round complete. Take a short break.";
            SetStatus("Focus round complete. Break timer started.");
        }
        _focusTimerEndsAt = DateTime.Now + _focusTimerRemaining;
        UpdateFocusTimerDisplay();
    }

    private void UpdateFocusTimerDisplay()
    {
        var remainingSeconds = Math.Max(0, (int)Math.Ceiling(_focusTimerRemaining.TotalSeconds));
        FocusTimerDisplayText.Text = $"{remainingSeconds / 60:D2}:{remainingSeconds % 60:D2}";
        var phaseDuration = TimeSpan.FromMinutes(_focusTimerOnBreak
            ? _settings.BreakDurationMinutes
            : _settings.FocusDurationMinutes);
        FocusTimerProgressBar.Maximum = Math.Max(1, phaseDuration.TotalSeconds);
        FocusTimerProgressBar.Value = Math.Clamp(
            _focusTimerRemaining.TotalSeconds, 0, FocusTimerProgressBar.Maximum);
        FocusModeText.Text = _focusTimerOnBreak ? "BREAK" : "FOCUS ROUND";
        FocusModeText.Foreground = _focusTimerOnBreak
            ? new SolidColorBrush(Color.FromRgb(131, 217, 255))
            : (Brush)FindResource("AccentBrush");
        FocusTimerToggleButton.Content = _focusTimerRunning ? "Pause" : "Resume";
        if (!_focusTimerRunning && _focusTimerRemaining == TimeSpan.FromMinutes(_settings.FocusDurationMinutes))
            FocusTimerToggleButton.Content = "Start focus";
        FocusSkipBreakButton.IsEnabled = _focusTimerOnBreak;
    }

    private void SaveFocusTimerSettings()
    {
        try
        {
            SaveCurrentSettings();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowError("Could not save focus timer settings", error);
        }
    }

    private void PracticeSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            UpdatePracticeTrackerView();
    }

    private void PracticeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            UpdatePracticeTrackerView();
    }

    private void PracticeProgressSlider_ValueChanged(
        object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PracticeProgressValueText is not null)
            PracticeProgressValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
    }

    private void UpdatePracticeTrackerView()
    {
        var visible = GetVisiblePracticeLevels().ToArray();
        var selectedId = (PracticeLevelsList.SelectedItem as PracticeLevel)?.Id;
        _updatingPracticeView = true;
        try
        {
            PracticeLevelsList.ItemsSource = visible;
            PracticeLevelsList.SelectedItem = visible.FirstOrDefault(level => level.Id == selectedId);
            PracticeSummaryText.Text =
                $"{visible.Length}/{_practiceLevels.Count} · {visible.Count(level => level.IsCompleted)} done"
                + $" · {visible.Sum(level => level.Attempts)} attempts";
            PracticeEmptyText.Text = !_practiceLevelStoreAvailable
                ? $"Practice data is unavailable: {_practiceLevelStoreError}"
                : _practiceLevels.Count == 0
                ? "Add a level to start a local practice list."
                : "No levels match the current search or filters.";
            PracticeEmptyState.Visibility = visible.Length == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            PracticeTrackerStatusText.Text = _practiceLevelStoreError is null
                ? "Your practice levels are stored locally on this PC."
                : $"Storage issue: {_practiceLevelStoreError}";
        }
        finally
        {
            _updatingPracticeView = false;
        }
        if (selectedId is not null && visible.All(level => level.Id != selectedId))
            ClearPracticeEditor();
    }

    private void PracticeLevelsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingPracticeView || _updatingPracticeEditor)
            return;
        if (PracticeLevelsList.SelectedItem is not PracticeLevel level)
        {
            ClearPracticeEditor();
            return;
        }

        _updatingPracticeEditor = true;
        try
        {
            PracticeLevelNameBox.Text = level.Name;
            PracticeLevelIdBox.Text = level.LevelId;
            PracticeNotesBox.Text = level.Notes;
            PracticeDifficultyBox.SelectedItem = PracticeDifficultyBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Content?.ToString() == level.Difficulty);
            PracticeProgressSlider.Value = level.BestPercent;
        }
        finally
        {
            _updatingPracticeEditor = false;
        }
    }

    private void SavePracticeLevel_Click(object sender, RoutedEventArgs e)
    {
        if (!_practiceLevelStoreAvailable)
        {
            SetStatus("Practice tracker storage is unavailable; reload or repair its local data before editing.", true);
            return;
        }

        var name = PracticeLevelNameBox.Text.Trim();
        var levelId = PracticeLevelIdBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatus("Enter a level name first.", true);
            PracticeLevelNameBox.Focus();
            return;
        }
        if (levelId.Length > 0 && !levelId.All(char.IsDigit))
        {
            SetStatus("A Geometry Dash level ID must contain digits only.", true);
            PracticeLevelIdBox.Focus();
            return;
        }

        var selected = PracticeLevelsList.SelectedItem as PracticeLevel;
        var backup = selected is null ? null : PracticeLevelBackup(selected);
        var isNew = selected is null;
        selected ??= new PracticeLevel();
        selected.Name = name;
        selected.LevelId = levelId;
        selected.Difficulty = (PracticeDifficultyBox.SelectedItem as ComboBoxItem)
            ?.Content?.ToString() ?? "Unrated";
        selected.Notes = PracticeNotesBox.Text.Trim();
        selected.BestPercent = (int)Math.Round(PracticeProgressSlider.Value);
        if (isNew || backup?.BestPercent != selected.BestPercent)
            selected.LastPracticedAt = DateTime.Now;
        if (isNew)
            _practiceLevels.Add(selected);

        if (SavePracticeLevels())
        {
            UpdatePracticeTrackerView();
            ClearPracticeEditor();
            SetStatus(isNew ? $"Added {name} to the practice tracker." : $"Updated {name}.");
        }
        else
        {
            if (isNew)
                _practiceLevels.Remove(selected);
            else if (backup is not null)
                RestorePracticeLevel(selected, backup);
            UpdatePracticeTrackerView();
        }
    }

    private void ClearPracticeEditor_Click(object sender, RoutedEventArgs e) =>
        ClearPracticeEditor();

    private void ClearPracticeEditor()
    {
        _updatingPracticeEditor = true;
        try
        {
            PracticeLevelsList.SelectedItem = null;
            PracticeLevelNameBox.Clear();
            PracticeLevelIdBox.Clear();
            PracticeNotesBox.Clear();
            PracticeDifficultyBox.SelectedIndex = 0;
            PracticeProgressSlider.Value = 0;
        }
        finally
        {
            _updatingPracticeEditor = false;
        }
    }

    private void LogPracticeAttempt_Click(object sender, RoutedEventArgs e)
    {
        if (PracticeLevelsList.SelectedItem is not PracticeLevel level)
        {
            SetStatus("Select a level before logging an attempt.", true);
            return;
        }
        if (level.Attempts == int.MaxValue)
        {
            SetStatus("This level's attempt counter has reached its limit.", true);
            return;
        }

        var oldAttempts = level.Attempts;
        var oldLastPracticedAt = level.LastPracticedAt;
        level.Attempts++;
        level.LastPracticedAt = DateTime.Now;
        if (SavePracticeLevels())
        {
            UpdatePracticeTrackerView();
            SetStatus($"Logged attempt {level.Attempts} for {level.Name}.");
        }
        else
        {
            level.Attempts = oldAttempts;
            level.LastPracticedAt = oldLastPracticedAt;
            UpdatePracticeTrackerView();
        }
    }

    private void CompletePracticeLevel_Click(object sender, RoutedEventArgs e)
    {
        if (PracticeLevelsList.SelectedItem is not PracticeLevel level)
        {
            SetStatus("Select a level to mark complete.", true);
            return;
        }
        var backup = PracticeLevelBackup(level);
        level.IsCompleted = true;
        level.BestPercent = 100;
        level.LastPracticedAt = DateTime.Now;
        if (SavePracticeLevels())
        {
            UpdatePracticeTrackerView();
            ClearPracticeEditor();
            SetStatus($"{level.Name} marked complete.");
        }
        else
        {
            RestorePracticeLevel(level, backup);
            UpdatePracticeTrackerView();
        }
    }

    private void DeletePracticeLevel_Click(object sender, RoutedEventArgs e)
    {
        if (PracticeLevelsList.SelectedItem is not PracticeLevel level)
        {
            SetStatus("Select a level to remove.", true);
            return;
        }
        if (MessageBox.Show(this, $"Remove \"{level.Name}\" from the practice tracker?",
                "Remove practice level", MessageBoxButton.YesNo, MessageBoxImage.Warning)
            != MessageBoxResult.Yes)
            return;

        var index = _practiceLevels.IndexOf(level);
        _practiceLevels.RemoveAt(index);
        if (SavePracticeLevels())
        {
            UpdatePracticeTrackerView();
            ClearPracticeEditor();
            SetStatus($"Removed {level.Name} from the practice tracker.");
        }
        else
        {
            _practiceLevels.Insert(index, level);
            UpdatePracticeTrackerView();
        }
    }

    private bool SavePracticeLevels()
    {
        try
        {
            _practiceLevelStore.Save(_practiceLevels);
            _practiceLevelStoreAvailable = true;
            _practiceLevelStoreError = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _practiceLevelStoreError = error.Message;
            ShowError("Could not save practice tracker", error);
            return false;
        }
    }

    private static PracticeLevel PracticeLevelBackup(PracticeLevel level) => new()
    {
        Id = level.Id,
        Name = level.Name,
        LevelId = level.LevelId,
        Difficulty = level.Difficulty,
        BestPercent = level.BestPercent,
        Attempts = level.Attempts,
        Notes = level.Notes,
        AddedAt = level.AddedAt,
        LastPracticedAt = level.LastPracticedAt,
        IsCompleted = level.IsCompleted
    };

    private static void RestorePracticeLevel(PracticeLevel target, PracticeLevel backup)
    {
        target.Name = backup.Name;
        target.LevelId = backup.LevelId;
        target.Difficulty = backup.Difficulty;
        target.BestPercent = backup.BestPercent;
        target.Attempts = backup.Attempts;
        target.Notes = backup.Notes;
        target.AddedAt = backup.AddedAt;
        target.LastPracticedAt = backup.LastPracticedAt;
        target.IsCompleted = backup.IsCompleted;
    }

    private void ExportPracticeLevels_Click(object sender, RoutedEventArgs e)
    {
        var filtered = GetVisiblePracticeLevels().ToArray();
        if (filtered.Length == 0)
        {
            SetStatus("There are no visible practice levels to export.", true);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export practice tracker",
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"DashDeck-Practice-{DateTime.Now:yyyyMMdd}.csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var rows = new List<string>
            {
                "Name,LevelId,Difficulty,BestPercent,Attempts,Completed,AddedAt,LastPracticedAt,Notes"
            };
            rows.AddRange(filtered.Select(level =>
                $"{EscapeCsvField(level.Name)},{EscapeCsvField(level.LevelId)},"
                + $"{EscapeCsvField(level.Difficulty)},{level.BestPercent},{level.Attempts},"
                + $"{level.IsCompleted},{EscapeCsvField(level.AddedAt.ToString("O"))},"
                + $"{EscapeCsvField(level.LastPracticedAt?.ToString("O") ?? "")},"
                + EscapeCsvField(level.Notes)));
            File.WriteAllText(dialog.FileName, string.Join(Environment.NewLine, rows),
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            SetStatus($"Exported {filtered.Length} practice level(s).");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("Could not export practice tracker", error);
        }
    }

    private IEnumerable<PracticeLevel> GetVisiblePracticeLevels()
    {
        var query = PracticeSearchBox.Text.Trim();
        IEnumerable<PracticeLevel> filtered = _practiceLevels.Where(level =>
            level.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || level.LevelId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || level.Notes.Contains(query, StringComparison.OrdinalIgnoreCase)
            || level.Difficulty.Contains(query, StringComparison.OrdinalIgnoreCase));
        filtered = PracticeStateBox.SelectedIndex switch
        {
            1 => filtered.Where(level => !level.IsCompleted),
            2 => filtered.Where(level => level.IsCompleted),
            _ => filtered
        };
        return PracticeSortBox.SelectedIndex switch
        {
            1 => filtered.OrderByDescending(level => level.LastPracticedAt ?? level.AddedAt),
            2 => filtered.OrderByDescending(level => level.BestPercent)
                .ThenBy(level => level.Name, StringComparer.OrdinalIgnoreCase),
            _ => filtered.OrderBy(level => level.Name, StringComparer.OrdinalIgnoreCase)
        };
    }

    private static string EscapeCsvField(string value) =>
        $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private void RenderPerformanceHistory()
    {
        if (PerformanceCpuLine is null || PerformanceGpuLine is null
            || PerformanceHistoryCanvas.ActualWidth <= 0
            || PerformanceHistoryCanvas.ActualHeight <= 0)
            return;

        var samples = _performanceHistory.ToArray();
        var width = PerformanceHistoryCanvas.ActualWidth;
        var height = PerformanceHistoryCanvas.ActualHeight;
        var cpuPoints = new System.Windows.Media.PointCollection();
        var gpuPoints = new System.Windows.Media.PointCollection();
        for (var index = 0; index < samples.Length; index++)
        {
            var x = samples.Length == 1 ? width : width * index / (samples.Length - 1);
            cpuPoints.Add(new Point(x, height * (1 - Math.Clamp(samples[index].Cpu, 0, 100) / 100)));
            gpuPoints.Add(new Point(x, height * (1 - Math.Clamp(samples[index].Gpu, 0, 100) / 100)));
        }
        PerformanceCpuLine.Points = cpuPoints;
        PerformanceGpuLine.Points = gpuPoints;
    }

    private static string FormatPercent(double? value) =>
        value is double percent ? $"{percent:0}%" : "—";

    private static string FormatByteSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.##} {units[unit]}";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:D2}:{duration.Seconds:D2}"
            : $"{duration.Minutes}:{duration.Seconds:D2}";
    }

    private void ShowSelectedInExplorer(IEnumerable<string> paths)
    {
        var path = paths.FirstOrDefault();
        if (path is null)
        {
            SetStatus("Select one or more items first.", true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException
            or System.ComponentModel.Win32Exception)
        {
            ShowError("Could not show the selected item in Explorer", error);
        }
    }

    private void CopyPathsToClipboard(IEnumerable<string> paths)
    {
        var selectedPaths = paths.ToArray();
        if (selectedPaths.Length == 0)
        {
            SetStatus("Select one or more items first.", true);
            return;
        }

        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, selectedPaths));
            SetStatus($"Copied {selectedPaths.Length} path(s) to the clipboard.");
        }
        catch (System.Runtime.InteropServices.ExternalException error)
        {
            ShowError("Could not copy paths to the clipboard", error);
        }
    }

    private void RefreshScreenshotGallery_Click(object sender, RoutedEventArgs e) =>
        RefreshScreenshotGallery();

    private void RefreshRecordingLibrary_Click(object sender, RoutedEventArgs e) =>
        RefreshRecordingLibrary();

    private void RecordingSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateRecordingLibraryView();
    }

    private void RecordingSortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateRecordingLibraryView();
    }

    private void RefreshRecordingLibrary()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_settings.RecordingDirectory)
                || !Directory.Exists(_settings.RecordingDirectory))
            {
                _recordingItems = [];
                UpdateRecordingLibraryView();
                RecordingLibrarySummaryText.Text = "Recording folder not found.";
                return;
            }

            _recordingItems = Directory.EnumerateFiles(_settings.RecordingDirectory, "*.mp4",
                    System.IO.SearchOption.TopDirectoryOnly)
                .Select(path =>
                {
                    var info = new FileInfo(path);
                    return new RecordingItem(info.Name, info.FullName, info.LastWriteTime, info.Length);
                })
                .OrderByDescending(item => item.Modified)
                .ToArray();
            UpdateRecordingLibraryView();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _recordingItems = [];
            UpdateRecordingLibraryView();
            RecordingLibrarySummaryText.Text = "Could not read the recording folder.";
            SetStatus($"Could not load recordings: {error.Message}", true);
        }
    }

    private void UpdateRecordingLibraryView()
    {
        if (RecordingLibraryList is null)
            return;

        var query = RecordingSearchBox.Text.Trim();
        IEnumerable<RecordingItem> filtered = _recordingItems.Where(item =>
            item.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        filtered = RecordingSortBox.SelectedIndex switch
        {
            1 => filtered.OrderBy(item => item.Modified),
            2 => filtered.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            3 => filtered.OrderByDescending(item => item.SizeBytes),
            _ => filtered.OrderByDescending(item => item.Modified)
        };
        var visible = filtered.ToArray();
        RecordingLibraryList.ItemsSource = visible;
        var totalBytes = _recordingItems.Sum(item => item.SizeBytes);
        RecordingLibrarySummaryText.Text =
            $"{visible.Length} shown · {_recordingItems.Length} recording(s) · {FormatByteSize(totalBytes)} total";
        RecordingLibraryEmptyText.Text = _recordingItems.Length == 0
            ? "No recordings found. Record a session to see it here."
            : "No recordings match that search.";
        RecordingLibraryEmptyState.Visibility = visible.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OpenRecordingFolder_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(_settings.RecordingDirectory);

    private void PlayRecording_Click(object sender, RoutedEventArgs e)
    {
        if (RecordingLibraryList.SelectedItems.Cast<RecordingItem>().FirstOrDefault() is not { } recording)
        {
            SetStatus("Select a recording to play.", true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(recording.FullPath) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            ShowError("Could not play recording", error);
        }
    }

    private void RecordingLibraryList_MouseDoubleClick(
        object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        PlayRecording_Click(sender, e);

    private void RevealRecording_Click(object sender, RoutedEventArgs e) =>
        ShowSelectedInExplorer(RecordingLibraryList.SelectedItems
            .Cast<RecordingItem>()
            .Select(item => item.FullPath));

    private void ExportRecordings_Click(object sender, RoutedEventArgs e)
    {
        var selected = RecordingLibraryList.SelectedItems.Cast<RecordingItem>().ToArray();
        if (selected.Length == 0)
        {
            SetStatus("Select one or more recordings to export.", true);
            return;
        }

        var destination = SelectFolder("Choose where to export the selected recordings");
        if (destination is null)
            return;

        try
        {
            var exported = 0;
            foreach (var recording in selected)
            {
                var name = Path.GetFileNameWithoutExtension(recording.Name);
                var extension = Path.GetExtension(recording.Name);
                var destinationPath = Path.Combine(destination, recording.Name);
                for (var suffix = 2; File.Exists(destinationPath); suffix++)
                    destinationPath = Path.Combine(destination, $"{name} ({suffix}){extension}");
                File.Copy(recording.FullPath, destinationPath);
                exported++;
            }
            SetStatus($"Exported {exported} recording(s) to {destination}.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("Could not export selected recordings", error);
        }
    }

    private void DeleteRecordings_Click(object sender, RoutedEventArgs e)
    {
        var selected = RecordingLibraryList.SelectedItems.Cast<RecordingItem>().ToArray();
        if (selected.Length == 0)
        {
            SetStatus("Select one or more recordings to delete.", true);
            return;
        }
        if (MessageBox.Show(this,
                $"Send {selected.Length} selected recording(s) to the Recycle Bin?",
                "Delete recordings", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            foreach (var recording in selected)
                FileSystem.DeleteFile(recording.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            RefreshRecordingLibrary();
            SetStatus($"Moved {selected.Length} recording(s) to the Recycle Bin.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RefreshRecordingLibrary();
            ShowError("Could not delete selected recordings", error);
        }
    }

    private void ScreenshotSearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        UpdateScreenshotGalleryView();

    private void ScreenshotSortBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateScreenshotGalleryView();

    private void RefreshScreenshotGallery()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_settings.ScreenshotDirectory)
                || !Directory.Exists(_settings.ScreenshotDirectory))
            {
                _screenshotItems = [];
                UpdateScreenshotGalleryView();
                ScreenshotGalleryStatusText.Text = "Screenshot folder not found.";
                return;
            }

            _screenshotItems = Directory.EnumerateFiles(_settings.ScreenshotDirectory)
                .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".svg")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(100)
                .Select(CreateScreenshotItem)
                .ToArray();
            UpdateScreenshotGalleryView();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _screenshotItems = [];
            UpdateScreenshotGalleryView();
            ScreenshotGalleryStatusText.Text = "Could not read the screenshot folder.";
            SetStatus($"Could not load screenshot gallery: {error.Message}", true);
        }
    }

    private void UpdateScreenshotGalleryView()
    {
        if (ScreenshotGalleryList is null)
            return;

        var query = ScreenshotSearchBox.Text.Trim();
        IEnumerable<ScreenshotItem> filtered = _screenshotItems.Where(screenshot =>
            screenshot.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        filtered = ScreenshotSortBox.SelectedIndex switch
        {
            1 => filtered.OrderBy(screenshot => screenshot.Modified),
            2 => filtered.OrderBy(screenshot => screenshot.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered.OrderByDescending(screenshot => screenshot.Modified)
        };
        var screenshots = filtered.ToArray();
        ScreenshotGalleryList.ItemsSource = screenshots;
        var unreadablePreviews = screenshots.Count(screenshot => screenshot.PreviewError is not null);
        ScreenshotGalleryStatusText.Text = unreadablePreviews == 0
            ? $"Showing {screenshots.Length} of {_screenshotItems.Length} screenshot(s)."
            : $"Showing {screenshots.Length} of {_screenshotItems.Length}; {unreadablePreviews} preview(s) unavailable. " +
              screenshots.First(screenshot => screenshot.PreviewError is not null).PreviewError;
        ScreenshotGalleryEmptyText.Text = _screenshotItems.Length == 0
            ? "No screenshots found in your configured screenshot folder."
            : "No screenshots match that search.";
        ScreenshotGalleryEmptyText.Visibility = screenshots.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static ScreenshotItem CreateScreenshotItem(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var format = extension switch
        {
            ".jpg" or ".jpeg" => "JPEG",
            ".svg" => "SVG",
            _ => "PNG"
        };
        var modified = File.GetLastWriteTime(path);
        BitmapSource? thumbnail = null;
        string? previewError = null;
        try
        {
            if (new FileInfo(path).Length <= 64 * 1024 * 1024)
            {
                if (extension == ".svg")
                {
                    var svg = File.ReadAllText(path);
                    var match = Regex.Match(svg, "data:image/png;base64,([A-Za-z0-9+/=]+)");
                    if (match.Success)
                    {
                        var imageData = Convert.FromBase64String(match.Groups[1].Value);
                        using var stream = new MemoryStream(imageData);
                        thumbnail = LoadScreenshotThumbnail(stream);
                    }
                    else
                    {
                        previewError = "No embedded PNG preview was found.";
                    }
                }
                else
                {
                    using var stream = File.OpenRead(path);
                    thumbnail = LoadScreenshotThumbnail(stream);
                }
            }
            else
            {
                previewError = "File exceeds the 64 MB preview limit.";
            }
        }
        catch (Exception error) when (error is FormatException or NotSupportedException or InvalidOperationException)
        {
            previewError = error.Message;
        }

        return new ScreenshotItem(Path.GetFileName(path), path, format, modified, thumbnail, previewError);
    }

    private static BitmapSource LoadScreenshotThumbnail(Stream stream)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 260;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void OpenScreenshotFolder_Click(object sender, RoutedEventArgs e) =>
        OpenFolder(_settings.ScreenshotDirectory);

    private void OpenScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (ScreenshotGalleryList.SelectedItem is ScreenshotItem screenshot)
            OpenScreenshot(screenshot);
        else
            SetStatus("Select a screenshot first.", true);
    }

    private void ScreenshotGalleryList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ScreenshotGalleryList.SelectedItem is ScreenshotItem screenshot)
            OpenScreenshot(screenshot);
    }

    private void OpenScreenshot(ScreenshotItem screenshot)
    {
        try
        {
            Process.Start(new ProcessStartInfo(screenshot.FullPath) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            ShowError("Could not open screenshot", error);
        }
    }

    private void DeleteScreenshot_Click(object sender, RoutedEventArgs e)
    {
        var selected = ScreenshotGalleryList.SelectedItems.Cast<ScreenshotItem>().ToArray();
        if (selected.Length == 0)
        {
            SetStatus("Select one or more screenshots first.", true);
            return;
        }

        if (MessageBox.Show(this,
                $"Send {selected.Length} selected screenshot(s) to the Recycle Bin?",
                "Delete screenshots", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            foreach (var screenshot in selected)
                FileSystem.DeleteFile(screenshot.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            RefreshScreenshotGallery();
            SetStatus($"Moved {selected.Length} screenshot(s) to the Recycle Bin.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RefreshScreenshotGallery();
            ShowError("Could not delete selected screenshots", error);
        }
    }

    private void ExportSelectedScreenshots_Click(object sender, RoutedEventArgs e)
    {
        var selected = ScreenshotGalleryList.SelectedItems.Cast<ScreenshotItem>().ToArray();
        if (selected.Length == 0)
        {
            SetStatus("Select one or more screenshots to export.", true);
            return;
        }

        var destination = SelectFolder("Choose where to export the selected screenshots");
        if (destination is null)
            return;

        try
        {
            var exported = 0;
            foreach (var screenshot in selected)
            {
                var name = Path.GetFileNameWithoutExtension(screenshot.Name);
                var extension = Path.GetExtension(screenshot.Name);
                var destinationPath = Path.Combine(destination, screenshot.Name);
                for (var suffix = 2; File.Exists(destinationPath); suffix++)
                    destinationPath = Path.Combine(destination, $"{name} ({suffix}){extension}");
                File.Copy(screenshot.FullPath, destinationPath);
                exported++;
            }
            SetStatus($"Exported {exported} screenshot(s) to {destination}.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("Could not export selected screenshots", error);
        }
    }

    private List<ManagedItem> GetModItems()
    {
        if (!Directory.Exists(_settings.ModsDirectory))
            return [];

        return Directory.EnumerateFileSystemEntries(_settings.ModsDirectory)
            .Select(path => (Path: path, Attributes: File.GetAttributes(path)))
            .Where(item => (item.Attributes & FileAttributes.ReparsePoint) == 0
                && ((item.Attributes & FileAttributes.Directory) != 0
                    || Path.GetExtension(item.Path).Equals(".geode", StringComparison.OrdinalIgnoreCase)))
            .Select(item => new ManagedItem
            {
                Name = Path.GetFileName(item.Path),
                FullPath = item.Path,
                IsDirectory = (item.Attributes & FileAttributes.Directory) != 0
            })
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private List<ManagedItem> GetPackItems()
    {
        var trackedPacks = _settings.TexturePackInstallRecords
            .GroupBy(record => record.InstalledFileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        return EnumeratePacks(_settings.TexturePacksDirectory, isEnabled: true, trackedPacks)
            .Concat(EnumeratePacks(GetDisabledPacksDirectory(), isEnabled: false, trackedPacks))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<ManagedItem> EnumeratePacks(
        string directory,
        bool isEnabled,
        IReadOnlyDictionary<string, TexturePackInstallRecord> trackedPacks)
    {
        if (!Directory.Exists(directory))
            yield break;

        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                continue;
            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            if (!isDirectory && !Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                continue;

            var name = Path.GetFileName(path);
            trackedPacks.TryGetValue(name, out var record);
            yield return new ManagedItem
            {
                Name = name,
                FullPath = path,
                IsDirectory = isDirectory,
                IsEnabled = isEnabled,
                IsCatalogTracked = record is not null,
                SourcePageUrl = record?.PageUrl ?? "",
                SourceModifiedUtc = record?.InstalledModifiedUtc
            };
        }
    }

    private string GetDisabledPacksDirectory() => $"{_settings.TexturePacksDirectory}.DashDeckDisabled";

    private async void InstallGeode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        if (string.IsNullOrWhiteSpace(_settings.GameDirectory) || !Directory.Exists(_settings.GameDirectory))
        {
            ShowPage(SettingsPage, SettingsNav);
            MessageBox.Show(this, "Choose your Geometry Dash installation folder in Settings first.",
                "Game folder required", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(this,
            "DashDeck will find the latest official Geode Windows installer, download it with curl, and open the installer. Continue?",
            "Install or update Geode", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        await RunBusyAsync("Checking the latest Geode release…", async () =>
        {
            var latest = await GetLatestGeodeInstallerAsync();
            var downloadDirectory = _settings.GeodeInstallerDirectory;
            Directory.CreateDirectory(downloadDirectory);
            var installerPath = Path.Combine(downloadDirectory, latest.AssetName);

            SetStatus($"Downloading Geode {latest.Version} with curl…");
            await CurlDownloader.DownloadAsync(latest.DownloadUrl, installerPath);
            if (!File.Exists(installerPath) || new FileInfo(installerPath).Length < 1_000_000)
                throw new InvalidDataException("curl finished, but the installer file is missing or unexpectedly small.");

            await using (var installer = File.OpenRead(installerPath))
            {
                var actualHash = await SHA256.HashDataAsync(installer);
                var expectedHash = Convert.FromHexString(latest.Sha256);
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                    throw new InvalidDataException("The downloaded installer failed GitHub's SHA-256 checksum.");
            }

            var launch = MessageBox.Show(this,
                $"Geode {latest.Version} is downloaded. Open the official installer now?",
                "Download complete", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (launch == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo(installerPath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = downloadDirectory
                });
            }

            SetStatus($"Geode {latest.Version} installer downloaded.");
        });
    }

    private static async Task<GeodeInstaller> GetLatestGeodeInstallerAsync()
    {
        using var response = await Http.GetAsync("https://api.github.com/repos/geode-sdk/Geode/releases/latest");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        var root = json.RootElement;
        var version = root.GetProperty("tag_name").GetString()
            ?? throw new InvalidDataException("GitHub's latest release has no version tag.");

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            var urlText = asset.GetProperty("browser_download_url").GetString();
            if (name is null || urlText is null || !name.EndsWith("-win.exe", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!Uri.TryCreate(urlText, UriKind.Absolute, out var url)
                || url.Host != "github.com"
                || !url.AbsolutePath.StartsWith("/geode-sdk/Geode/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The latest release points to an unexpected download URL.");

            var digest = asset.TryGetProperty("digest", out var digestElement)
                ? digestElement.GetString()
                : null;
            if (digest is null || !Regex.IsMatch(digest, "^sha256:[0-9a-f]{64}$", RegexOptions.IgnoreCase))
                throw new InvalidDataException("GitHub did not provide a valid SHA-256 digest for the installer.");

            return new GeodeInstaller(version, Path.GetFileName(name), url, digest["sha256:".Length..]);
        }

        throw new InvalidDataException("The latest Geode release does not contain a Windows installer.");
    }

    private void UninstallGeode_Click(object sender, RoutedEventArgs e)
    {
        var uninstaller = Path.Combine(_settings.GameDirectory, "GeodeUninstaller.exe");
        if (!File.Exists(uninstaller))
        {
            MessageBox.Show(this, "Geode's uninstaller was not found in the selected game folder.",
                "Uninstaller unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(this,
            "Run Geode's official uninstaller? It keeps your Geode data and mods by default. Geometry Dash should be closed first.",
            "Uninstall Geode", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(uninstaller)
            {
                UseShellExecute = true,
                WorkingDirectory = _settings.GameDirectory
            });
            SetStatus("Geode uninstaller launched.");
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            ShowError("Could not start Geode's uninstaller", error);
        }
    }

    private void InstallMod_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a Geode mod",
            Filter = "Geode mod packages (*.geode)|*.geode",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            Directory.CreateDirectory(_settings.ModsDirectory);
            var destinations = dialog.FileNames
                .Select(source => Path.Combine(_settings.ModsDirectory, Path.GetFileName(source)))
                .ToArray();
            var duplicate = destinations.FirstOrDefault(path => File.Exists(path) || Directory.Exists(path));
            if (duplicate is not null)
                throw new IOException($"A mod with this name is already installed: {Path.GetFileName(duplicate)}");

            foreach (var source in dialog.FileNames)
            {
                var destination = Path.Combine(_settings.ModsDirectory, Path.GetFileName(source));
                File.Copy(source, destination);
            }

            SaveCurrentSettings();
            RefreshAll(updateStatus: false);
            SetStatus($"Installed {dialog.FileNames.Length} mod package(s). Restart Geometry Dash to load them.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError("Could not install mod", error);
        }
    }

    private async void InstallCatalogMod_Click(object sender, RoutedEventArgs e)
    {
        if (_modInstallBusy || sender is not Button { Tag: GeodeMod mod })
            return;

        var existingPath = Path.Combine(_settings.ModsDirectory, $"{mod.Id}.geode");
        var isUpdate = File.Exists(existingPath);
        var action = isUpdate ? "Update" : "Install";
        if (MessageBox.Show(this,
            $"{action} {mod.Name} {mod.Version} from Geode's official mod catalog?\n\n"
                + $"Requires Geode {mod.GeodeVersion} and Geometry Dash {mod.GameVersion}.\n"
                + "The package will be checksum-verified before it is saved. Restart the game to load it.",
            $"{action} Geode mod", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _modInstallBusy = true;
        ModCatalogList.IsEnabled = false;
        ModSearchButton.IsEnabled = false;
        try
        {
            var progress = new Progress<long>(received =>
                ModCatalogStatusText.Text = $"Downloading {mod.Name}… {received / 1024:N0} KB received.");
            var installedPath = await _geodeModService.DownloadAndInstallAsync(mod,
                _settings.ModsDirectory, progress, CancellationToken.None);
            mod.IsInstalled = true;
            ModCatalogList.ItemsSource = null;
            ModCatalogList.ItemsSource = _catalogMods;
            RefreshAll(updateStatus: false);
            ModCatalogStatusText.Text = $"{mod.Name} installed. Restart Geometry Dash to load it.";
            SetStatus($"{mod.Name} installed to {installedPath}. Restart Geometry Dash to load it.");
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            or InvalidDataException or UnauthorizedAccessException or OperationCanceledException
            or ArgumentException or JsonException)
        {
            ModCatalogStatusText.Text = $"Could not install {mod.Name}: {error.Message}";
            ShowError("Could not install Geode mod", error);
        }
        finally
        {
            _modInstallBusy = false;
            ModCatalogList.IsEnabled = true;
            ModSearchButton.IsEnabled = true;
        }
    }

    private void RemoveMods_Click(object sender, RoutedEventArgs e)
    {
        var selected = ModsList.SelectedItems.Cast<ManagedItem>().ToArray();
        RemoveItems(selected, "Remove selected mod(s)?");
        RefreshAll();
    }

    private void AddPack_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "Yes: add a ZIP pack. No: copy a pack folder.",
            "Add texture pack", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel)
            return;

        try
        {
            if (answer == MessageBoxResult.Yes)
            {
                var dialog = new OpenFileDialog
                {
                    Title = "Choose a texture pack ZIP",
                    Filter = "ZIP archives (*.zip)|*.zip"
                };
                if (dialog.ShowDialog(this) != true)
                    return;
                ValidatePackArchive(dialog.FileName);
                Directory.CreateDirectory(_settings.TexturePacksDirectory);
                CopyNewFile(dialog.FileName, _settings.TexturePacksDirectory);
            }
            else
            {
                var source = SelectFolder("Choose a texture pack folder");
                if (source is null)
                    return;
                Directory.CreateDirectory(_settings.TexturePacksDirectory);
                CopyNewDirectory(source, _settings.TexturePacksDirectory);
            }

            SaveCurrentSettings();
            RefreshAll();
            SetStatus("Texture pack added. Select it in Texture Loader inside Geometry Dash.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException)
        {
            ShowError("Could not add texture pack", error);
        }
    }

    private void RemovePacks_Click(object sender, RoutedEventArgs e)
    {
        var selected = PacksList.SelectedItems.Cast<ManagedItem>().ToArray();
        RemoveItems(selected, "Remove selected texture pack(s)?");
        RefreshAll();
    }

    private void TogglePackEnabled_Click(object sender, RoutedEventArgs e)
    {
        var selected = PacksList.SelectedItems.Cast<ManagedItem>().ToArray();
        if (selected.Length == 0)
        {
            SetStatus("Select one or more texture packs first.", true);
            return;
        }

        try
        {
            foreach (var pack in selected)
            {
                var targetDirectory = pack.IsEnabled
                    ? GetDisabledPacksDirectory()
                    : _settings.TexturePacksDirectory;
                Directory.CreateDirectory(targetDirectory);
                var targetPath = Path.Combine(targetDirectory, pack.Name);
                if (File.Exists(targetPath) || Directory.Exists(targetPath))
                    throw new IOException($"A texture pack named \"{pack.Name}\" already exists in the destination.");

                if (pack.IsDirectory)
                    Directory.Move(pack.FullPath, targetPath);
                else
                    File.Move(pack.FullPath, targetPath);
            }

            RefreshAll();
            SetStatus($"Updated enabled state for {selected.Length} texture pack(s).");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError("Could not change texture pack state", error);
            RefreshAll();
        }
    }

    private void PacksList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = PacksList.SelectedItems.Cast<ManagedItem>().ToArray();
        TogglePackEnabledButton.IsEnabled = selected.Length > 0;
        TogglePackEnabledButton.Content = selected.Length > 0 && selected.All(item => !item.IsEnabled)
            ? "Enable selected"
            : selected.Length > 0 && selected.All(item => item.IsEnabled)
                ? "Disable selected"
                : "Toggle selected";
    }

    private async void PackCatalogSearch_Click(object sender, RoutedEventArgs e)
    {
        await SearchTexturePackCatalogAsync(resetPage: true);
    }

    private async void PackCatalogSearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
            return;
        e.Handled = true;
        await SearchTexturePackCatalogAsync(resetPage: true);
    }

    private async void PackCatalogCategory_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingPackCatalogCategories
            || PackCatalogCategoryBox.SelectedItem is not TexturePackCategory category)
            return;
        _packCatalogCategoryId = category.Id;
        await SearchTexturePackCatalogAsync(resetPage: true);
    }

    private async void PackCatalogPrevious_Click(object sender, RoutedEventArgs e)
    {
        if (_packCatalogPage > 1)
        {
            _packCatalogPage--;
            await SearchTexturePackCatalogAsync(resetPage: false);
        }
    }

    private async void PackCatalogNext_Click(object sender, RoutedEventArgs e)
    {
        if (_packCatalogPage < _packCatalogTotalPages)
        {
            _packCatalogPage++;
            await SearchTexturePackCatalogAsync(resetPage: false);
        }
    }

    private async Task SearchTexturePackCatalogAsync(bool resetPage)
    {
        var query = PackCatalogSearchBox.Text.Trim();
        if (_texturePackInstallerBusy)
            return;

        if (resetPage)
        {
            _packCatalogQuery = query;
            _packCatalogPage = 1;
        }
        _texturePackInstallerBusy = true;
        PackCatalogSearchButton.IsEnabled = false;
        PackDirectInstallButton.IsEnabled = false;
        PackCatalogResultsList.IsEnabled = false;
        CancelPackInstallButton.IsEnabled = true;
        UpdatePackCatalogPageButtons();
        PackInstallerStatusText.Text = "Searching Soluble Texture Packs…";
        using var cancellation = new CancellationTokenSource();
        _texturePackCancellation = cancellation;
        try
        {
            var result = await _texturePackInstallerService.SearchAsync(
                _packCatalogQuery, _packCatalogCategoryId, _packCatalogPage, cancellation.Token);
            _packCatalogTotalPages = result.TotalPages;
            SetPackCatalogCategories(result.Categories);
            var installedNames = GetPackItems()
                .Where(item => item.IsEnabled)
                .Select(item => item.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var installedRecords = _settings.TexturePackInstallRecords
                .Where(record => installedNames.Contains(record.InstalledFileName))
                .GroupBy(record => record.PageUrl, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(),
                    StringComparer.OrdinalIgnoreCase);
            var packs = result.Results.Select(pack =>
            {
                if (!installedRecords.TryGetValue(pack.PageUrl.AbsoluteUri, out var record))
                    return pack;
                var updateAvailable = pack.ModifiedUtc > record.InstalledModifiedUtc
                    && record.InstalledModifiedUtc != DateTime.MinValue;
                return pack with
                {
                    UpdateAvailable = updateAvailable,
                    UpdateFileName = updateAvailable ? record.InstalledFileName : null
                };
            }).ToArray();
            PackCatalogResultsList.ItemsSource = packs;
            var categoryName = (PackCatalogCategoryBox.SelectedItem as TexturePackCategory)?.Name;
            PackInstallerStatusText.Text = packs.Length == 0
                ? "No installable Geode texture packs matched. Try a broader search or category."
                : $"Page {_packCatalogPage} of {_packCatalogTotalPages} • {packs.Length} installable pack(s)"
                    + (string.IsNullOrWhiteSpace(categoryName) || categoryName == "All categories"
                        ? ""
                        : $" in {categoryName}");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            PackInstallerStatusText.Text = "Search canceled.";
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            or JsonException or InvalidDataException or OperationCanceledException)
        {
            PackInstallerStatusText.Text = $"Search failed: {error.Message}";
            ShowError("Could not search Soluble Texture Packs", error);
        }
        finally
        {
            _texturePackInstallerBusy = false;
            _texturePackCancellation = null;
            CancelPackInstallButton.IsEnabled = false;
            PackCatalogSearchButton.IsEnabled = true;
            PackDirectInstallButton.IsEnabled = true;
            PackCatalogResultsList.IsEnabled = true;
            UpdatePackCatalogPageButtons();
        }
    }

    private void SetPackCatalogCategories(IReadOnlyList<TexturePackCategory> categories)
    {
        var selectedId = _packCatalogCategoryId;
        _packCatalogCategories = [new TexturePackCategory(0, "All categories"), .. categories];
        _updatingPackCatalogCategories = true;
        PackCatalogCategoryBox.ItemsSource = _packCatalogCategories;
        PackCatalogCategoryBox.DisplayMemberPath = nameof(TexturePackCategory.Name);
        PackCatalogCategoryBox.SelectedItem = _packCatalogCategories
            .FirstOrDefault(category => category.Id == selectedId)
            ?? _packCatalogCategories[0];
        _packCatalogCategoryId = ((TexturePackCategory)PackCatalogCategoryBox.SelectedItem).Id;
        _updatingPackCatalogCategories = false;
    }

    private void UpdatePackCatalogPageButtons()
    {
        PackCatalogPreviousButton.IsEnabled = !_texturePackInstallerBusy && _packCatalogPage > 1;
        PackCatalogNextButton.IsEnabled =
            !_texturePackInstallerBusy && _packCatalogPage < _packCatalogTotalPages;
    }

    private async void InstallCatalogPack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TexturePackCatalogItem pack })
            return;

        var trackingRecord = _settings.TexturePackInstallRecords.FirstOrDefault(record =>
            record.PageUrl.Equals(pack.PageUrl.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
        await InstallTexturePackAsync(
            pack.Name,
            (progress, token) => _texturePackInstallerService.InstallCatalogPackAsync(
                pack, _settings.TexturePacksDirectory, progress, token,
                pack.UpdateAvailable ? pack.UpdateFileName : null),
            pack.UpdateAvailable ? "updated" : "installed",
            installedPath =>
            {
                var fileName = Path.GetFileName(installedPath);
                var record = trackingRecord ?? new TexturePackInstallRecord
                {
                    PageUrl = pack.PageUrl.AbsoluteUri
                };
                record.InstalledFileName = fileName;
                record.InstalledModifiedUtc = pack.ModifiedUtc;
                if (trackingRecord is null)
                    _settings.TexturePackInstallRecords.Add(record);
                SaveCurrentSettings();
            });
    }

    private async void InstallDirectPack_Click(object sender, RoutedEventArgs e)
    {
        var downloadLink = PackDirectUrlBox.Text.Trim();
        if (!Uri.TryCreate(downloadLink, UriKind.Absolute, out var downloadUrl)
            || downloadUrl.Scheme != Uri.UriSchemeHttps)
        {
            PackInstallerStatusText.Text = "Enter a direct HTTPS link to a ZIP texture pack.";
            return;
        }

        _settings.TexturePackDirectDownloadUrl = downloadLink;
        try
        {
            SaveCurrentSettings();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PackInstallerStatusText.Text = $"Could not save the direct link: {error.Message}";
            ShowError("Could not save the texture pack link", error);
            return;
        }

        await InstallTexturePackAsync("custom texture pack", (progress, token) =>
            _texturePackInstallerService.InstallDirectPackAsync(
                downloadLink, _settings.TexturePacksDirectory, progress, token));
    }

    private async Task InstallTexturePackAsync(
        string packName,
        Func<IProgress<long>, CancellationToken, Task<string>> install,
        string successVerb = "installed",
        Action<string>? onInstalled = null)
    {
        if (_texturePackInstallerBusy)
            return;

        _texturePackInstallerBusy = true;
        PackCatalogSearchButton.IsEnabled = false;
        PackDirectInstallButton.IsEnabled = false;
        PackCatalogResultsList.IsEnabled = false;
        PackInstallerStatusText.Text = $"Installing {packName}…";
        var progress = new Progress<long>(bytes =>
            PackInstallerStatusText.Text = $"Downloading {packName}… {bytes / 1024:N0} KB received.");
        using var cancellation = new CancellationTokenSource();
        _texturePackCancellation = cancellation;
        CancelPackInstallButton.IsEnabled = true;
        try
        {
            var installedPath = await install(progress, cancellation.Token);
            onInstalled?.Invoke(installedPath);
            RefreshAll();
            PackInstallerStatusText.Text = $"{packName} {successVerb} to {installedPath}. "
                + "Restart Geometry Dash to load the pack.";
            SetStatus($"Texture pack {successVerb}: {packName}. Restart Geometry Dash to load it.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            PackInstallerStatusText.Text = $"Canceled installing {packName}.";
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or OperationCanceledException or NotSupportedException)
        {
            PackInstallerStatusText.Text = $"Install failed: {error.Message}";
            ShowError("Could not install texture pack", error);
        }
        finally
        {
            _texturePackCancellation = null;
            CancelPackInstallButton.IsEnabled = false;
            _texturePackInstallerBusy = false;
            PackCatalogSearchButton.IsEnabled = true;
            PackDirectInstallButton.IsEnabled = true;
            PackCatalogResultsList.IsEnabled = true;
            UpdatePackCatalogPageButtons();
        }
    }

    private void CancelPackInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_texturePackInstallerBusy)
            _texturePackCancellation?.Cancel();
    }

    private void OpenTexturePackPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TexturePackCatalogItem pack })
            return;
        try
        {
            Process.Start(new ProcessStartInfo(pack.PageUrl.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException
            or System.ComponentModel.Win32Exception)
        {
            ShowError("Could not open the texture pack page", error);
        }
    }

    private void RemoveItems(ManagedItem[] selected, string prompt)
    {
        if (selected.Length == 0)
        {
            SetStatus("Select one or more items first.", true);
            return;
        }

        var names = string.Join(Environment.NewLine, selected.Take(5).Select(item => item.Name));
        if (selected.Length > 5)
            names += $"{Environment.NewLine}…and {selected.Length - 5} more";
        if (MessageBox.Show(this, $"{prompt}\n\n{names}\n\nItems are sent to the Recycle Bin.",
            "Confirm removal", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            foreach (var item in selected)
            {
                if (item.IsDirectory)
                    FileSystem.DeleteDirectory(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                else
                    FileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            }

            SetStatus($"Removed {selected.Length} item(s) to the Recycle Bin.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError("Could not remove selected items", error);
        }
    }

    private static void ValidatePackArchive(string filePath)
    {
        using var archive = ZipFile.OpenRead(filePath);
        if (archive.Entries.Count == 0)
            throw new InvalidDataException("This ZIP archive is empty.");

        foreach (var entry in archive.Entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            if (Path.IsPathRooted(path) || path.Split('/').Any(part => part == ".."))
                throw new InvalidDataException($"The ZIP contains an unsafe path: {entry.FullName}");
        }
    }

    private static void CopyNewFile(string source, string destinationFolder)
    {
        var destination = Path.Combine(destinationFolder, Path.GetFileName(source));
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException($"An item with this name already exists: {Path.GetFileName(source)}");
        File.Copy(source, destination);
    }

    private static void CopyNewDirectory(string source, string destinationFolder)
    {
        var sourceFullPath = Path.GetFullPath(source);
        if ((File.GetAttributes(sourceFullPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("A linked folder cannot be installed as a texture pack.");
        var destination = Path.Combine(destinationFolder, Path.GetFileName(sourceFullPath.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        var destinationFullPath = Path.GetFullPath(destination);
        if (destinationFullPath.StartsWith(sourceFullPath + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase) || sourceFullPath.Equals(destinationFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The destination pack folder cannot be inside the source folder.");
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"A pack with this name already exists: {Path.GetFileName(destination)}");

        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(sourceFullPath, "*", System.IO.SearchOption.AllDirectories))
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                continue;
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(sourceFullPath, directory)));
        }
        foreach (var file in Directory.EnumerateFiles(sourceFullPath, "*", System.IO.SearchOption.AllDirectories))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                continue;
            var target = Path.Combine(destination, Path.GetRelativePath(sourceFullPath, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private void BrowseModsPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your Geode mods folder", _settings.ModsDirectory);
        if (path is null)
            return;
        _settings.ModsDirectory = path;
        ModsPathBox.Text = path;
        SettingsModsPathBox.Text = path;
        try
        {
            SaveCurrentSettings();
            RefreshAll();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError("Could not save settings", error);
        }
    }

    private void BrowsePacksPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your Texture Loader packs folder", _settings.TexturePacksDirectory);
        if (path is null)
            return;
        _settings.TexturePacksDirectory = path;
        PacksPathBox.Text = path;
        SettingsPacksPathBox.Text = path;
        try
        {
            SaveCurrentSettings();
            RefreshAll();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError("Could not save settings", error);
        }
    }

    private void BrowseGamePath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your Geometry Dash folder", _settings.GameDirectory);
        if (path is null)
            return;
        GamePathBox.Text = path;
        SettingsGamePathUpdated(path);
    }

    private void BrowseSettingsModsPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your Geode mods folder", SettingsModsPathBox.Text);
        if (path is not null)
            SettingsModsPathBox.Text = path;
    }

    private void BrowseSettingsPacksPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your Texture Loader packs folder", SettingsPacksPathBox.Text);
        if (path is not null)
            SettingsPacksPathBox.Text = path;
    }

    private void BrowseScreenshotPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose your screenshot folder", SettingsScreenshotPathBox.Text);
        if (path is not null)
            SettingsScreenshotPathBox.Text = path;
    }

    private void BrowseRecordingPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose where DashDeck recordings are saved", SettingsRecordingPathBox.Text);
        if (path is not null)
            SettingsRecordingPathBox.Text = path;
    }

    private void BrowseGeodeInstallerPath_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectFolder("Choose where Geode installers are saved", SettingsGeodeInstallerPathBox.Text);
        if (path is not null)
            SettingsGeodeInstallerPathBox.Text = path;
    }

    private static string? SelectFolder(string title, string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private void SettingsGamePathUpdated(string path)
    {
        _settings.GameDirectory = path;
        if (string.IsNullOrWhiteSpace(SettingsModsPathBox.Text)
            || !Directory.Exists(SettingsModsPathBox.Text))
            SettingsModsPathBox.Text = GamePaths.FindModsDirectory(path);
        if (string.IsNullOrWhiteSpace(SettingsPacksPathBox.Text)
            || !Directory.Exists(SettingsPacksPathBox.Text))
            SettingsPacksPathBox.Text = GamePaths.FindTexturePacksDirectory(path);
    }

    private void SavePaths_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(GamePathBox.Text) && !Directory.Exists(GamePathBox.Text))
        {
            MessageBox.Show(this, "The Geometry Dash folder does not exist.", "Invalid game folder",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(SettingsModsPathBox.Text)
            || string.IsNullOrWhiteSpace(SettingsPacksPathBox.Text)
            || string.IsNullOrWhiteSpace(SettingsScreenshotPathBox.Text)
            || string.IsNullOrWhiteSpace(SettingsRecordingPathBox.Text)
            || string.IsNullOrWhiteSpace(SettingsGeodeInstallerPathBox.Text))
        {
            MessageBox.Show(this, "Choose mods, texture packs, screenshot, recording, and Geode installer folders.",
                "Folders required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string modsDirectory;
        string texturePacksDirectory;
        string screenshotDirectory;
        string recordingDirectory;
        string geodeInstallerDirectory;
        try
        {
            modsDirectory = Path.GetFullPath(SettingsModsPathBox.Text.Trim());
            texturePacksDirectory = Path.GetFullPath(SettingsPacksPathBox.Text.Trim());
            screenshotDirectory = Path.GetFullPath(SettingsScreenshotPathBox.Text.Trim());
            recordingDirectory = Path.GetFullPath(SettingsRecordingPathBox.Text.Trim());
            geodeInstallerDirectory = Path.GetFullPath(SettingsGeodeInstallerPathBox.Text.Trim());
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ShowError("Invalid screenshot folder path", error);
            return;
        }

        _settings.GameDirectory = GamePathBox.Text.Trim();
        _settings.ModsDirectory = modsDirectory;
        _settings.TexturePacksDirectory = texturePacksDirectory;
        _settings.ScreenshotDirectory = screenshotDirectory;
        _settings.RecordingDirectory = recordingDirectory;
        _settings.GeodeInstallerDirectory = geodeInstallerDirectory;
        _settings.RecordingQuality = (RecordingQualitySettingBox.SelectedItem as ComboBoxItem)
            ?.Content?.ToString() switch
        {
            "High" => "High",
            "Small" => "Small",
            _ => "Balanced"
        };
        _settings.RecordingFrameRate = RecordingFrameRateSettingBox.SelectedIndex == 0 ? 30 : 60;
        _settings.ScreenshotFormat = (ScreenshotFormatBox.SelectedItem as ComboBoxItem)
            ?.Content?.ToString() switch
        {
            "JPEG" => "JPEG",
            "SVG" => "SVG",
            _ => "PNG"
        };
        _settings.OverlayOpacity = OverlayOpacitySlider.Value;
        _settings.OverlayShowFps = OverlayShowFpsCheckBox.IsChecked == true;
        _settings.OverlayShowCpuGpu = OverlayShowCpuGpuCheckBox.IsChecked == true;
        _settings.OverlayShowSessionInfo = OverlayShowSessionInfoCheckBox.IsChecked == true;
        _settings.OverlayShowVolume = OverlayShowVolumeCheckBox.IsChecked == true;
        _settings.OverlayCompact = OverlayCompactCheckBox.IsChecked == true;
        _settings.OverlayHotkey = (OverlayHotkeyBox.SelectedItem as ComboBoxItem)
            ?.Content?.ToString() ?? "F10";
        _settings.OverlayCorner = (OverlayCornerBox.SelectedItem as ComboBoxItem)
            ?.Tag?.ToString() ?? "TopLeft";
        _settings.OverlayScale = OverlayScaleSlider.Value;
        _settings.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Midnight";
        _settings.AccentColor = (AccentColorBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Mint";
        _settings.LaunchAtStartup = LaunchAtStartupCheckBox.IsChecked == true;

        try
        {
            UpdateStartupRegistration(_settings.LaunchAtStartup);
            SaveCurrentSettings();
            ApplyTheme(_settings.Theme, _settings.AccentColor);
            _gameOverlay.Opacity = _settings.OverlayOpacity;
            _gameOverlay.SetOptions(
                _settings.OverlayShowFps,
                _settings.OverlayShowCpuGpu,
                _settings.OverlayShowSessionInfo,
                _settings.OverlayShowVolume,
                _settings.OverlayCompact,
                _settings.OverlayHotkey);
            _gameOverlay.SetScale(_settings.OverlayScale);
            if (_gameOverlay.IsVisible)
                PositionGameOverlay();
            if (IsInitialized)
                UpdateOverlayHotkey();
            RefreshAll();
            SetStatus("Settings saved.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            ShowError("Could not save settings", error);
        }
    }

    private void SaveCurrentSettings() => SettingsStore.Save(_settings);

    private static void UpdateStartupRegistration(bool enabled)
    {
        const string startupKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string valueName = "DashDeck";
        if (!enabled)
        {
            using var existingKey = Registry.CurrentUser.OpenSubKey(startupKeyPath, writable: true);
            existingKey?.DeleteValue(valueName, throwOnMissingValue: false);
            return;
        }

        using var startupKey = Registry.CurrentUser.OpenSubKey(startupKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(startupKeyPath, writable: true)
            ?? throw new InvalidOperationException("Could not open the current-user startup registry key.");
        var executablePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not determine DashDeck's executable path.");
        startupKey.SetValue(valueName, $"\"{executablePath}\"");
    }

    private void OverlayOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayOpacityValue is not null)
            OverlayOpacityValue.Text = $"{e.NewValue:P0}";
        if (_gameOverlay is not null)
            _gameOverlay.Opacity = e.NewValue;
    }

    private void OverlayScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayScaleValue is not null)
            OverlayScaleValue.Text = $"{e.NewValue:P0}";
        if (_gameOverlay is not null)
        {
            _gameOverlay.SetScale(e.NewValue);
            if (_gameOverlay.IsVisible)
                PositionGameOverlay();
        }
    }

    private void CreateFullBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Create DashDeck backup",
            Filter = "DashDeck backup (*.dashdeckbackup)|*.dashdeckbackup|ZIP archive (*.zip)|*.zip",
            FileName = $"DashDeck-{DateTime.Now:yyyyMMdd-HHmmss}.dashdeckbackup",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            SaveCurrentSettings();
            _fullBackupService.Create(dialog.FileName, _settings);
            SetStatus($"Full DashDeck backup created: {dialog.FileName}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException or NotSupportedException)
        {
            ShowError("Could not create DashDeck backup", error);
        }
    }

    private void RestoreFullBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Restore DashDeck backup",
            Filter = "DashDeck backup (*.dashdeckbackup;*.zip)|*.dashdeckbackup;*.zip|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;
        if (MessageBox.Show(this,
                "Restore settings and add backed-up profiles and texture packs? Existing pack names will be kept and restored copies renamed. DashDeck settings will be replaced.",
                "Restore DashDeck backup", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            var result = _fullBackupService.Restore(dialog.FileName);
            try
            {
                UpdateStartupRegistration(SettingsStore.Load().LaunchAtStartup);
            }
            catch (Exception startupError) when (startupError is IOException
                or UnauthorizedAccessException or System.Security.SecurityException
                or System.ComponentModel.Win32Exception)
            {
                result += $"\nStartup registration could not be updated: {startupError.Message}";
            }
            MessageBox.Show(this, $"{result}\nRestart DashDeck to apply restored settings.",
                "Backup restored", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException or NotSupportedException
            or JsonException or AggregateException)
        {
            ShowError("Could not restore DashDeck backup", error);
        }
    }

    private void OpenGameFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_settings.GameDirectory);

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        UpdateOverlayHotkey();
        UpdateRecordingHotkey();
    }

    private void UpdateRecordingHotkey()
    {
        GlobalOverlayHotkeyHook? startStopHook = null;
        GlobalOverlayHotkeyHook? pauseHook = null;
        try
        {
            startStopHook = new GlobalOverlayHotkeyHook(0x52, requireControl: true, requireShift: true)
            {
                IsEnabled = () => true
            };
            startStopHook.HotkeyPressed += (_, _) => Dispatcher.BeginInvoke(
                new Action(() => Overlay_RecordingRequested(this, EventArgs.Empty)));
            pauseHook = new GlobalOverlayHotkeyHook(0x50, requireControl: true, requireShift: true)
            {
                IsEnabled = () => _recordingPath is not null
            };
            pauseHook.HotkeyPressed += (_, _) => Dispatcher.BeginInvoke(
                new Action(() => Overlay_RecordingPauseRequested(this, EventArgs.Empty)));
            _recordingHotkey?.Dispose();
            _recordingPauseHotkey?.Dispose();
            _recordingHotkey = startStopHook;
            _recordingPauseHotkey = pauseHook;
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            startStopHook?.Dispose();
            pauseHook?.Dispose();
            SetStatus($"Could not enable the Ctrl+Shift+R recording hotkey: {error.Message}", true);
        }
    }

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose)
            return;

        if (_recordingStopping)
        {
            e.Cancel = true;
            while (_recordingStopping)
                await Task.Delay(100);
            Close();
            return;
        }

        var closeAfterCleanup = false;
        if (_recordingPath is not null)
        {
            e.Cancel = true;
            await StopRecordingAsync();
            if (_recordingPath is not null)
                return;
            closeAfterCleanup = true;
        }

        if (closeAfterCleanup)
        {
            _allowClose = true;
            Close();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        if (_activeGameSessionStartedAt is not null)
            CompleteActiveGameSession(DateTime.Now);
        _gameStatusTimer.Stop();
        _focusTimer.Stop();
        _notificationTimer.Stop();
        _texturePackCancellation?.Cancel();
        _globalOverlayHotkey?.Dispose();
        _recordingHotkey?.Dispose();
        _recordingPauseHotkey?.Dispose();
        _gamePerformanceMonitor.Dispose();
        _gameOverlay.Close();
        if (_gameProcessController.IsFrozen)
        {
            try
            {
                _gameProcessController.Thaw();
            }
            catch (Exception error) when (error is AggregateException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                MessageBox.Show($"DashDeck could not thaw Geometry Dash while closing:\n{error.Message}",
                    "Could not thaw Geometry Dash", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void ToggleGameOverlay()
    {
        if (!_gameRunning)
            return;

        if (_gameOverlay.IsVisible)
        {
            HideGameOverlay();
            return;
        }

        _gameOverlay.SetGameState(true, _gameProcessController.IsFrozen);
        var metrics = GetGameMetrics();
        _gameOverlay.SetGameInfo(
            metrics.StartedAt,
            metrics.MemoryBytes,
            metrics.CpuPercent,
            metrics.GpuPercent,
            metrics.FramesPerSecond,
            metrics.FrameTimeMilliseconds,
            metrics.Error);
        PositionGameOverlay();
        _gameOverlay.Show();
        _gameOverlay.Activate();
    }

    private void PositionGameOverlay()
    {
        var area = SystemParameters.WorkArea;
        const double margin = 12;
        var right = _settings.OverlayCorner.EndsWith("Right", StringComparison.Ordinal);
        var bottom = _settings.OverlayCorner.StartsWith("Bottom", StringComparison.Ordinal);
        _gameOverlay.Left = right
            ? area.Right - _gameOverlay.Width - margin
            : area.Left + margin;
        _gameOverlay.Top = bottom
            ? area.Bottom - _gameOverlay.Height - margin
            : area.Top + margin;
    }

    private void HideGameOverlay()
    {
        if (_recordingPath is not null)
        {
            _gameOverlay.SetStatus("Stop the recording before hiding the overlay.");
            return;
        }

        _gameOverlay.Hide();
        var games = Process.GetProcessesByName("GeometryDash");
        try
        {
            var gameWindow = games.FirstOrDefault(process => process.MainWindowHandle != IntPtr.Zero)
                ?.MainWindowHandle ?? IntPtr.Zero;
            if (gameWindow != IntPtr.Zero)
                NativeMethods.SetForegroundWindow(gameWindow);
        }
        finally
        {
            foreach (var game in games)
                game.Dispose();
        }
    }

    private void UpdateGameStatus()
    {
        _gameProcessController.ResumeExitedProcesses();
        UpdateGameToggleButton();
        if (_recordingPath is not null)
            _gameOverlay.SetRecordingState(
                true, elapsed: _recordingStopwatch.Elapsed, paused: _recordingPaused);
        if (_gameRunning)
        {
            GameMetrics? metrics = null;
            if (_gameOverlay.IsVisible || PerformancePage.Visibility == Visibility.Visible)
                metrics = GetGameMetrics();
            if (_gameOverlay.IsVisible && metrics is not null)
            {
                _gameOverlay.SetGameState(true, _gameProcessController.IsFrozen);
                _gameOverlay.SetGameInfo(
                    metrics.StartedAt,
                    metrics.MemoryBytes,
                    metrics.CpuPercent,
                    metrics.GpuPercent,
                    metrics.FramesPerSecond,
                    metrics.FrameTimeMilliseconds,
                    metrics.Error);
            }
            if (PerformancePage.Visibility == Visibility.Visible && metrics is not null)
                UpdatePerformanceMetrics(metrics);
            return;
        }

        if (PerformancePage.Visibility == Visibility.Visible)
            SetPerformanceNotRunning();
        if (_gameOverlay.IsVisible)
        {
            if (_recordingPath is not null)
            {
                _gameOverlay.SetGameState(false, false);
                return;
            }

            _gameOverlay.Hide();
        }
    }

    private async void Overlay_CloseGameRequested(object? sender, EventArgs e)
    {
        if (MessageBox.Show(this, "Close Geometry Dash? Unsaved progress may be lost.",
            "Close Geometry Dash", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            if (_gameProcessController.IsFrozen)
                _gameProcessController.Thaw();
            if (await CloseGameProcessesAsync())
            {
                _gameOverlay.SetStatus("Geometry Dash closed.");
                _gameOverlay.Hide();
            }
        }
        catch (Exception error) when (error is InvalidOperationException
            or System.ComponentModel.Win32Exception or AggregateException)
        {
            ShowOverlayError("Could not close Geometry Dash", error);
        }
    }

    private void Overlay_FreezeToggleRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_gameProcessController.IsFrozen)
            {
                _gameProcessController.Thaw();
                _gameOverlay.SetGameState(_gameRunning, false, "Geometry Dash thawed.");
            }
            else
            {
                _gameProcessController.Freeze();
                _gameOverlay.SetGameState(
                    _gameRunning,
                    true,
                    $"Game frozen. Press {_settings.OverlayHotkey} and choose Thaw GD to resume.");
            }
        }
        catch (Exception error) when (error is InvalidOperationException
            or System.ComponentModel.Win32Exception or AggregateException)
        {
            ShowOverlayError("Could not change Geometry Dash state", error);
        }
    }

    private void Overlay_OpenPacksRequested(object? sender, EventArgs e) =>
        OpenFolder(_settings.TexturePacksDirectory);

    private void Overlay_OpenModsRequested(object? sender, EventArgs e) =>
        OpenFolder(_settings.ModsDirectory);

    private void Overlay_OpenScreenshotsRequested(object? sender, EventArgs e) =>
        OpenFolder(_settings.ScreenshotDirectory);

    private void Overlay_OpenGameFolderRequested(object? sender, EventArgs e) =>
        OpenFolder(_settings.GameDirectory);

    private void Overlay_VolumeChanged(float volume)
    {
        try
        {
            _audioVolumeController.SetVolume(volume);
            UpdateOverlayVolume();
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            _gameOverlay.SetStatus($"Could not change system volume: {error.Message}");
        }
    }

    private void Overlay_MuteRequested(object? sender, EventArgs e)
    {
        try
        {
            _audioVolumeController.ToggleMute();
            UpdateOverlayVolume();
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            _gameOverlay.SetStatus($"Could not change system mute: {error.Message}");
        }
    }

    private void UpdateOverlayVolume()
    {
        try
        {
            var state = _audioVolumeController.GetState();
            _gameOverlay.SetVolumeState(state.Volume, state.IsMuted);
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            _gameOverlay.SetStatus($"System volume controls are unavailable: {error.Message}");
        }
    }

    private async void Overlay_RecordingRequested(object? sender, EventArgs e)
    {
        if (_recordingStopping)
            return;
        if (_recordingPath is not null)
        {
            await StopRecordingAsync();
            return;
        }

        var options = new RecordingOptionsWindow(
            _settings.RecordingDirectory,
            _settings.RecordingQuality,
            _settings.RecordingFrameRate,
            _settings.MicrophoneDeviceId)
        {
            Owner = this
        };
        if (options.ShowDialog() != true)
            return;
        if (options.CaptureTarget == RecordingCaptureTarget.GameWindow
            && GetGameWindowHandle() == IntPtr.Zero)
        {
            _gameOverlay.SetStatus("Could not find the Geometry Dash window to record.");
            return;
        }

        try
        {
            _settings.RecordingQuality = options.Quality switch
            {
                RecordingQuality.High => "High",
                RecordingQuality.Small => "Small",
                _ => "Balanced"
            };
            _settings.RecordingFrameRate = options.FrameRate;
            if (options.MicrophoneDeviceId is not null)
                _settings.MicrophoneDeviceId = options.MicrophoneDeviceId;
            SaveCurrentSettings();
            var recordingDirectory = _settings.RecordingDirectory;
            Directory.CreateDirectory(recordingDirectory);
            var recordingStem = $"DashDeck-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
            var finalPath = Path.Combine(recordingDirectory, $"{recordingStem}.mp4");
            _recordingPath = finalPath;
            _recordingVideoPaths.Clear();
            _recordingAudioPaths.Clear();
            _audioLoopbackRecorders.Clear();
            _recordingStopping = false;
            _recordingPaused = false;
            _recordingCaptureTarget = options.CaptureTarget;
            _recordingQuality = options.Quality;
            _recordingFrameRate = options.FrameRate;
            _recordingStartedAt = DateTime.Now;
            _recordingStopwatch.Restart();
            StartVideoCaptureSegment();

            var audioSources = new List<(string Suffix, bool Loopback, string? DeviceId)>();
            if (options.IncludeSystemAudio)
                audioSources.Add(("system", true, null));
            if (options.IncludeMicrophone && options.MicrophoneDeviceId is string microphoneDeviceId)
                audioSources.Add(("microphone", false, microphoneDeviceId));
            foreach (var (suffix, loopback, deviceId) in audioSources)
            {
                var audioPath = Path.Combine(recordingDirectory, $"{recordingStem}.{suffix}.wav");
                var audioRecorder = new AudioLoopbackRecorder(audioPath, loopback, deviceId);
                try
                {
                    audioRecorder.Start();
                    _audioLoopbackRecorders.Add(audioRecorder);
                    _recordingAudioPaths.Add(audioPath);
                }
                catch
                {
                    audioRecorder.Dispose();
                    await StopRecordingAsync();
                    throw;
                }
            }

            _gameOverlay.SetRecordingState(
                true, $"Recording to {finalPath}", _recordingStopwatch.Elapsed);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or NotSupportedException
            or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            if (_recordingPath is not null && _recordingProcess is not null)
            {
                await StopRecordingAsync();
            }
            else if (_recordingPath is not null)
            {
                _recordingPath = null;
                _recordingVideoPath = null;
                _recordingVideoPaths.Clear();
                _recordingStopwatch.Reset();
            }
            ShowOverlayError("Could not start recording", error);
        }
    }

    private async void Overlay_RecordingPauseRequested(object? sender, EventArgs e)
    {
        if (_recordingPath is null || _recordingStopping)
            return;

        try
        {
            if (_recordingPaused)
            {
                StartVideoCaptureSegment();
                foreach (var recorder in _audioLoopbackRecorders)
                    recorder.SetPaused(false);
                _recordingPaused = false;
                _recordingStopwatch.Start();
                _gameOverlay.SetRecordingState(
                    true, "Recording resumed.", _recordingStopwatch.Elapsed);
            }
            else
            {
                foreach (var recorder in _audioLoopbackRecorders)
                    recorder.SetPaused(true);
                await StopCurrentVideoSegmentAsync();
                _recordingPaused = true;
                _recordingStopwatch.Stop();
                _gameOverlay.SetRecordingState(
                    true, "Recording paused.", _recordingStopwatch.Elapsed, paused: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception
            or System.Runtime.InteropServices.COMException or TimeoutException
            or ArgumentException or NotSupportedException)
        {
            foreach (var recorder in _audioLoopbackRecorders)
                recorder.SetPaused(_recordingPaused);
            _gameOverlay.SetStatus($"Could not pause or resume recording: {error.Message}");
        }
    }

    private void StartVideoCaptureSegment()
    {
        var finalPath = _recordingPath
            ?? throw new InvalidOperationException("There is no active recording session.");
        var directory = Path.GetDirectoryName(finalPath)!;
        var stem = Path.GetFileNameWithoutExtension(finalPath);
        var videoPath = Path.Combine(directory, $"{stem}.part-{_recordingVideoPaths.Count:D3}.mp4");
        var process = new Process
        {
            StartInfo = CreateVideoCaptureStartInfo(
                _recordingCaptureTarget, videoPath, directory, _recordingFrameRate, _recordingQuality),
            EnableRaisingEvents = true
        };
        process.Exited += (_, _) =>
            Dispatcher.BeginInvoke(new Action(() => _ = FinishRecordingAsync(process)));
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("FFmpeg did not start.");
        }

        _recordingProcess = process;
        _recordingVideoPath = videoPath;
        _recordingErrorOutput = process.StandardError.ReadToEndAsync();
    }

    private async Task StopCurrentVideoSegmentAsync()
    {
        var process = _recordingProcess;
        if (process is null)
            return;

        _recordingStopping = true;
        try
        {
            if (!process.HasExited)
            {
                await process.StandardInput.WriteLineAsync("q");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }

            var errorOutput = await (_recordingErrorOutput ?? Task.FromResult(""));
            if (process.ExitCode != 0)
            {
                var exitError = new InvalidDataException(
                    $"FFmpeg exited with code {process.ExitCode}. {errorOutput}".Trim());
                _recordingProcess = null;
                _recordingVideoPath = null;
                _recordingErrorOutput = null;
                process.Dispose();
                throw exitError;
            }
            if (_recordingVideoPath is string videoPath && File.Exists(videoPath))
                _recordingVideoPaths.Add(videoPath);
            _recordingProcess = null;
            _recordingVideoPath = null;
            _recordingErrorOutput = null;
            process.Dispose();
        }
        finally
        {
            _recordingStopping = false;
        }
    }

    private async Task StopRecordingAsync()
    {
        if (_recordingPath is null || _recordingStopping)
            return;

        _gameOverlay.SetRecordingState(
            true, "Finishing recording…", _recordingStopwatch.Elapsed, _recordingPaused);
        try
        {
            await StopCurrentVideoSegmentAsync();
            _recordingStopwatch.Stop();
            await CompleteRecordingSessionAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception
            or System.Runtime.InteropServices.COMException or TimeoutException)
        {
            var finalized = false;
            if (_recordingPath is not null && _recordingProcess is null)
            {
                _recordingStopwatch.Stop();
                await CompleteRecordingSessionAsync(error);
                finalized = true;
            }
            if (!finalized)
                ShowOverlayError("Could not stop recording", error);
        }
    }

    private async Task FinishRecordingAsync(Process process)
    {
        if (!ReferenceEquals(process, _recordingProcess) || _recordingStopping)
            return;

        var videoPath = _recordingVideoPath;
        var errorOutput = await (_recordingErrorOutput ?? Task.FromResult(""));
        if (!ReferenceEquals(process, _recordingProcess) || _recordingStopping)
            return;
        var exitCode = process.ExitCode;
        if (exitCode == 0 && videoPath is not null && File.Exists(videoPath))
            _recordingVideoPaths.Add(videoPath);
        _recordingProcess = null;
        _recordingVideoPath = null;
        _recordingErrorOutput = null;
        _recordingStopwatch.Stop();
        process.Dispose();
        await CompleteRecordingSessionAsync(exitCode == 0
            ? null
            : new InvalidDataException($"FFmpeg exited with code {exitCode}. {errorOutput}".Trim()));
    }

    private async Task CompleteRecordingSessionAsync(Exception? segmentError = null)
    {
        var finalPath = _recordingPath;
        var videoPaths = _recordingVideoPaths.ToArray();
        var audioPaths = _recordingAudioPaths.ToArray();
        var audioRecorders = _audioLoopbackRecorders.ToArray();
        var joinedVideoPath = finalPath is null ? null : $"{finalPath}.joined.mp4";
        _recordingStopping = true;
        _recordingPath = null;
        _recordingVideoPath = null;
        _recordingVideoPaths.Clear();
        _recordingAudioPaths.Clear();
        _audioLoopbackRecorders.Clear();
        _recordingErrorOutput = null;
        _recordingPaused = false;
        _recordingStopping = false;
        _recordingStartedAt = null;

        try
        {
            foreach (var audioRecorder in audioRecorders)
                await audioRecorder.StopAsync();
            if (segmentError is not null)
                throw segmentError;
            if (finalPath is null || videoPaths.Length == 0)
                throw new InvalidDataException("The recording did not produce any video segments.");

            var sourceVideoPath = videoPaths.Length == 1
                ? videoPaths[0]
                : joinedVideoPath!;
            if (videoPaths.Length > 1)
                await ConcatenateVideoSegmentsAsync(videoPaths, sourceVideoPath);
            if (audioPaths.Length > 0)
                await MuxRecordingAsync(sourceVideoPath, audioPaths, finalPath);
            else
                File.Move(sourceVideoPath, finalPath);

            foreach (var audioPath in audioPaths)
                File.Delete(audioPath);
            foreach (var videoPath in videoPaths)
            {
                if (File.Exists(videoPath))
                    File.Delete(videoPath);
            }
            if (joinedVideoPath is not null && File.Exists(joinedVideoPath))
                File.Delete(joinedVideoPath);
            _gameOverlay.SetRecordingState(false, $"Saved recording: {finalPath}");
            SetStatus($"Recording saved: {finalPath}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception
            or System.Runtime.InteropServices.COMException or TimeoutException
            or ArgumentException or NotSupportedException)
        {
            var temporaryFiles = string.Join(", ",
                videoPaths.Concat(audioPaths).Where(File.Exists));
            ShowOverlayError(
                "Could not finish recording",
                new IOException($"{error.Message} Temporary recording files: {temporaryFiles}", error));
            _gameOverlay.SetRecordingState(false);
        }
        finally
        {
            foreach (var audioRecorder in audioRecorders)
                audioRecorder.Dispose();
            _recordingStopwatch.Reset();
            _recordingStopping = false;
            if (RecordingsPage.Visibility == Visibility.Visible)
                RefreshRecordingLibrary();
        }
    }

    private static async Task ConcatenateVideoSegmentsAsync(
        IReadOnlyList<string> videoPaths, string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath)!;
        var listPath = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(outputPath)}.concat.txt");
        File.WriteAllLines(listPath,
            videoPaths.Select(path => $"file '{Path.GetFileName(path)}'"),
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var startInfo = new ProcessStartInfo
        {
            FileName = FindFfmpegExecutable(),
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "concat", "-safe", "0", "-i", listPath,
            "-c", "copy", "-movflags", "+faststart", outputPath
        })
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("FFmpeg did not start to join recording segments.");
        var errorOutput = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var error = await errorOutput;
        if (process.ExitCode != 0)
            throw new InvalidDataException($"FFmpeg could not join recording segments: {error}".Trim());
        File.Delete(listPath);
    }

    private static ProcessStartInfo CreateVideoCaptureStartInfo(
        RecordingCaptureTarget target,
        string outputPath,
        string workingDirectory,
        int frameRate,
        RecordingQuality quality)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = FindFfmpegExecutable(),
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true
        };
        var arguments = startInfo.ArgumentList;
        arguments.Add("-hide_banner");
        arguments.Add("-loglevel");
        arguments.Add("error");
        arguments.Add("-y");
        arguments.Add("-f");
        arguments.Add("gdigrab");
        arguments.Add("-framerate");
        arguments.Add(frameRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
        arguments.Add("-i");
        arguments.Add(target == RecordingCaptureTarget.PrimaryScreen
            ? "desktop"
            : "title=Geometry Dash");
        arguments.Add("-an");
        arguments.Add("-vf");
        arguments.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        arguments.Add("-c:v");
        arguments.Add("libx264");
        arguments.Add("-preset");
        arguments.Add(quality == RecordingQuality.High ? "veryfast" : "ultrafast");
        arguments.Add("-crf");
        arguments.Add(quality switch
        {
            RecordingQuality.High => "18",
            RecordingQuality.Small => "28",
            _ => "23"
        });
        arguments.Add("-pix_fmt");
        arguments.Add("yuv420p");
        arguments.Add("-movflags");
        arguments.Add("+faststart");
        arguments.Add(outputPath);
        return startInfo;
    }

    private static string FindFfmpegExecutable()
    {
        var searchPath = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(searchPath))
        {
            foreach (var directory in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(directory.Trim('"'), "ffmpeg.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        throw new FileNotFoundException(
            "FFmpeg was not found on PATH. Install FFmpeg to enable DashDeck screen recording.");
    }

    private static async Task MuxRecordingAsync(
        string videoPath, IReadOnlyList<string> audioPaths, string outputPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = FindFfmpegExecutable(),
            WorkingDirectory = Path.GetDirectoryName(outputPath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        var arguments = startInfo.ArgumentList;
        arguments.Add("-hide_banner");
        arguments.Add("-loglevel");
        arguments.Add("error");
        arguments.Add("-y");
        arguments.Add("-i");
        arguments.Add(videoPath);
        foreach (var audioPath in audioPaths)
        {
            arguments.Add("-i");
            arguments.Add(audioPath);
        }

        if (audioPaths.Count == 1)
        {
            arguments.Add("-map");
            arguments.Add("0:v:0");
            arguments.Add("-map");
            arguments.Add("1:a:0");
        }
        else
        {
            var filter = string.Concat(Enumerable.Range(1, audioPaths.Count)
                .Select(index => $"[{index}:a:0]"));
            filter += $"amix=inputs={audioPaths.Count}:duration=longest:dropout_transition=2[aout]";
            arguments.Add("-filter_complex");
            arguments.Add(filter);
            arguments.Add("-map");
            arguments.Add("0:v:0");
            arguments.Add("-map");
            arguments.Add("[aout]");
        }

        arguments.Add("-c:v");
        arguments.Add("copy");
        arguments.Add("-c:a");
        arguments.Add("aac");
        arguments.Add("-b:a");
        arguments.Add("192k");
        arguments.Add("-shortest");
        arguments.Add("-movflags");
        arguments.Add("+faststart");
        arguments.Add(outputPath);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("FFmpeg did not start to combine the audio and video.");
        var errorOutput = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var error = await errorOutput;
        if (process.ExitCode != 0)
            throw new InvalidDataException($"FFmpeg could not combine audio and video: {error}".Trim());
    }

    private async void Overlay_ScreenshotRequested(object? sender, EventArgs e)
    {
        var gameWindow = GetGameWindowHandle();
        if (gameWindow == IntPtr.Zero)
        {
            _gameOverlay.SetStatus("Could not find the Geometry Dash window.");
            return;
        }

        try
        {
            HideGameOverlay();
            await Task.Delay(150);
            var screenshot = NativeMethods.CaptureWindow(gameWindow);
            Directory.CreateDirectory(_settings.ScreenshotDirectory);
            var format = _settings.ScreenshotFormat;
            var extension = format switch
            {
                "JPEG" => "jpg",
                "SVG" => "svg",
                _ => "png"
            };
            var screenshotPath = Path.Combine(
                _settings.ScreenshotDirectory,
                $"GeometryDash-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}");
            if (format == "SVG")
            {
                using var imageStream = new MemoryStream();
                var pngEncoder = new PngBitmapEncoder();
                pngEncoder.Frames.Add(BitmapFrame.Create(screenshot));
                pngEncoder.Save(imageStream);
                var image = Convert.ToBase64String(imageStream.ToArray());
                var svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{screenshot.PixelWidth}\" height=\"{screenshot.PixelHeight}\" viewBox=\"0 0 {screenshot.PixelWidth} {screenshot.PixelHeight}\"><image width=\"{screenshot.PixelWidth}\" height=\"{screenshot.PixelHeight}\" xlink:href=\"data:image/png;base64,{image}\"/></svg>";
                File.WriteAllText(screenshotPath, svg, new System.Text.UTF8Encoding(false));
            }
            else
            {
                using var stream = File.Create(screenshotPath);
                BitmapEncoder encoder = format == "JPEG"
                    ? new JpegBitmapEncoder { QualityLevel = 95 }
                    : new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(screenshot));
                encoder.Save(stream);
            }

            _gameOverlay.SetStatus($"Screenshot saved: {screenshotPath}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowOverlayError("Could not take screenshot", error);
        }
    }

    private static IntPtr GetGameWindowHandle()
    {
        var games = Process.GetProcessesByName("GeometryDash");
        try
        {
            return games.FirstOrDefault(process => process.MainWindowHandle != IntPtr.Zero)
                ?.MainWindowHandle ?? IntPtr.Zero;
        }
        finally
        {
            foreach (var game in games)
                game.Dispose();
        }
    }

    private GameMetrics GetGameMetrics()
    {
        var games = Process.GetProcessesByName("GeometryDash");
        try
        {
            string? firstError = null;
            foreach (var game in games)
            {
                try
                {
                    if (game.HasExited)
                        continue;
                    var performance = _gamePerformanceMonitor.Sample(game.Id, game.TotalProcessorTime);
                    return new GameMetrics(
                        game.StartTime,
                        game.WorkingSet64,
                        performance.CpuPercent,
                        performance.GpuPercent,
                        performance.FramesPerSecond,
                        performance.FrameTimeMilliseconds,
                        performance.Error);
                }
                catch (Exception error) when (error is InvalidOperationException
                    or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
                {
                    firstError ??= error.Message;
                }
            }

            return new GameMetrics(null, null, null, null, null, null, firstError);
        }
        finally
        {
            foreach (var game in games)
                game.Dispose();
        }
    }

    private async void Overlay_RestartGameRequested(object? sender, EventArgs e)
    {
        if (MessageBox.Show(this, "Restart Geometry Dash now? Unsaved progress may be lost.",
            "Restart Geometry Dash", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await RestartGameAsync();
    }

    private async Task RestartGameAsync()
    {
        try
        {
            if (_gameProcessController.IsFrozen)
                _gameProcessController.Thaw();
            if (!await CloseGameProcessesAsync())
                return;

            var gamePath = Path.Combine(_settings.GameDirectory, "GeometryDash.exe");
            if (!File.Exists(gamePath))
                throw new FileNotFoundException("GeometryDash.exe was not found in the configured game folder.", gamePath);

            Process.Start(new ProcessStartInfo
            {
                FileName = gamePath,
                WorkingDirectory = _settings.GameDirectory,
                UseShellExecute = true
            });
            _gameOverlay.SetStatus("Geometry Dash restarted.");
        }
        catch (Exception error) when (error is InvalidOperationException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException or IOException
            or AggregateException)
        {
            ShowOverlayError("Could not restart Geometry Dash", error);
        }
    }

    private async Task<bool> CloseGameProcessesAsync()
    {
        var games = Process.GetProcessesByName("GeometryDash");
        try
        {
            foreach (var game in games)
            {
                if (game.HasExited)
                    continue;

                game.CloseMainWindow();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try
                {
                    await game.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    if (MessageBox.Show(this,
                        "Geometry Dash did not close normally. Force-close it?",
                        "Force close Geometry Dash", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                        != MessageBoxResult.Yes)
                        return false;
                    if (!game.HasExited)
                        game.Kill();
                    await game.WaitForExitAsync();
                }
            }

            return true;
        }
        finally
        {
            foreach (var game in games)
                game.Dispose();
        }
    }

    private void ShowOverlayError(string title, Exception error)
    {
        _gameOverlay.SetStatus($"{title}: {error.Message}");
        MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private async void GameToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var runningGames = Process.GetProcessesByName("GeometryDash");
        if (runningGames.Length > 0)
        {
            foreach (var game in runningGames)
                game.Dispose();

            if (MessageBox.Show(this,
                "Close Geometry Dash now? Any unsaved progress may be lost.",
                "Close Geometry Dash", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            GameToggleButton.IsEnabled = false;
            try
            {
                if (_gameProcessController.IsFrozen)
                    _gameProcessController.Thaw();
                if (await CloseGameProcessesAsync())
                    SetStatus("Geometry Dash closed.");
            }
            catch (Exception error) when (error is InvalidOperationException
                or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException)
            {
                ShowError("Could not close Geometry Dash", error);
            }
            finally
            {
                GameToggleButton.IsEnabled = true;
                UpdateGameToggleButton();
            }

            return;
        }

        var gamePath = Path.Combine(_settings.GameDirectory, "GeometryDash.exe");
        if (!File.Exists(gamePath))
        {
            SetStatus("GeometryDash.exe was not found. Check the game folder in Settings.", true);
            MessageBox.Show(this, "GeometryDash.exe was not found in the configured game folder.",
                "Game not found", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = gamePath,
                WorkingDirectory = _settings.GameDirectory,
                UseShellExecute = true
            });
            SetStatus("Launching Geometry Dash…");
            UpdateGameToggleButton();
        }
        catch (Exception error) when (error is InvalidOperationException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            ShowError("Could not launch Geometry Dash", error);
        }
    }

    private void UpdateGameToggleButton()
    {
        if (GameToggleButton is null)
            return;

        var runningGames = Process.GetProcessesByName("GeometryDash");
        var isRunning = runningGames.Length > 0;
        if (isRunning && !_gameRunning)
            _activeGameSessionStartedAt = DateTime.Now;
        else if (!isRunning && _gameRunning)
            CompleteActiveGameSession(DateTime.Now);
        _gameRunning = isRunning;
        foreach (var game in runningGames)
            game.Dispose();
        GameToggleButton.Content = isRunning ? "Close Geometry Dash" : "Open Geometry Dash";
        GameToggleButton.Style = (Style)FindResource(isRunning ? "DangerButton" : "PrimaryButton");
    }

    private static class NativeMethods
    {
        private const uint SrcCopy = 0x00CC0020;
        private const uint CaptureBlt = 0x40000000;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        internal static BitmapSource CaptureWindow(IntPtr window)
        {
            if (!GetWindowRect(window, out var bounds))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            if (width <= 0 || height <= 0)
                throw new InvalidOperationException("Geometry Dash has no capturable window area.");

            var sourceDc = GetWindowDC(window);
            if (sourceDc == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

            var memoryDc = CreateCompatibleDC(sourceDc);
            var bitmap = IntPtr.Zero;
            var previousObject = IntPtr.Zero;
            try
            {
                if (memoryDc == IntPtr.Zero)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

                bitmap = CreateCompatibleBitmap(sourceDc, width, height);
                if (bitmap == IntPtr.Zero)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                previousObject = SelectObject(memoryDc, bitmap);
                if (previousObject == IntPtr.Zero)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                if (!BitBlt(memoryDc, 0, 0, width, height, sourceDc, 0, 0, SrcCopy | CaptureBlt))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

                var image = Imaging.CreateBitmapSourceFromHBitmap(
                    bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally
            {
                if (previousObject != IntPtr.Zero)
                    SelectObject(memoryDc, previousObject);
                if (bitmap != IntPtr.Zero)
                    DeleteObject(bitmap);
                if (memoryDc != IntPtr.Zero)
                    DeleteDC(memoryDc);
                ReleaseDC(window, sourceDc);
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetWindowDC(IntPtr window);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteDC(IntPtr dc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool BitBlt(
            IntPtr destinationDc, int x, int y, int width, int height,
            IntPtr sourceDc, int sourceX, int sourceY, uint operation);

        [StructLayout(LayoutKind.Sequential)]
        public struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

    }

    private void OpenModsFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_settings.ModsDirectory);
    private void OpenPacksFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_settings.TexturePacksDirectory);
    private void OpenGeodeFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(
        string.IsNullOrWhiteSpace(_settings.GameDirectory) ? "" : Path.Combine(_settings.GameDirectory, "geode"));

    private void OpenModsIndex_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://geode-sdk.org/mods");

    private void OpenTextureLoader_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://geode-sdk.org/mods/geode.texture-loader");

    private void OpenGeodeSite_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://geode-sdk.org/");

    private async void CheckAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckAppUpdateButton.IsEnabled = false;
        AppUpdateStatusText.Text = "Checking GitHub releases…";
        string? stagingDirectory = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://api.github.com/repos/GrahamL45/DashDeck/releases/latest");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            using var response = await Http.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream);
            var root = document.RootElement;
            var tag = root.GetProperty("tag_name").GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(tag))
                throw new InvalidDataException("The latest release has no version tag.");

            var installed = typeof(MainWindow).Assembly.GetName().Version
                ?? new Version(1, 1, 0);
            var latest = ParseReleaseVersion(tag);
            if (latest is null)
                throw new InvalidDataException($"Release version \"{tag}\" is not a valid version number.");

            if (latest <= installed)
            {
                AppUpdateStatusText.Text =
                    $"Installed version: {FormatVersion(installed)} · up to date";
                SetStatus("DashDeck is up to date.");
                return;
            }

            if (_busy || _recordingPath is not null || _recordingStopping)
                throw new InvalidOperationException("Finish the current operation or recording before updating DashDeck.");

            var asset = root.GetProperty("assets").EnumerateArray()
                .FirstOrDefault(candidate =>
                    string.Equals(candidate.GetProperty("name").GetString(), "DashDeck.exe",
                        StringComparison.OrdinalIgnoreCase));
            if (asset.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("The latest DashDeck release does not contain DashDeck.exe.");

            var downloadUrl = asset.GetProperty("browser_download_url").GetString();
            var digest = asset.GetProperty("digest").GetString();
            var assetSize = asset.GetProperty("size").GetInt64();
            if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var assetUri)
                || assetUri.Scheme != Uri.UriSchemeHttps
                || !assetUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || !assetUri.AbsolutePath.StartsWith(
                    "/GrahamL45/DashDeck/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The release executable URL is not an official DashDeck GitHub asset.");
            if (assetSize is <= 0 or > 250L * 1024 * 1024)
                throw new InvalidDataException("The release executable has an unexpected file size.");
            if (digest is null || !Regex.IsMatch(digest, "^sha256:[0-9a-f]{64}$", RegexOptions.IgnoreCase))
                throw new InvalidDataException("GitHub did not provide a valid SHA-256 digest for the release executable.");

            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath)
                || !Path.GetFileName(executablePath).Equals("DashDeck.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Could not locate the running DashDeck executable to update.");

            AppUpdateStatusText.Text = $"Downloading DashDeck {FormatVersion(latest)}…";
            stagingDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DashDeck", "updates", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDirectory);
            var stagedExecutable = Path.Combine(stagingDirectory, "DashDeck.exe");
            using (var downloadRequest = new HttpRequestMessage(HttpMethod.Get, assetUri))
            using (var downloadResponse = await Http.SendAsync(
                       downloadRequest, HttpCompletionOption.ResponseHeadersRead, timeout.Token))
            {
                downloadResponse.EnsureSuccessStatusCode();
                if (downloadResponse.Content.Headers.ContentLength is long contentLength
                    && contentLength != assetSize)
                    throw new InvalidDataException("The release executable size did not match GitHub's release metadata.");
                await using var downloadStream = await downloadResponse.Content.ReadAsStreamAsync(timeout.Token);
                await using var output = new FileStream(stagedExecutable, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
                await downloadStream.CopyToAsync(output, timeout.Token);
            }

            var actualSize = new FileInfo(stagedExecutable).Length;
            if (actualSize != assetSize)
                throw new InvalidDataException("The downloaded executable size did not match GitHub's release metadata.");
            await using var verifyStream = File.OpenRead(stagedExecutable);
            var actualDigest = await SHA256.HashDataAsync(verifyStream, timeout.Token);
            var expectedDigest = Convert.FromHexString(digest["sha256:".Length..]);
            if (!CryptographicOperations.FixedTimeEquals(actualDigest, expectedDigest))
                throw new InvalidDataException("The downloaded executable failed GitHub's SHA-256 checksum.");

            var updateScriptPath = Path.Combine(Path.GetTempPath(), $"DashDeck-update-{Guid.NewGuid():N}.ps1");
            var backupDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DashDeck", "updates", "previous");
            Directory.CreateDirectory(backupDirectory);
            var backupPath = Path.Combine(backupDirectory,
                $"DashDeck-{FormatVersion(installed)}-{Guid.NewGuid():N}.exe");
            var replacementPath = $"{executablePath}.new";
            var escapedTarget = EscapePowerShellLiteral(executablePath);
            var escapedStaged = EscapePowerShellLiteral(stagedExecutable);
            var escapedReplacement = EscapePowerShellLiteral(replacementPath);
            var escapedBackup = EscapePowerShellLiteral(backupPath);
            var escapedStageDirectory = EscapePowerShellLiteral(stagingDirectory);
            var escapedDigest = digest["sha256:".Length..];
            var updateScript = $$"""
                $ErrorActionPreference = 'Stop'
                $target = '{{escapedTarget}}'
                $staged = '{{escapedStaged}}'
                $replacement = '{{escapedReplacement}}'
                $backup = '{{escapedBackup}}'
                $stageDirectory = '{{escapedStageDirectory}}'
                $expectedHash = '{{escapedDigest}}'
                try {
                    Wait-Process -Id {{Environment.ProcessId}} -ErrorAction SilentlyContinue
                    Copy-Item -LiteralPath $target -Destination $backup
                    Copy-Item -LiteralPath $staged -Destination $replacement -Force
                    if ((Get-FileHash -LiteralPath $replacement -Algorithm SHA256).Hash -ne $expectedHash) {
                        throw 'The staged executable checksum changed before installation.'
                    }
                    Move-Item -LiteralPath $replacement -Destination $target -Force
                    Start-Process -FilePath $target
                }
                catch {
                    if (Test-Path -LiteralPath $backup) {
                        Copy-Item -LiteralPath $backup -Destination $target -Force
                    }
                    if (Test-Path -LiteralPath $target) {
                        Start-Process -FilePath $target
                    }
                    Add-Content -LiteralPath (Join-Path $env:LOCALAPPDATA 'DashDeck\update-error.txt') -Value $_
                    exit 1
                }
                try {
                    Start-Sleep -Seconds 2
                    Remove-Item -LiteralPath $stageDirectory -Recurse -Force
                }
                catch {
                    Add-Content -LiteralPath (Join-Path $env:LOCALAPPDATA 'DashDeck\update-error.txt') -Value $_
                }
                """;
            await File.WriteAllTextAsync(updateScriptPath, updateScript, timeout.Token);
            var updater = new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            updater.ArgumentList.Add("-NoProfile");
            updater.ArgumentList.Add("-WindowStyle");
            updater.ArgumentList.Add("Hidden");
            updater.ArgumentList.Add("-File");
            updater.ArgumentList.Add(updateScriptPath);
            if (Process.Start(updater) is null)
                throw new InvalidOperationException("Could not start the DashDeck updater.");

            AppUpdateStatusText.Text = $"Installing {FormatVersion(latest)} and restarting…";
            SetStatus($"Installing DashDeck {FormatVersion(latest)}. The app will restart automatically.");
            _allowClose = true;
            Close();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException
            or InvalidDataException or InvalidOperationException or JsonException or CryptographicException
            or FormatException or ArgumentException or System.ComponentModel.Win32Exception
            or OperationCanceledException)
        {
            var installed = typeof(MainWindow).Assembly.GetName().Version ?? new Version(1, 1, 0);
            AppUpdateStatusText.Text = $"Installed version: {FormatVersion(installed)} · update failed";
            ShowError("Could not check for or install the DashDeck update", error);
        }
        finally
        {
            if (!_allowClose)
                CheckAppUpdateButton.IsEnabled = true;
        }
    }

    private static Version? ParseReleaseVersion(string tag)
    {
        var value = tag.Trim();
        if (value.StartsWith('v'))
            value = value[1..];
        value = value.Split('-', '+')[0];
        return Version.TryParse(value, out var version) ? version : null;
    }

    private static string FormatVersion(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";

    private static string EscapePowerShellLiteral(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            SetStatus("Folder does not exist yet. Add a pack or choose a folder first.", true);
            return;
        }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private async Task RunBusyAsync(string initialStatus, Func<Task> operation)
    {
        if (_busy)
            return;
        _busy = true;
        InstallGeodeButton.IsEnabled = false;
        SetStatus(initialStatus);
        try
        {
            await operation();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException
            or KeyNotFoundException or ArgumentException or OperationCanceledException)
        {
            ShowError("Operation failed", error);
        }
        finally
        {
            _busy = false;
            InstallGeodeButton.IsEnabled = true;
            RefreshAll(updateStatus: false);
        }
    }

    private void SetStatus(string message, bool isError = false)
    {
        Title = isError ? $"DashDeck — {message}" : "DashDeck";
        NotificationText.Text = message;
        NotificationBanner.BorderBrush = isError
            ? new SolidColorBrush(Color.FromRgb(255, 115, 115))
            : (Brush)FindResource("AccentBrush");
        NotificationBanner.Visibility = Visibility.Visible;
        _notificationTimer.Stop();
        _notificationTimer.Start();
    }

    private void DismissNotification_Click(object sender, RoutedEventArgs e)
    {
        _notificationTimer.Stop();
        NotificationBanner.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string title, Exception error)
    {
        SetStatus($"{title}: {error.Message}", true);
        MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private sealed record GeodeInstaller(string Version, string AssetName, Uri DownloadUrl, string Sha256);
}
