using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace HyperXAlpha2Dock;

/// <summary>Start with Windows: a value under HKCU\...\Run (per user, no admin).</summary>
internal static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "HyperX Alpha 2 Dock";

    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(ValueName) is string s && s.Length > 0;
    }

    /// <summary>If enabled but the exe has moved, point the entry at this copy.</summary>
    public static void Refresh()
    {
        if (IsEnabled()) Set(true);
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(ValueName, Command);
        else k.DeleteValue(ValueName, false);
    }
}

/// <summary>The play/pause key: the same media key the dock's green key sends, via SendInput.</summary>
internal static class MediaKeys
{
    const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;
    const uint INPUT_KEYBOARD = 1;
    const uint KEYEVENTF_EXTENDEDKEY = 0x1;
    const uint KEYEVENTF_KEYUP = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion u; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, INPUT[] inputs, int size);

    public static void PlayPause()
    {
        var down = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = VK_MEDIA_PLAY_PAUSE, dwFlags = KEYEVENTF_EXTENDEDKEY } } };
        var up = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = VK_MEDIA_PLAY_PAUSE, dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP } } };
        SendInput(2, new[] { down, up }, Marshal.SizeOf<INPUT>());
    }
}

internal static class Ngenuity
{
    /// <summary>True if any NGENUITY process is running (it would stream lighting too).</summary>
    public static bool IsRunning()
    {
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.ProcessName.Contains("ngenuity", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (Exception)
            {
                // process exited while we looked
            }
            finally
            {
                p.Dispose();
            }
        }
        return false;
    }
}

internal static class WindowsAccent
{
    /// <summary>The Windows accent colour as rrggbb (HKCU\Software\Microsoft\Windows\DWM\AccentColor is 0xAABBGGRR).</summary>
    public static string Hex()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (k?.GetValue("AccentColor") is int abgr)
            {
                int r = abgr & 0xFF, g = (abgr >> 8) & 0xFF, b = (abgr >> 16) & 0xFF;
                return $"{r:x2}{g:x2}{b:x2}";
            }
        }
        catch (Exception)
        {
            // fall through
        }
        return "0078d4";
    }
}
