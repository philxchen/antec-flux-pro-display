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
        if (!string.Equals(libraryName, "nvml.dll", StringComparison.OrdinalIgnoreCase))
        {
            return IntPtr.Zero;
        }

        string systemCandidate = Path.Combine(Environment.SystemDirectory, "nvml.dll");
        if (TryLoadCandidate(systemCandidate, out IntPtr handle))
        {
            return handle;
        }

        string nvsmiCandidate = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "NVIDIA Corporation",
            "NVSMI",
            "nvml.dll");

        return TryLoadCandidate(nvsmiCandidate, out handle) ? handle : IntPtr.Zero;
    }

    private static bool TryLoadCandidate(string path, out IntPtr handle)
    {
        if (File.Exists(path) && NativeLibrary.TryLoad(path, out handle))
        {
            return true;
        }

        handle = IntPtr.Zero;
        return false;
    }
}
