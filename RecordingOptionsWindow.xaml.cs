using System.Windows;
using NAudio.CoreAudioApi;

namespace DashDeck;

internal enum RecordingCaptureTarget
{
    GameWindow,
    PrimaryScreen
}

internal enum RecordingQuality
{
    High,
    Balanced,
    Small
}

public partial class RecordingOptionsWindow : Window
{
    private sealed record AudioInputDevice(string Id, string Name);

    internal RecordingCaptureTarget CaptureTarget => FullScreenRadio.IsChecked == true
        ? RecordingCaptureTarget.PrimaryScreen
        : RecordingCaptureTarget.GameWindow;

    internal bool IncludeSystemAudio => IncludeSystemAudioCheckBox.IsChecked == true;
    internal bool IncludeMicrophone => IncludeMicrophoneCheckBox.IsChecked == true;
    internal string? MicrophoneDeviceId =>
        (MicrophoneDeviceBox.SelectedItem as AudioInputDevice)?.Id;
    internal RecordingQuality Quality => RecordingQualityBox.SelectedIndex switch
    {
        0 => RecordingQuality.High,
        2 => RecordingQuality.Small,
        _ => RecordingQuality.Balanced
    };
    internal int FrameRate => RecordingFrameRateBox.SelectedIndex == 0 ? 30 : 60;

    public RecordingOptionsWindow(
        string recordingDirectory, string quality, int frameRate, string microphoneDeviceId)
    {
        InitializeComponent();
        RecordingFolderText.Text =
            $"Recordings are saved in {recordingDirectory}. Full-screen capture includes all visible apps and the DashDeck overlay.";
        RecordingQualityBox.SelectedIndex = quality switch
        {
            "High" => 0,
            "Small" => 2,
            _ => 1
        };
        RecordingFrameRateBox.SelectedIndex = frameRate == 30 ? 0 : 1;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                .Select(device =>
                {
                    var result = new AudioInputDevice(device.ID, device.FriendlyName);
                    device.Dispose();
                    return result;
                })
                .ToArray();
            MicrophoneDeviceBox.ItemsSource = devices;
            MicrophoneDeviceBox.SelectedItem = devices.FirstOrDefault(device => device.Id == microphoneDeviceId)
                ?? devices.FirstOrDefault();
            MicrophoneStatusText.Text = devices.Length == 0
                ? "No active microphone input was found."
                : "Select the input device to record.";
            IncludeMicrophoneCheckBox.IsEnabled = devices.Length > 0;
            MicrophoneDeviceBox.IsEnabled = devices.Length > 0;
        }
        catch (Exception error) when (error is InvalidOperationException
            or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            MicrophoneStatusText.Text = $"Microphone inputs are unavailable: {error.Message}";
            IncludeMicrophoneCheckBox.IsEnabled = false;
            MicrophoneDeviceBox.IsEnabled = false;
        }
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (IncludeMicrophone && MicrophoneDeviceId is null)
        {
            MessageBox.Show(this, "Select an active microphone input or turn off microphone recording.",
                "Microphone required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
