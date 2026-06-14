using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace AntecFluxProDisplay;

internal sealed class HidDisplayDevice : IDisposable
{
    private const ushort VendorId = 0x2022;
    private const ushort ProductId = 0x0522;
    private const int DigcfPresent = 0x00000002;
    private const int DigcfDeviceInterface = 0x00000010;
    private const int GenericRead = unchecked((int)0x80000000);
    private const int GenericWrite = 0x40000000;
    private const int FileShareRead = 0x00000001;
    private const int FileShareWrite = 0x00000002;
    private const int OpenExisting = 3;
    private const int ErrorNoMoreItems = 259;
    private const int HidpStatusSuccess = 0x00110000;

    private readonly Logger _log;
    private SafeFileHandle? _handle;
    private byte[]? _reportBuffer;
    private int _outputReportLength;
    private bool _warnedNotFound;
    private bool _warnedWriteFailure;

    public HidDisplayDevice(Logger log)
    {
        _log = log;
    }

    public bool Write(ReadOnlySpan<byte> payload)
    {
        if (!EnsureOpen())
        {
            return false;
        }

        int reportLength = PrepareReport(payload);
        if (TryWrite(_reportBuffer!, reportLength))
        {
            _warnedWriteFailure = false;
            return true;
        }

        // Some HID stacks expose the raw interrupt report length instead of a HID report length.
        if (reportLength != payload.Length)
        {
            payload.CopyTo(_reportBuffer!);
            if (TryWrite(_reportBuffer!, payload.Length))
            {
                _warnedWriteFailure = false;
                return true;
            }
        }

        Close();
        return false;
    }

    private bool EnsureOpen()
    {
        if (_handle is { IsInvalid: false, IsClosed: false })
        {
            return true;
        }

        Close();

        foreach (string path in EnumerateDevicePaths())
        {
            SafeFileHandle handle = CreateFile(
                path,
                GenericRead | GenericWrite,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }

            if (!TryGetAttributes(handle, out HidAttributes attributes) ||
                attributes.VendorID != VendorId ||
                attributes.ProductID != ProductId)
            {
                handle.Dispose();
                continue;
            }

            _handle = handle;
            _outputReportLength = TryGetOutputReportLength(handle);
            _warnedNotFound = false;
            _log.Info($"Opened Antec Flux Pro HID display. Output report length: {_outputReportLength}.");
            return true;
        }

        if (!_warnedNotFound)
        {
            _log.Warning($"Antec Flux Pro HID display not found. Expected VID_{VendorId:X4}&PID_{ProductId:X4}.");
            _warnedNotFound = true;
        }

        return false;
    }

    private int PrepareReport(ReadOnlySpan<byte> payload)
    {
        if (_outputReportLength <= 0 || _outputReportLength == payload.Length)
        {
            EnsureReportBuffer(payload.Length);
            payload.CopyTo(_reportBuffer!);
            return payload.Length;
        }

        int reportLength = Math.Max(_outputReportLength, payload.Length + 1);
        EnsureReportBuffer(reportLength);
        _reportBuffer!.AsSpan(0, reportLength).Clear();
        payload.CopyTo(_reportBuffer.AsSpan(1));
        return reportLength;
    }

    private void EnsureReportBuffer(int length)
    {
        if (_reportBuffer is null || _reportBuffer.Length < length)
        {
            _reportBuffer = new byte[length];
        }
    }

    private bool TryWrite(byte[] report, int reportLength)
    {
        if (_handle is null || _handle.IsInvalid)
        {
            return false;
        }

        if (WriteFile(_handle, report, reportLength, out int bytesWritten, IntPtr.Zero) && bytesWritten == reportLength)
        {
            return true;
        }

        int error = Marshal.GetLastWin32Error();
        if (!_warnedWriteFailure)
        {
            _log.Warning($"HID display write failed. Win32 error {error}.");
            _warnedWriteFailure = true;
        }

        return false;
    }

    private static IEnumerable<string> EnumerateDevicePaths()
    {
        HidD_GetHidGuid(out Guid hidGuid);

        IntPtr infoSet = SetupDiGetClassDevs(
            ref hidGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            DigcfPresent | DigcfDeviceInterface);

        if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1))
        {
            yield break;
        }

        try
        {
            var interfaceData = new SpDeviceInterfaceData { CbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            for (uint index = 0; ; index++)
            {
                if (!SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData))
                {
                    if (Marshal.GetLastWin32Error() == ErrorNoMoreItems)
                    {
                        yield break;
                    }

                    yield break;
                }

                SetupDiGetDeviceInterfaceDetail(infoSet, ref interfaceData, IntPtr.Zero, 0, out int requiredSize, IntPtr.Zero);
                if (requiredSize <= 0)
                {
                    continue;
                }

                IntPtr detailBuffer = Marshal.AllocHGlobal(requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(infoSet, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    string? path = Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, 4));
                    if (path is not null && path.Contains("vid_2022&pid_0522", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return path;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(infoSet);
        }
    }

    private static bool TryGetAttributes(SafeFileHandle handle, out HidAttributes attributes)
    {
        attributes = new HidAttributes
        {
            Size = Marshal.SizeOf<HidAttributes>()
        };

        return HidD_GetAttributes(handle, ref attributes);
    }

    private static int TryGetOutputReportLength(SafeFileHandle handle)
    {
        if (!HidD_GetPreparsedData(handle, out IntPtr preparsedData))
        {
            return 0;
        }

        try
        {
            return HidP_GetCaps(preparsedData, out HidCaps caps) == HidpStatusSuccess ? caps.OutputReportByteLength : 0;
        }
        finally
        {
            HidD_FreePreparsedData(preparsedData);
        }
    }

    private void Close()
    {
        _handle?.Dispose();
        _handle = null;
        _outputReportLength = 0;
    }

    public void Dispose() => Close();

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int CbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidAttributes
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HidAttributes attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HidCaps capabilities);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        IntPtr enumerator,
        IntPtr hwndParent,
        int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize,
        out int requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        int desiredAccess,
        int shareMode,
        IntPtr securityAttributes,
        int creationDisposition,
        int flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(
        SafeFileHandle file,
        byte[] buffer,
        int numberOfBytesToWrite,
        out int numberOfBytesWritten,
        IntPtr overlapped);
}
