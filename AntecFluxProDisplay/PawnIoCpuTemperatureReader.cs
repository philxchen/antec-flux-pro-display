using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AntecFluxProDisplay;

internal sealed class PawnIoCpuTemperatureReader : ITemperatureReader
{
    private const string ModuleResourceName = "PawnIO.Modules.0.2.8.AMDFamily17.bin";
    private const string ExpectedModuleSha256 = "099DC01D6DB97EA997FEC4A461E191CC64B9D7CE47C9D2153C451C56C2ADCF50";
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
    private const string ReadSmnFunctionName = "ioctl_read_smn";

    private readonly Logger _log;
    private readonly Mutex? _pciMutex;
    private readonly byte[] _readSmnRequest;
    private readonly byte[] _executeResponse = new byte[sizeof(ulong)];
    private SafeFileHandle? _handle;
    private bool _warnedReadFailure;

    private PawnIoCpuTemperatureReader(Logger log, SafeFileHandle handle, Mutex? pciMutex)
    {
        _log = log;
        _handle = handle;
        _pciMutex = pciMutex;
        _readSmnRequest = CreateReadSmnRequest();
    }

    public static ITemperatureReader CreateOrNull(Logger log)
    {
        try
        {
            SafeFileHandle handle = CreateFile(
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

            if (!ReadSmnRegister(out ulong rawValue, out int error))
            {
                WarnReadFailure($"PawnIO ioctl_read_smn failed. Win32 error {error}.");
                return null;
            }

            uint rawTemperature = (uint)rawValue;
            float temperature = DecodeTctlTdie(rawTemperature);
            if (temperature is <= 0.0f or > 130.0f || float.IsNaN(temperature))
            {
                WarnReadFailure($"PawnIO returned an implausible CPU temperature: {temperature:0.0} C, raw=0x{rawTemperature:X8}.");
                return null;
            }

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

    private bool ReadSmnRegister(out ulong value, out int error)
    {
        bool ok = DeviceIoControl(
            _handle!,
            IoctlExecuteFunction,
            _readSmnRequest,
            _readSmnRequest.Length,
            _executeResponse,
            _executeResponse.Length,
            out int bytesReturned,
            IntPtr.Zero);

        error = ok ? 0 : Marshal.GetLastWin32Error();
        value = ok && bytesReturned >= sizeof(ulong) ? BinaryPrimitives.ReadUInt64LittleEndian(_executeResponse) : 0;
        return ok;
    }

    private static byte[] CreateReadSmnRequest()
    {
        var request = new byte[FunctionNameLength + sizeof(ulong)];
        Encoding.ASCII.GetBytes(ReadSmnFunctionName, request);
        BinaryPrimitives.WriteUInt64LittleEndian(request.AsSpan(FunctionNameLength), F17H_M01H_THM_TCON_CUR_TMP);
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

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        byte[] module = memory.ToArray();
        string actualHash = Convert.ToHexString(SHA256.HashData(module));
        if (!actualHash.Equals(ExpectedModuleSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"PawnIO module hash mismatch. Expected {ExpectedModuleSha256}, got {actualHash}.");
        }

        return module;
    }

    private static bool LoadModule(SafeFileHandle handle, byte[] module, out int error)
    {
        bool ok = DeviceIoControl(
            handle,
            IoctlLoadBinary,
            module,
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

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        int desiredAccess,
        int shareMode,
        IntPtr securityAttributes,
        int creationDisposition,
        int flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        byte[] inBuffer,
        int inBufferSize,
        byte[] outBuffer,
        int outBufferSize,
        out int bytesReturned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        byte[] inBuffer,
        int inBufferSize,
        IntPtr outBuffer,
        int outBufferSize,
        out int bytesReturned,
        IntPtr overlapped);
}
