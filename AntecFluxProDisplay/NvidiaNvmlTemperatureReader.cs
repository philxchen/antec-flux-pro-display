using System.Runtime.InteropServices;

namespace AntecFluxProDisplay;

internal sealed class NvidiaNvmlTemperatureReader : ITemperatureReader
{
    private readonly Logger _log;
    private readonly IntPtr _device;
    private bool _disposed;
    private bool _warnedReadFailure;

    private NvidiaNvmlTemperatureReader(Logger log, IntPtr device)
    {
        _log = log;
        _device = device;
    }

    public static ITemperatureReader CreateOrNull(Logger log)
    {
        NativeDllResolver.Install();

        try
        {
            NvmlReturn result = NvmlNative.nvmlInit_v2();
            if (result != NvmlReturn.Success && result != NvmlReturn.AlreadyInitialized)
            {
                log.Warning($"NVML init failed: {result}. GPU temperature will be unavailable.");
                return NullTemperatureReader.Instance;
            }

            result = NvmlNative.nvmlDeviceGetCount_v2(out uint count);
            if (result != NvmlReturn.Success || count == 0)
            {
                NvmlNative.nvmlShutdown();
                log.Warning($"NVML found no NVIDIA GPU: {result}. GPU temperature will be unavailable.");
                return NullTemperatureReader.Instance;
            }

            result = NvmlNative.nvmlDeviceGetHandleByIndex_v2(0, out IntPtr device);
            if (result != NvmlReturn.Success)
            {
                NvmlNative.nvmlShutdown();
                log.Warning($"NVML failed to open GPU index 0: {result}. GPU temperature will be unavailable.");
                return NullTemperatureReader.Instance;
            }

            log.Info("NVML initialized for NVIDIA GPU temperature.");
            return new NvidiaNvmlTemperatureReader(log, device);
        }
        catch (DllNotFoundException exception)
        {
            log.Exception("nvml.dll was not found. Install or repair the NVIDIA driver", exception);
            return NullTemperatureReader.Instance;
        }
        catch (EntryPointNotFoundException exception)
        {
            log.Exception("nvml.dll is present but does not expose the expected NVML API", exception);
            return NullTemperatureReader.Instance;
        }
        catch (Exception exception)
        {
            log.Exception("NVML initialization failed", exception);
            return NullTemperatureReader.Instance;
        }
    }

    public float? TryReadCelsius()
    {
        if (_disposed)
        {
            return null;
        }

        NvmlReturn result = NvmlNative.nvmlDeviceGetTemperature(_device, NvmlTemperatureSensor.Gpu, out uint temperature);
        if (result == NvmlReturn.Success)
        {
            _warnedReadFailure = false;
            return temperature;
        }

        if (!_warnedReadFailure)
        {
            _log.Warning($"NVML failed to read GPU temperature: {result}.");
            _warnedReadFailure = true;
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NvmlNative.nvmlShutdown();
    }
}

internal enum NvmlTemperatureSensor : uint
{
    Gpu = 0
}

internal enum NvmlReturn
{
    Success = 0,
    Uninitialized = 1,
    InvalidArgument = 2,
    NotSupported = 3,
    NoPermission = 4,
    AlreadyInitialized = 5,
    NotFound = 6,
    InsufficientSize = 7,
    InsufficientPower = 8,
    DriverNotLoaded = 9,
    Timeout = 10,
    IrqIssue = 11,
    LibraryNotFound = 12,
    FunctionNotFound = 13,
    CorruptedInforom = 14,
    GpuIsLost = 15,
    ResetRequired = 16,
    OperatingSystem = 17,
    LibRmVersionMismatch = 18,
    InUse = 19,
    Memory = 20,
    NoData = 21,
    VgpuEccNotSupported = 22,
    InsufficientResources = 23,
    Unknown = 999
}

internal static partial class NvmlNative
{
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlInit_v2")]
    public static extern NvmlReturn nvmlInit_v2();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlShutdown")]
    public static extern NvmlReturn nvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetCount_v2")]
    public static extern NvmlReturn nvmlDeviceGetCount_v2(out uint deviceCount);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    public static extern NvmlReturn nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetTemperature")]
    public static extern NvmlReturn nvmlDeviceGetTemperature(
        IntPtr device,
        NvmlTemperatureSensor sensorType,
        out uint temperature);
}
