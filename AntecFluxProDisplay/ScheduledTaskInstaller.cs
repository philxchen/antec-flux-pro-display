using System.Diagnostics;

namespace AntecFluxProDisplay;

internal static class ScheduledTaskInstaller
{
    private const string TaskName = "AntecFluxProDisplay";

    public static int Install(Logger log)
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine executable path.");
        string command = $"\"{exePath}\"";

        string[] args =
        [
            "/Create",
            "/TN", TaskName,
            "/TR", command,
            "/SC", "ONLOGON",
            "/RL", "HIGHEST",
            "/F"
        ];

        int exitCode = RunSchtasks(args, log);
        if (exitCode == 0)
        {
            log.Info($"Installed scheduled task '{TaskName}' for logon startup.");
        }

        return exitCode;
    }

    public static int Uninstall(Logger log)
    {
        string[] args =
        [
            "/Delete",
            "/TN", TaskName,
            "/F"
        ];

        int exitCode = RunSchtasks(args, log);
        if (exitCode == 0)
        {
            log.Info($"Removed scheduled task '{TaskName}'.");
        }

        return exitCode;
    }

    private static int RunSchtasks(string[] args, Logger log)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };

        foreach (string arg in args)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        process.Start();
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (!string.IsNullOrWhiteSpace(output))
        {
            log.Info(output.Trim());
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            log.Error(error.Trim());
        }

        if (process.ExitCode != 0)
        {
            log.Error("Scheduled task registration failed. If the error is 'Access is denied', rerun the command from an elevated terminal.");
        }

        return process.ExitCode;
    }
}
