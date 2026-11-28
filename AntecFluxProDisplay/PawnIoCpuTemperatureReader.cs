using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AntecFluxProDisplay;

internal sealed partial class PawnIoCpuTemperatureReader : ITemperatureReader
{
    private const string ModuleResourceName = "PawnIO.Modules.0.2.12.AMDFamily17.bin";
    private const string ExpectedModuleSha256 = "DAE74615761B78BDF064DFB3E136252DDCC6FC727D88F14738D0E5800D427A91";
    private const string DevicePath = @"\\?\GLOBALROOT\Device\PawnIO";
    private const string PciMutexName = "Global\\Access_PCI";
    private const int GenericRead = unchecked((int)0x80000000);
    private const int GenericWrite = 0x40000000;
    private const int FileShareRead = 0x00000001;
    private const int FileShareWrite = 0x00000002;
    private const int OpenExisting = 3;
    private const uint DeviceType = 41394u << 16;
    private const uint IoctlLoadBinary = DeviceType | (0x821u << 2);
    private const uint IoctlExecuteFunction = DeviceType | (0x841u << 2);
    private const int FunctionNameLength = 32;
    private const uint F17H_M01H_THM_TCON_CUR_TMP = 0x00059800;
    private const uint F17H_TEMP_RANGE_SEL_MASK = 0x00080000;
    private const uint F17H_TEMP_TJ_SEL_MASK = 0x00030000;

    private static ReadOnlySpan<byte> ExpectedModuleSha256Bytes =>
    [
        0xDA, 0xE7, 0x46, 0x15, 0x76, 0x1B, 0x78, 0xBD,
        0xF0, 0x64, 0xDF, 0xB3, 0xE1, 0x36, 0x25, 0x2D,
        0xDC, 0xC6, 0xFC, 0x72, 0x7D, 0x88, 0xF1, 0x47,
        0x38, 0xD0, 0xE5, 0x80, 0x0D, 0x42, 0x7A, 0x91
    ];

    private static readonly byte[] ReadSmnTempRequest = CreateReadSmnRequest("ioctl_read_smn", F17H_M01H_THM_TCON_CUR_TMP);

    private const int MaxTransientInvalidReadings = 2;

    private readonly Logger _log;
    private readonly Mutex? _pciMutex;
    private SafeFileHandle? _handle;
    private float? _lastValidTemperature;
    private int _consecutiveInvalidReadings;
    private bool _warnedReadFailure;

    private PawnIoCpuTemperatureReader(Logger log, SafeFileHandle handle, Mutex? pciMutex)
    {
        _log = log;
        _handle = handle;
        _pciMutex = pciMutex;
    }

    public static ITemperatureReader CreateOrNull(Logger log)
    {
        try
        {
            SafeFileHandle handle = CreateFileW(
                DevicePath,
                GenericRead | GenericWrite,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                log.Warning($"PawnIO driver device could not be opened. Win32 error {error}. CPU temperature will be unavailable.");
                return NullTemperatureReader.Instance;
            }

            byte[] module = LoadAndVerifyModule();
            if (!LoadModule(handle, module, out int loadError))
            {
                handle.Dispose();
                log.Warning($"PawnIO AMDFamily17 module load failed. Win32 error {loadError}. CPU temperature will be unavailable.");
                return NullTemperatureReader.Instance;
            }

            log.Info("PawnIO AMDFamily17 module loaded for Ryzen CPU temperature.");
            return new PawnIoCpuTemperatureReader(log, handle, CreatePciMutex(log));
        }
        catch (Exception exception)
        {
            log.Exception("PawnIO initialization failed", exception);
            return NullTemperatureReader.Instance;
        }
    }

    public float? TryReadCelsius()
    {
        if (_handle is null || _handle.IsInvalid || _handle.IsClosed)
        {
            return null;
        }

        bool locked = false;

        try
        {
            if (_pciMutex is not null)
            {
                try
                {
                    locked = _pciMutex.WaitOne(250);
                }
                catch (AbandonedMutexException)
                {
                    locked = true;
                }

                if (!locked)
                {
                    return null;
                }
            }

            if (!ExecuteReadSmnTemp(out ulong rawValue, out int error))
            {
                WarnReadFailure($"PawnIO ioctl_read_smn failed. Win32 error {error}.");
                return null;
            }

            uint rawTemperature = (uint)rawValue;
            if (rawTemperature == 0)
            {
                Thread.Yield();
                if (ExecuteReadSmnTemp(out ulong retryValue, out _))
                {
                    rawTemperature = (uint)retryValue;
                }
            }

            float temperature = DecodeTctlTdie(rawTemperature);
            if (temperature is <= 0.0f or > 130.0f || float.IsNaN(temperature))
            {
                _consecutiveInvalidReadings++;
                if (_lastValidTemperature is { } cached && _consecutiveInvalidReadings <= MaxTransientInvalidReadings)
                {
                    return cached;
                }

                WarnReadFailure($"PawnIO returned an implausible CPU temperature: {temperature:0.0} C, raw=0x{rawTemperature:X8}.");
                return null;
            }

            _lastValidTemperature = temperature;
            _consecutiveInvalidReadings = 0;
            _warnedReadFailure = false;
            return temperature;
        }
        catch (Exception exception)
        {
            if (!_warnedReadFailure)
            {
                _log.Exception("Failed to read Ryzen CPU temperature through PawnIO", exception);
                _warnedReadFailure = true;
            }

            return null;
        }
        finally
        {
            if (locked && _pciMutex is not null)
            {
                _pciMutex.ReleaseMutex();
            }
        }
    }

    private bool ExecuteReadSmnTemp(out ulong value, out int error)
    {
        bool ok = DeviceIoControl(
            _handle!,
            IoctlExecuteFunction,
            ref MemoryMarshal.GetArrayDataReference(ReadSmnTempRequest),
            ReadSmnTempRequest.Length,
            out ulong response,
            sizeof(ulong),
            out int bytesReturned,
            IntPtr.Zero);

        error = ok ? 0 : Marshal.GetLastWin32Error();
        value = ok && bytesReturned >= sizeof(ulong) ? response : 0;
        return ok;
    }

    private static byte[] CreateReadSmnRequest(string functionName, ulong registerAddress)
    {
        byte[] request = new byte[FunctionNameLength + sizeof(ulong)];
        Encoding.ASCII.GetBytes(functionName, request);
        BinaryPrimitives.WriteUInt64LittleEndian(request.AsSpan(FunctionNameLength), registerAddress);
        return request;
    }

    private void WarnReadFailure(string message)
    {
        if (_warnedReadFailure)
        {
            return;
        }

        _log.Warning(message);
        _warnedReadFailure = true;
    }

    private static float DecodeTctlTdie(uint rawTemperature)
    {
        bool tempOffsetFlag = (rawTemperature & F17H_TEMP_RANGE_SEL_MASK) != 0 ||
                              (rawTemperature & F17H_TEMP_TJ_SEL_MASK) == F17H_TEMP_TJ_SEL_MASK;
        float temperature = ((rawTemperature >> 21) * 125) * 0.001f;
        return tempOffsetFlag ? temperature - 49.0f : temperature;
    }

    private static byte[] LoadAndVerifyModule()
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ModuleResourceName);
        if (stream is null)
        {
            throw new FileNotFoundException($"Embedded resource not found: {ModuleResourceName}");
        }

        byte[] module = new byte[checked((int)stream.Length)];
        stream.ReadExactly(module);

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(module, hash);
        if (!hash.SequenceEqual(ExpectedModuleSha256Bytes))
        {
            string actualHash = Convert.ToHexString(hash);
            throw new InvalidDataException($"PawnIO module hash mismatch. Expected {ExpectedModuleSha256}, got {actualHash}.");
        }

        return module;
    }

    private static bool LoadModule(SafeFileHandle handle, ReadOnlySpan<byte> module, out int error)
    {
        bool ok = DeviceIoControl(
            handle,
            IoctlLoadBinary,
            ref MemoryMarshal.GetReference(module),
            module.Length,
            IntPtr.Zero,
            0,
            out _,
            IntPtr.Zero);

        error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    private static Mutex? CreatePciMutex(Logger log)
    {
        try
        {
            return new Mutex(false, PciMutexName);
        }
        catch (UnauthorizedAccessException)
        {
            try
            {
                return Mutex.OpenExisting(PciMutexName);
            }
            catch (Exception exception)
            {
                log.Exception("Failed to open PCI access mutex; continuing without it", exception);
                return null;
            }
        }
        catch (Exception exception)
        {
            log.Exception("Failed to create PCI access mutex; continuing without it", exception);
            return null;
        }
    }

    public void Dispose()
    {
        _handle?.Dispose();
        _handle = null;

        _pciMutex?.Dispose();
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        int desiredAccess,
        int shareMode,
        IntPtr securityAttributes,
        int creationDisposition,
        int flagsAndAttributes,
        IntPtr templateFile);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        ref byte inBuffer,
        int inBufferSize,
        out ulong outBuffer,
        int outBufferSize,
        out int bytesReturned,
        IntPtr overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        ref byte inBuffer,
        int inBufferSize,
        IntPtr outBuffer,
        int outBufferSize,
        out int bytesReturned,
        IntPtr overlapped);
}
