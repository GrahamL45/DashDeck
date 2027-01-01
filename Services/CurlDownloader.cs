using System.Diagnostics;

namespace DashDeck.Services;

internal static class CurlDownloader
{
    public static async Task DownloadAsync(Uri url, string destination)
    {
        var startInfo = new ProcessStartInfo("curl.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("--location");
        startInfo.ArgumentList.Add("--fail");
        startInfo.ArgumentList.Add("--silent");
        startInfo.ArgumentList.Add("--show-error");
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(destination);
        startInfo.ArgumentList.Add(url.AbsoluteUri);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("Could not start curl.exe.");

        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await standardOutput;
        var error = await standardError;

        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"curl download failed (exit code {process.ExitCode}).\n{error}\n{output}".Trim());
    }
}
