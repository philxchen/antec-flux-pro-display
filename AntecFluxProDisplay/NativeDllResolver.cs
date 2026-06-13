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
        string[] candidates = libraryName.ToLowerInvariant() switch
        {
            "nvml.dll" => NvmlCandidates(),
            _ => []
        };

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out IntPtr handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static string[] NvmlCandidates()
    {
        string systemDirectory = Environment.SystemDirectory;
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        return
        [
            Path.Combine(systemDirectory, "nvml.dll"),
            Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvml.dll")
        ];
    }

}
