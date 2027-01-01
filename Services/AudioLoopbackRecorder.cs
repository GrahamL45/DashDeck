using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DashDeck.Services;

internal sealed class AudioLoopbackRecorder : IDisposable
{
    private readonly IWaveIn _capture;
    private readonly MMDeviceEnumerator? _deviceEnumerator;
    private readonly MMDevice? _device;
    private readonly WaveFileWriter _writer;
    private readonly TaskCompletionSource<bool> _stopped =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Exception? _recordingError;
    private bool _started;
    private bool _stopRequested;
    private bool _disposed;
    private volatile bool _paused;

    public AudioLoopbackRecorder(string path, bool loopback, string? deviceId = null)
    {
        if (loopback)
        {
            _capture = new WasapiLoopbackCapture();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(deviceId))
                throw new ArgumentException("Choose an active microphone device.", nameof(deviceId));
            _deviceEnumerator = new MMDeviceEnumerator();
            _device = _deviceEnumerator.GetDevice(deviceId);
            _capture = new WasapiCapture(_device);
        }

        _writer = new WaveFileWriter(path, _capture.WaveFormat);
        _capture.DataAvailable += Capture_DataAvailable;
        _capture.RecordingStopped += Capture_RecordingStopped;
    }

    public void Start()
    {
        _capture.StartRecording();
        _started = true;
    }

    public async Task StopAsync()
    {
        if (!_started)
        {
            Dispose();
            return;
        }

        if (!_stopRequested)
        {
            _stopRequested = true;
            _capture.StopRecording();
        }

        await _stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
        if (_recordingError is not null)
            throw new IOException("System audio could not be recorded.", _recordingError);
    }

    public void SetPaused(bool paused) => _paused = paused;

    private void Capture_DataAvailable(object? sender, WaveInEventArgs e)
    {
        try
        {
            if (!_paused)
                _writer.Write(e.Buffer, 0, e.BytesRecorded);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            _recordingError ??= error;
        }
    }

    private void Capture_RecordingStopped(object? sender, StoppedEventArgs e)
    {
        _recordingError ??= e.Exception;
        _writer.Dispose();
        _stopped.TrySetResult(true);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _capture.Dispose();
        _writer.Dispose();
        _device?.Dispose();
        _deviceEnumerator?.Dispose();
    }
}
