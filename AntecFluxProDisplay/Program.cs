using System.Diagnostics;

namespace AntecFluxProDisplay;

internal static class Program
{
    private const int DefaultPollMilliseconds = 1000;
    private const int DisplayHeartbeatSeconds = 15;

    public static int Main(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException exception)
        {
            ConsoleBridge.AttachToParent();
            using Logger log = Logger.Create();
            log.Error(exception.Message);
            WriteUsage();
            return 2;
        }

        if (options.AttachConsole)
        {
            ConsoleBridge.AttachToParent();
        }

        using Logger logger = Logger.Create(options.LogPath);

        if (options.ShowHelp)
        {
            WriteUsage();
            return 0;
        }

        if (options.InstallTask)
        {
            return ScheduledTaskInstaller.Install(logger);
        }

        if (options.UninstallTask)
        {
            return ScheduledTaskInstaller.Uninstall(logger);
        }

        return Run(options, logger);
    }

    private static int Run(Options options, Logger log)
    {
        using var stopEvent = new ManualResetEventSlim(false);
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stopEvent.Set();
        };

        int displayCleared = 0;

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (Interlocked.Exchange(ref displayCleared, 1) != 0)
            {
                return;
            }

            try
            {
                Span<byte> clearPayload = stackalloc byte[DisplayPayload.Length];
                DisplayPayload.Write(clearPayload, 0.0f, 0.0f);
                using var display = new HidDisplayDevice(log);
                display.Write(clearPayload);
            }
            catch
            {
                // Process teardown can invalidate native handles; best-effort clear only.
            }
        };

        if (!options.Once)
        {
            ProcessEfficiency.EnableBackgroundEfficiencyMode();
        }

        using ITemperatureReader cpu = PawnIoCpuTemperatureReader.CreateOrNull(log);
        using ITemperatureReader gpu = NvidiaNvmlTemperatureReader.CreateOrNull(log);
        using var displayDevice = new HidDisplayDevice(log);

        log.Info($"Starting temperature loop. Poll interval: {options.PollMilliseconds} ms.");

        Span<byte> payload = stackalloc byte[DisplayPayload.Length];
        Span<byte> lastPayload = stackalloc byte[DisplayPayload.Length];
        bool hasLastPayload = false;
        long lastWriteTimestamp = 0;
        long heartbeatTicks = Stopwatch.Frequency * DisplayHeartbeatSeconds;

        do
        {
            float? cpuTemperature = cpu.TryReadCelsius();
            float? gpuTemperature = gpu.TryReadCelsius();
            DisplayPayload.Write(payload, cpuTemperature, gpuTemperature);

            long now = Stopwatch.GetTimestamp();
            bool shouldWrite = options.Once ||
                               !hasLastPayload ||
                               !payload.SequenceEqual(lastPayload) ||
                               (now - lastWriteTimestamp) >= heartbeatTicks;

            if (shouldWrite)
            {
                if (displayDevice.Write(payload))
                {
                    payload.CopyTo(lastPayload);
                    hasLastPayload = true;
                    lastWriteTimestamp = now;
                }
                else
                {
                    hasLastPayload = false;
                }
            }

            if (options.Once)
            {
                Volatile.Write(ref displayCleared, 1);
                log.Info($"One-shot update complete. CPU={Format(cpuTemperature)}, GPU={Format(gpuTemperature)}.");
                return 0;
            }
        }
        while (!stopEvent.Wait(options.PollMilliseconds));

        if (Interlocked.Exchange(ref displayCleared, 1) == 0)
        {
            DisplayPayload.Write(payload, 0.0f, 0.0f);
            displayDevice.Write(payload);
        }

        log.Info("Stopped temperature loop.");
        return 0;
    }

    private static string Format(float? value)
    {
        return value is null ? "unknown" : $"{value.Value:0.0} C";
    }

    private static void WriteUsage()
    {
        ConsoleBridge.AttachToParent();
        Console.WriteLine("antec-flux-pro-display [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --install-task       Create the logon scheduled task.");
        Console.WriteLine("  --uninstall-task     Remove the logon scheduled task.");
        Console.WriteLine("  --once               Write one display update and exit.");
        Console.WriteLine("  --poll-ms <value>    Poll interval in milliseconds. Default: 1000.");
        Console.WriteLine("  --log <path>         Log file path.");
        Console.WriteLine("  --console            Attach to the parent console for logs.");
        Console.WriteLine("  --help               Show help.");
    }

    private sealed record Options
    {
        public bool AttachConsole { get; private init; }
        public bool InstallTask { get; private init; }
        public bool UninstallTask { get; private init; }
        public bool Once { get; private init; }
        public bool ShowHelp { get; private init; }
        public int PollMilliseconds { get; private init; } = DefaultPollMilliseconds;
        public string? LogPath { get; private init; }

        public static Options Parse(string[] args)
        {
            var options = new Options();

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--console":
                        options = options with { AttachConsole = true };
                        break;
                    case "--install-task":
                        options = options with { InstallTask = true, AttachConsole = true };
                        break;
                    case "--uninstall-task":
                        options = options with { UninstallTask = true, AttachConsole = true };
                        break;
                    case "--once":
                        options = options with { Once = true, AttachConsole = true };
                        break;
                    case "--help":
                    case "-h":
                    case "/?":
                        options = options with { ShowHelp = true, AttachConsole = true };
                        break;
                    case "--poll-ms":
                        options = options with { PollMilliseconds = ParseIntValue(args, ref i, arg, min: 250) };
                        break;
                    case "--log":
                        options = options with { LogPath = ParseStringValue(args, ref i, arg) };
                        break;
                    default:
                        throw new ArgumentException($"Unknown argument: {arg}");
                }
            }

            if (options.InstallTask && options.UninstallTask)
            {
                throw new ArgumentException("--install-task and --uninstall-task cannot be used together.");
            }

            return options;
        }

        private static int ParseIntValue(string[] args, ref int index, string name, int min)
        {
            string value = ParseStringValue(args, ref index, name);
            if (!int.TryParse(value, out int parsed) || parsed < min)
            {
                throw new ArgumentException($"{name} must be an integer greater than or equal to {min}.");
            }

            return parsed;
        }

        private static string ParseStringValue(string[] args, ref int index, string name)
        {
            if (index + 1 >= args.Length)
            {
                throw new ArgumentException($"{name} requires a value.");
            }

            index++;
            return args[index];
        }
    }
}
