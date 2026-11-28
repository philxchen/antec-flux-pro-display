using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AntecFluxProDisplay;

internal sealed partial class HidDisplayDevice : IDisposable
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
    private const int HidpStatusSuccess = 0x00110000;
    private const int StackAllocReportLimit = 128;

    private readonly Logger _log;
    private SafeFileHandle? _handle;
    private int _outputReportLength;
    private byte[]? _reportBuffer;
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

        if (_outputReportLength <= 0 || _outputReportLength == payload.Length)
        {
            if (TryWrite(payload))
            {
                _warnedWriteFailure = false;
                return true;
            }

            Close();
            return false;
        }

        int reportLength = Math.Max(_outputReportLength, payload.Length + 1);
        Span<byte> report = reportLength <= StackAllocReportLimit
            ? stackalloc byte[reportLength]
            : GetReusableReportBuffer(reportLength);

        report[0] = 0;
        payload.CopyTo(report[1..]);
        if (reportLength > payload.Length + 1)
        {
            report[(payload.Length + 1)..].Clear();
        }

        if (TryWrite(report))
        {
            _warnedWriteFailure = false;
            return true;
        }

        // Some HID stacks expose the raw interrupt report length instead of a HID report length.
        if (TryWrite(payload))
        {
            _warnedWriteFailure = false;
            return true;
        }

        Close();
        return false;
    }

    private Span<byte> GetReusableReportBuffer(int length)
    {
        if (_reportBuffer is null || _reportBuffer.Length < length)
        {
            _reportBuffer = new byte[length];
        }

        return _reportBuffer.AsSpan(0, length);
    }

    private unsafe bool EnsureOpen()
    {
        if (_handle is { IsInvalid: false, IsClosed: false })
        {
            return true;
        }

        Close();

        HidD_GetHidGuid(out Guid hidGuid);

        IntPtr infoSet = SetupDiGetClassDevsW(
            ref hidGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            DigcfPresent | DigcfDeviceInterface);

        if (infoSet != IntPtr.Zero && infoSet != new IntPtr(-1))
        {
            IntPtr detailBuffer = IntPtr.Zero;
            int detailBufferCapacity = 0;

            try
            {
                var interfaceData = new SpDeviceInterfaceData { CbSize = sizeof(SpDeviceInterfaceData) };
                for (uint index = 0; ; index++)
                {
                    if (!SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData))
                    {
                        break;
                    }

                    SetupDiGetDeviceInterfaceDetailW(infoSet, ref interfaceData, IntPtr.Zero, 0, out int requiredSize, IntPtr.Zero);
                    if (requiredSize <= 4)
                    {
                        continue;
                    }

                    if (requiredSize > detailBufferCapacity)
                    {
                        if (detailBuffer != IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(detailBuffer);
                        }

                        detailBufferCapacity = Math.Max(requiredSize, 512);
                        detailBuffer = Marshal.AllocHGlobal(detailBufferCapacity);
                    }

                    Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(infoSet, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    ReadOnlySpan<char> pathSpan = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)(detailBuffer + 4));
                    if (!pathSpan.Contains("vid_2022&pid_0522", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    SafeFileHandle handle = CreateFileW(
                        new string(pathSpan),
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
            }
            finally
            {
                if (detailBuffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(detailBuffer);
                }

                SetupDiDestroyDeviceInfoList(infoSet);
            }
        }

        if (!_warnedNotFound)
        {
            _log.Warning($"Antec Flux Pro HID display not found. Expected VID_{VendorId:X4}&PID_{ProductId:X4}.");
            _warnedNotFound = true;
        }

        return false;
    }

    private bool TryWrite(ReadOnlySpan<byte> report)
    {
        if (_handle is null || _handle.IsInvalid || report.IsEmpty)
        {
            return false;
        }

        if (WriteFile(_handle, ref MemoryMarshal.GetReference(report), report.Length, out int bytesWritten, IntPtr.Zero) &&
            bytesWritten == report.Length)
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

    private static unsafe bool TryGetAttributes(SafeFileHandle handle, out HidAttributes attributes)
    {
        attributes = new HidAttributes
        {
            Size = sizeof(HidAttributes)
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
    private unsafe struct HidCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        public fixed ushort Reserved[17];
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

    [LibraryImport("hid.dll")]
    private static partial void HidD_GetHidGuid(out Guid hidGuid);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HidAttributes attributes);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool HidD_FreePreparsedData(IntPtr preparsedData);

    [LibraryImport("hid.dll", SetLastError = true)]
    private static partial int HidP_GetCaps(IntPtr preparsedData, out HidCaps capabilities);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        IntPtr enumerator,
        IntPtr hwndParent,
        int flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize,
        out int requiredSize,
        IntPtr deviceInfoData);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        int desiredAccess,
        int shareMode,
        IntPtr securityAttributes,
        int creationDisposition,
        int flagsAndAttributes,
        IntPtr templateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(
        SafeFileHandle file,
        ref byte buffer,
        int numberOfBytesToWrite,
        out int numberOfBytesWritten,
        IntPtr overlapped);
}
