using System.Reflection;
using System.Runtime.InteropServices;

namespace AntecFluxProDisplay;

internal static class NativeDllResolver
{
    private static int _installed;

    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1)
        {
            return;
        }

        NativeLibrary.SetDllImportResolver(typeof(NativeDllResolver).Assembly, Resolve);
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Equals("nvml.dll", StringComparison.OrdinalIgnoreCase))
        {
            return IntPtr.Zero;
        }

        string systemDirectory = Environment.SystemDirectory;
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        return TryLoad(Path.Combine(systemDirectory, "nvml.dll"), out IntPtr handle) ||
            TryLoad(Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvml.dll"), out handle)
                ? handle
                : IntPtr.Zero;
    }

    private static bool TryLoad(string path, out IntPtr handle)
    {
        handle = IntPtr.Zero;
        return File.Exists(path) && NativeLibrary.TryLoad(path, out handle);
    }
}
