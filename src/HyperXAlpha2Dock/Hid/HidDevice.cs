using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using static HyperXAlpha2Dock.Hid.HidNative;

namespace HyperXAlpha2Dock.Hid;

/// <summary>
/// One open HID top-level collection, with overlapped reads and writes so a pending read never blocks a write.
/// Windows' HID class driver gives every vendor collection to the user without admin rights or a driver.
/// </summary>
internal sealed unsafe class HidDevice : IDisposable
{
    readonly SafeFileHandle _handle;
    readonly ManualResetEvent _readEvent = new(false);
    readonly ManualResetEvent _writeEvent = new(false);
    readonly object _writeLock = new();

    public string Path { get; }
    public int InputLength { get; }
    public int OutputLength { get; }

    HidDevice(SafeFileHandle handle, string path, int inputLength, int outputLength)
    {
        _handle = handle;
        Path = path;
        InputLength = inputLength;
        OutputLength = outputLength;
    }

    /// <summary>Device interface paths of every present HID collection whose path names this VID/PID.</summary>
    public static List<string> EnumeratePaths(ushort vid, ushort pid)
    {
        var result = new List<string>();
        string needle = $"vid_{vid:x4}&pid_{pid:x4}";
        HidD_GetHidGuid(out Guid hidGuid);
        IntPtr set = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == INVALID_HANDLE_VALUE || set == IntPtr.Zero) return result;
        try
        {
            for (int i = 0; ; i++)
            {
                var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data)) break;
                SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W: DWORD cbSize, then the path. cbSize is 8 on x64.
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, buf, size, out _, IntPtr.Zero)) continue;
                    string? path = Marshal.PtrToStringUni(buf + 4);
                    if (path != null && path.Contains(needle, StringComparison.OrdinalIgnoreCase)) result.Add(path);
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return result;
    }

    /// <summary>Reads VID/PID and the top-level usage of a collection without opening it for I/O.</summary>
    public static bool TryGetInfo(string path, out ushort vid, out ushort pid, out ushort usagePage, out ushort usage)
    {
        vid = pid = usagePage = usage = 0;
        using var h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return false;
        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(h, ref attr)) return false;
        vid = attr.VendorID;
        pid = attr.ProductID;
        if (!GetCaps(h, out HIDP_CAPS caps)) return false;
        usagePage = caps.UsagePage;
        usage = caps.Usage;
        return true;
    }

    static bool GetCaps(SafeFileHandle h, out HIDP_CAPS caps)
    {
        caps = default;
        if (!HidD_GetPreparsedData(h, out IntPtr pp)) return false;
        try
        {
            return HidP_GetCaps(pp, out caps) == HIDP_STATUS_SUCCESS;
        }
        finally
        {
            HidD_FreePreparsedData(pp);
        }
    }

    public static HidDevice Open(string path)
    {
        var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new IOException($"cannot open the base station (Windows error {err})");
        }
        if (!GetCaps(h, out HIDP_CAPS caps))
        {
            h.Dispose();
            throw new IOException("cannot read the base station's HID capabilities");
        }
        return new HidDevice(h, path, caps.InputReportByteLength, caps.OutputReportByteLength);
    }

    /// <summary>
    /// Writes one output report. The first byte is the report ID, which on this device is also the command byte.
    /// </summary>
    public void Write(ReadOnlySpan<byte> report, int timeoutMs = 1000)
    {
        if (report.Length == 0 || report.Length > OutputLength) throw new ArgumentException("bad report length");
        byte cmd = report[0];
        // Hard safety rail: 10-15 are system/firmware commands (10 02 reboots the dock), f0+ are update/system.
        if ((cmd >= 0x10 && cmd <= 0x15) || cmd >= 0xF0)
            throw new InvalidOperationException($"refusing to send command {cmd:x2}");

        var buf = new byte[OutputLength];
        report.CopyTo(buf);
        lock (_writeLock)
        {
            _writeEvent.Reset();
            var ov = new NativeOverlapped { EventHandle = _writeEvent.SafeWaitHandle.DangerousGetHandle() };
            fixed (byte* p = buf)
            {
                if (!WriteFile(_handle, p, buf.Length, IntPtr.Zero, &ov))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_IO_PENDING) throw new IOException($"write failed (Windows error {err})");
                    if (!_writeEvent.WaitOne(timeoutMs))
                    {
                        CancelIoEx(_handle, &ov);
                        GetOverlappedResult(_handle, &ov, out _, true);
                        throw new IOException("write timed out");
                    }
                }
                if (!GetOverlappedResult(_handle, &ov, out int written, false))
                    throw new IOException($"write failed (Windows error {Marshal.GetLastWin32Error()})");
                if (written != buf.Length) throw new IOException("short write");
            }
        }
    }

    /// <summary>
    /// Blocks until an input report arrives (returns it, report ID first) or <paramref name="cancel"/> is set (returns null).
    /// Throws IOException when the device has gone (unplugged, sleep).
    /// </summary>
    public byte[]? Read(WaitHandle cancel)
    {
        var buf = new byte[Math.Max(InputLength, 64)];
        _readEvent.Reset();
        var ov = new NativeOverlapped { EventHandle = _readEvent.SafeWaitHandle.DangerousGetHandle() };
        fixed (byte* p = buf)
        {
            if (!ReadFile(_handle, p, InputLength, IntPtr.Zero, &ov))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_IO_PENDING) throw new IOException($"read failed (Windows error {err})");
                if (WaitHandle.WaitAny(new WaitHandle[] { _readEvent, cancel }) == 1)
                {
                    CancelIoEx(_handle, &ov);
                    GetOverlappedResult(_handle, &ov, out _, true);
                    return null;
                }
            }
            if (!GetOverlappedResult(_handle, &ov, out int n, false))
                throw new IOException($"read failed (Windows error {Marshal.GetLastWin32Error()})");
            if (n <= 0) return Array.Empty<byte>();
            var r = new byte[n];
            Array.Copy(buf, r, n);
            return r;
        }
    }

    public void Dispose()
    {
        _handle.Dispose();
        _readEvent.Dispose();
        _writeEvent.Dispose();
    }
}
