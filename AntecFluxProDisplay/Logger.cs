using System.Runtime.InteropServices;

namespace AntecFluxProDisplay;

internal sealed class Logger : IDisposable
{
    private const long MaxLogBytes = 1_048_576;
    private readonly Lock _gate = new();
    private readonly StreamWriter _writer;

    public string Path { get; }

    private Logger(string path, StreamWriter writer)
    {
        Path = path;
        _writer = writer;
    }

    public static Logger Create(string? requestedPath = null)
    {
        string path = requestedPath ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AntecFluxProDisplay",
            "antec-flux-pro-display.log");

        string? directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        RotateIfNeeded(path);

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        var writer = new StreamWriter(stream) { AutoFlush = true };
        return new Logger(path, writer);
    }

    public void Info(string message) => Write("INFO", message);

    public void Warning(string message) => Write("WARN", message);

    public void Error(string message) => Write("ERROR", message);

    public void Exception(string message, Exception exception)
    {
        Write("ERROR", $"{message}: {exception.GetType().Name}: {exception.Message}");
    }

    private void Write(string level, string message)
    {
        string line = $"{DateTimeOffset.Now:O} [{level}] {message}";

        lock (_gate)
        {
            _writer.WriteLine(line);
        }

        if (ConsoleBridge.HasConsole)
        {
            Console.WriteLine(line);
        }
    }

    private static void RotateIfNeeded(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length < MaxLogBytes)
        {
            return;
        }

        string oldPath = path + ".old";
        File.Delete(oldPath);
        File.Move(path, oldPath);
    }

    public void Dispose() => _writer.Dispose();
}

internal static partial class ConsoleBridge
{
    private const int AttachParentProcess = -1;
    private static bool _attached;

    public static bool HasConsole => _attached || GetConsoleWindow() != IntPtr.Zero;

    public static void AttachToParent()
    {
        if (_attached)
        {
            return;
        }

        if (!AttachConsole(AttachParentProcess))
        {
            return;
        }

        var output = Console.OpenStandardOutput();
        var writer = new StreamWriter(output) { AutoFlush = true };
        Console.SetOut(writer);
        _attached = true;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int dwProcessId);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetConsoleWindow();
}
