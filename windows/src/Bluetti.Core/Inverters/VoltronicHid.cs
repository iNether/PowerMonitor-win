// SPDX-License-Identifier: GPL-2.0-or-later
// The USB port of Voltronic-made inverters, which shows up in Windows as a HID
// device (vendor 0665, product 5161), not as a COM port. New in the Windows port.
// Commands go out in 8-byte output reports; answers come back in 8-byte input
// reports padded with NULs, which never appear in an answer (see Voltronic.cs).

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Bluetti.Core.Inverters;

[SupportedOSPlatform("windows")]
public sealed class VoltronicHidStream : Stream
{
    public const ushort VendorId = 0x0665;
    public const ushort ProductId = 0x5161;

    readonly SafeFileHandle _handle;
    readonly FileStream _reports;
    readonly int _inputLength;
    readonly int _outputLength;
    readonly Queue<byte> _received = new();

    VoltronicHidStream(SafeFileHandle handle, int inputLength, int outputLength)
    {
        _handle = handle;
        _inputLength = inputLength;
        _outputLength = outputLength;
        _reports = new FileStream(handle, FileAccess.ReadWrite, 0, isAsync: true);
    }

    /// <summary>The first inverter plugged in by USB, or an error saying none is.</summary>
    public static VoltronicHidStream Open()
    {
        foreach (var path in DevicePaths())
        {
            var handle = Native.CreateFile(path, Native.GenericRead | Native.GenericWrite, Native.FileShareRead | Native.FileShareWrite,
                IntPtr.Zero, Native.OpenExisting, Native.FileFlagOverlapped, IntPtr.Zero);
            if (handle.IsInvalid) continue;
            var attributes = new Native.HiddAttributes { Size = Marshal.SizeOf<Native.HiddAttributes>() };
            if (Native.HidD_GetAttributes(handle, ref attributes) && attributes.VendorID == VendorId && attributes.ProductID == ProductId
                && Capabilities(handle) is var (input, output) && input > 1 && output > 1)
                return new VoltronicHidStream(handle, input, output);
            handle.Dispose();
        }
        throw new InverterException(Loc.T("No inverter is plugged in by USB. Check the cable, or pick the COM port kind if it came with a serial cable."));
    }

    static (int Input, int Output)? Capabilities(SafeFileHandle handle)
    {
        if (!Native.HidD_GetPreparsedData(handle, out var data)) return null;
        try
        {
            return Native.HidP_GetCaps(data, out var caps) == Native.HidpStatusSuccess
                ? (caps.InputReportByteLength, caps.OutputReportByteLength) : null;
        }
        finally
        {
            Native.HidD_FreePreparsedData(data);
        }
    }

    static List<string> DevicePaths()
    {
        var paths = new List<string>();
        Native.HidD_GetHidGuid(out var guid);
        var set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, Native.DigcfPresent | Native.DigcfDeviceInterface);
        if (set == new IntPtr(-1)) return paths;
        try
        {
            var data = new Native.SpDeviceInterfaceData { Size = Marshal.SizeOf<Native.SpDeviceInterfaceData>() };
            for (uint i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var size, IntPtr.Zero);
                if (size == 0) continue;
                var detail = Marshal.AllocHGlobal(size);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W: a DWORD size, then the path.
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (Native.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero)
                        && Marshal.PtrToStringUni(detail + 4) is { Length: > 0 } path)
                        paths.Add(path);
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }
        return paths;
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        while (_received.Count == 0)
        {
            var report = new byte[_inputLength];
            var n = await _reports.ReadAsync(report, ct);
            if (n == 0) return 0;
            // Byte 0 is the report id; the rest is the answer, padded with NULs.
            foreach (var b in report.AsSpan(1, n - 1))
                if (b != 0) _received.Enqueue(b);
        }
        var count = Math.Min(buffer.Length, _received.Count);
        for (var i = 0; i < count; i++) buffer.Span[i] = _received.Dequeue();
        return count;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        // The inverters have no interrupt-out endpoint, so each report goes as a SET_REPORT.
        for (var at = 0; at < count; at += _outputLength - 1)
        {
            var report = new byte[_outputLength];
            Array.Copy(buffer, offset + at, report, 1, Math.Min(_outputLength - 1, count - at));
            if (!Native.HidD_SetOutputReport(_handle, report, report.Length))
                throw new IOException("the inverter didn't take the command", new Win32Exception());
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        Write(buffer.ToArray(), 0, buffer.Length);
        return ValueTask.CompletedTask;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _reports.Dispose();
        base.Dispose(disposing);
    }

    static class Native
    {
        public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
        public const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3, FileFlagOverlapped = 0x40000000;
        public const uint DigcfPresent = 2, DigcfDeviceInterface = 0x10;
        public const int HidpStatusSuccess = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct SpDeviceInterfaceData
        {
            public int Size;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HiddAttributes
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HidpCaps
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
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

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetAttributes(SafeFileHandle device, ref HiddAttributes attributes);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, out HidpCaps caps);
        [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_SetOutputReport(SafeFileHandle device, byte[] report, int length);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr deviceInfo, ref Guid interfaceGuid, uint index, ref SpDeviceInterfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, int detailSize, out int requiredSize, IntPtr deviceInfo);
        [DllImport("setupapi.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    }
}
