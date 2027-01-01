using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DashDeck.Services;

internal sealed class GameProcessController
{
    private readonly Dictionary<int, Process> _suspendedProcesses = [];

    public bool IsFrozen => _suspendedProcesses.Count > 0;

    public void Freeze()
    {
        var processes = Process.GetProcessesByName("GeometryDash");
        if (processes.Length == 0)
            throw new InvalidOperationException("Geometry Dash is not running.");

        var suspendedNow = new List<Process>();
        try
        {
            foreach (var process in processes)
            {
                if (_suspendedProcesses.ContainsKey(process.Id))
                {
                    process.Dispose();
                    continue;
                }

                var status = NativeMethods.NtSuspendProcess(process.Handle);
                if (status < 0)
                {
                    process.Dispose();
                    throw CreateNtStatusException("Could not freeze Geometry Dash.", status);
                }

                _suspendedProcesses.Add(process.Id, process);
                suspendedNow.Add(process);
            }
        }
        catch
        {
            foreach (var process in processes)
            {
                if (!_suspendedProcesses.TryGetValue(process.Id, out var retained)
                    || !ReferenceEquals(process, retained))
                    process.Dispose();
            }
            foreach (var process in suspendedNow)
                ResumeProcess(process.Id, process);
            throw;
        }
    }

    public void Thaw()
    {
        var failures = new List<Exception>();
        foreach (var (processId, process) in _suspendedProcesses.ToArray())
        {
            try
            {
                ResumeProcess(processId, process);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception)
            {
                failures.Add(error);
            }
        }

        if (failures.Count > 0)
            throw new AggregateException("Geometry Dash could not be fully thawed.", failures);
    }

    public void ResumeExitedProcesses()
    {
        foreach (var (processId, process) in _suspendedProcesses.ToArray())
        {
            try
            {
                if (!process.HasExited)
                    continue;
            }
            catch (InvalidOperationException)
            {
            }

            _suspendedProcesses.Remove(processId);
            process.Dispose();
        }
    }

    private void ResumeProcess(int processId, Process process)
    {
        try
        {
            if (process.HasExited)
            {
                _suspendedProcesses.Remove(processId);
                process.Dispose();
                return;
            }

            var status = NativeMethods.NtResumeProcess(process.Handle);
            if (status < 0)
                throw CreateNtStatusException($"Could not thaw Geometry Dash process {processId}.", status);
            _suspendedProcesses.Remove(processId);
            process.Dispose();
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            _suspendedProcesses.Remove(processId);
            process.Dispose();
        }
    }

    private static Win32Exception CreateNtStatusException(string message, int status)
    {
        var errorCode = NativeMethods.RtlNtStatusToDosError(status);
        return new Win32Exception(errorCode, $"{message} (NTSTATUS 0x{status:X8})");
    }

    private static class NativeMethods
    {
        [DllImport("ntdll.dll")]
        internal static extern int NtSuspendProcess(IntPtr processHandle);

        [DllImport("ntdll.dll")]
        internal static extern int NtResumeProcess(IntPtr processHandle);

        [DllImport("ntdll.dll")]
        internal static extern int RtlNtStatusToDosError(int status);
    }
}
