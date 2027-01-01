using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DashDeck.Services;

internal sealed record GamePerformanceSample(
    double? CpuPercent,
    double? GpuPercent,
    double? FramesPerSecond,
    double? FrameTimeMilliseconds,
    string? Error);

internal sealed class GamePerformanceMonitor : IDisposable
{
    private readonly GpuUsageCounter _gpuCounter = new();
    private int _processId;
    private TimeSpan? _previousCpuTime;
    private long _previousCpuTimestamp;

    public GamePerformanceSample Sample(int processId, TimeSpan totalCpuTime)
    {
        var now = Stopwatch.GetTimestamp();
        if (_processId != processId)
        {
            _processId = processId;
            _previousCpuTime = null;
        }

        double? cpuPercent = null;
        if (_previousCpuTime is TimeSpan previousCpuTime)
        {
            var elapsed = Stopwatch.GetElapsedTime(_previousCpuTimestamp, now).TotalSeconds;
            var cpuElapsed = (totalCpuTime - previousCpuTime).TotalSeconds;
            if (elapsed > 0 && cpuElapsed >= 0)
                cpuPercent = Math.Clamp(cpuElapsed / elapsed / Environment.ProcessorCount * 100, 0, 100);
        }
        _previousCpuTime = totalCpuTime;
        _previousCpuTimestamp = now;

        double? gpuPercent = null;
        double? framesPerSecond = null;
        double? frameTimeMilliseconds = null;
        var errors = new List<string>();
        try
        {
            gpuPercent = _gpuCounter.GetUsage(processId);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception
            or DllNotFoundException or EntryPointNotFoundException)
        {
            errors.Add($"GPU usage: {error.Message}");
        }

        try
        {
            var timing = new DwmTimingInfo { Size = (uint)Marshal.SizeOf<DwmTimingInfo>() };
            var result = NativeMethods.DwmGetCompositionTimingInfo(IntPtr.Zero, ref timing);
            if (result < 0)
                Marshal.ThrowExceptionForHR(result);

            if (timing.ComposeRate.Denominator > 0)
            {
                var rate = (double)timing.ComposeRate.Numerator / timing.ComposeRate.Denominator;
                if (rate > 0 && double.IsFinite(rate))
                {
                    framesPerSecond = rate;
                    frameTimeMilliseconds = 1000 / rate;
                }
            }
        }
        catch (Exception error) when (error is COMException or DllNotFoundException
            or EntryPointNotFoundException)
        {
            errors.Add($"Display frame timing: {error.Message}");
        }

        return new GamePerformanceSample(
            cpuPercent,
            gpuPercent,
            framesPerSecond,
            frameTimeMilliseconds,
            errors.Count == 0 ? null : string.Join(" ", errors));
    }

    public void Dispose() => _gpuCounter.Dispose();

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct UnsignedRatio
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct DwmTimingInfo
    {
        public uint Size;
        public UnsignedRatio RefreshRate;
        public long QpcRefreshPeriod;
        public UnsignedRatio ComposeRate;
        public long QpcVBlank;
        public ulong Refresh;
        public uint DxRefresh;
        public long QpcCompose;
        public ulong Frame;
        public uint DxPresent;
        public ulong RefreshFrame;
        public ulong FrameSubmitted;
        public uint DxPresentSubmitted;
        public ulong FrameConfirmed;
        public uint DxPresentConfirmed;
        public ulong RefreshConfirmed;
        public uint DxRefreshConfirmed;
        public ulong FramesLate;
        public uint FramesOutstanding;
        public ulong FrameDisplayed;
        public long QpcFrameDisplayed;
        public ulong RefreshFrameDisplayed;
        public ulong FrameComplete;
        public long QpcFrameComplete;
        public ulong FramePending;
        public long QpcFramePending;
        public ulong FramesDisplayed;
        public ulong FramesComplete;
        public ulong FramesPending;
        public ulong FramesAvailable;
        public ulong FramesDropped;
        public ulong FramesMissed;
        public ulong RefreshNextDisplayed;
        public ulong RefreshNextPresented;
        public ulong RefreshesDisplayed;
        public ulong RefreshesPresented;
        public ulong RefreshStarted;
        public ulong PixelsReceived;
        public ulong PixelsDrawn;
        public ulong BuffersEmpty;
    }

    private sealed class GpuUsageCounter : IDisposable
    {
        private const uint PdhMoreData = 0x800007D2;
        private const uint PdhFormatDouble = 0x00000200;
        private IntPtr _query;
        private IntPtr _counter;

        public double? GetUsage(int processId)
        {
            EnsureCounter();
            Check(NativeMethods.PdhCollectQueryData(_query), "collect GPU counter data");
            var bufferSize = 0;
            var itemCount = 0;
            var status = NativeMethods.PdhGetFormattedCounterArray(
                _counter, PdhFormatDouble, ref bufferSize, ref itemCount, IntPtr.Zero);
            if (status == 0 && itemCount == 0)
                return 0;
            if (status != PdhMoreData)
                Check(status, "read GPU counter data");

            var buffer = Marshal.AllocHGlobal(bufferSize);
            try
            {
                Check(NativeMethods.PdhGetFormattedCounterArray(
                    _counter, PdhFormatDouble, ref bufferSize, ref itemCount, buffer),
                    "read GPU counter data");
                var itemSize = Marshal.SizeOf<CounterValueItem>();
                double usage = 0;
                var matchingEngineFound = false;
                for (var index = 0; index < itemCount; index++)
                {
                    var item = Marshal.PtrToStructure<CounterValueItem>(
                        IntPtr.Add(buffer, index * itemSize));
                    var instanceName = Marshal.PtrToStringUni(item.Name) ?? "";
                    if (!instanceName.Contains($"pid_{processId}_", StringComparison.OrdinalIgnoreCase)
                        || !instanceName.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)
                        || item.Value.Status > 1)
                        continue;

                    matchingEngineFound = true;
                    usage += item.Value.Value.DoubleValue;
                }

                return matchingEngineFound ? Math.Clamp(usage, 0, 100) : 0;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private void EnsureCounter()
        {
            if (_counter != IntPtr.Zero)
                return;

            Check(NativeMethods.PdhOpenQuery(IntPtr.Zero, IntPtr.Zero, out _query), "open GPU counters");
            try
            {
                Check(NativeMethods.PdhAddEnglishCounter(
                    _query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _counter),
                    "open GPU utilization counter");
                Check(NativeMethods.PdhCollectQueryData(_query), "initialize GPU counter data");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (_query == IntPtr.Zero)
                return;
            NativeMethods.PdhCloseQuery(_query);
            _query = IntPtr.Zero;
            _counter = IntPtr.Zero;
        }

        private static void Check(uint status, string action)
        {
            if (status != 0)
                throw new System.ComponentModel.Win32Exception(unchecked((int)status),
                    $"Could not {action} (PDH status 0x{status:X8}).");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CounterValueItem
        {
            public IntPtr Name;
            public CounterValue Value;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CounterValue
        {
            public uint Status;
            public CounterValueUnion Value;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CounterValueUnion
        {
            [FieldOffset(0)]
            public double DoubleValue;
        }

        private static class NativeMethods
        {
            [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
            internal static extern uint PdhOpenQuery(IntPtr dataSource, IntPtr userData, out IntPtr query);

            [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
            internal static extern uint PdhAddEnglishCounter(
                IntPtr query, string counterPath, IntPtr userData, out IntPtr counter);

            [DllImport("pdh.dll", EntryPoint = "PdhCollectQueryData")]
            internal static extern uint PdhCollectQueryData(IntPtr query);

            [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = CharSet.Unicode)]
            internal static extern uint PdhGetFormattedCounterArray(
                IntPtr counter, uint format, ref int bufferSize, ref int itemCount, IntPtr itemBuffer);

            [DllImport("pdh.dll", EntryPoint = "PdhCloseQuery")]
            internal static extern uint PdhCloseQuery(IntPtr query);
        }
    }

    private static class NativeMethods
    {
        [DllImport("dwmapi.dll")]
        internal static extern int DwmGetCompositionTimingInfo(IntPtr window, ref DwmTimingInfo timingInfo);
    }
}
