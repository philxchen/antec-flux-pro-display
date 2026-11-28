using System.Runtime.InteropServices;

namespace AntecFluxProDisplay;

internal static partial class ProcessEfficiency
{
    private const uint BelowNormalPriorityClass = 0x00004000;
    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingCurrentVersion = 1;
    private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;

    public static unsafe void EnableBackgroundEfficiencyMode()
    {
        IntPtr currentProcess = GetCurrentProcess();

        SetPriorityClass(currentProcess, BelowNormalPriorityClass);

        var throttlingState = new ProcessPowerThrottlingState
        {
            Version = ProcessPowerThrottlingCurrentVersion,
            ControlMask = ProcessPowerThrottlingExecutionSpeed,
            StateMask = ProcessPowerThrottlingExecutionSpeed
        };

        SetProcessInformation(
            currentProcess,
            ProcessPowerThrottling,
            ref throttlingState,
            (uint)sizeof(ProcessPowerThrottlingState));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref ProcessPowerThrottlingState processInformation,
        uint processInformationSize);
}
