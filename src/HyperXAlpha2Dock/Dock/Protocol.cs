using System;
using System.Collections.Generic;
using System.Globalization;

namespace HyperXAlpha2Dock.Dock;

/// <summary>
/// The HyperX Cloud Alpha 2 Wireless base station's controller protocol (USB 03f0:08be, interface 2, vendor
/// usage page 0xFF13 / usage 0xFF00). 64-byte reports: [cmd][sub][payload], cmd = report ID.
/// Same packets as bin/hyperx-ring in the Omarchy plugin; see PROTOCOL.md there.
/// </summary>
internal static class Protocol
{
    public const ushort Vid = 0x03F0;
    public const ushort Pid = 0x08BE;
    public const ushort UsagePage = 0xFF13;
    public const ushort Usage = 0xFF00;      // interface 0 shares the page with usage 0x0001: never that one

    public const int RingLeds = 21;          // LED 0 at 6 o'clock, clockwise
    const int FrameSlots = 40;               // two pages of 20 RGB slots

    /// <summary>NGENUITY's start-up button colours: the dock's own look (top row, then bottom row).</summary>
    public static readonly string[] DefaultButtons = { "3c0a5a", "001ec8", "18fff0", "c81400", "f7ad00", "3cdc14" };

    public static byte[] Pkt(params byte[] b)
    {
        var p = new byte[64];
        Array.Copy(b, p, Math.Min(b.Length, 64));
        return p;
    }

    /// <summary>One ring frame: page 0 (LEDs 0-19), page 1 (LED 20), show.</summary>
    public static List<byte[]> Frame(byte r, byte g, byte b)
    {
        var flat = new byte[FrameSlots * 3];
        for (int i = 0; i < RingLeds; i++)
        {
            flat[i * 3] = r;
            flat[i * 3 + 1] = g;
            flat[i * 3 + 2] = b;
        }
        var list = new List<byte[]>(3);
        for (int page = 0; page < 2; page++)
        {
            var p = new byte[64];
            p[0] = 0x44; p[1] = 0x02; p[2] = (byte)page; p[3] = 0x00;
            Array.Copy(flat, page * 60, p, 4, 60);
            list.Add(p);
        }
        list.Add(Pkt(0x44, 0x01, 0x02));
        return list;
    }

    public static byte[] Brightness(int v) => Pkt(0x40, 0x01, 0x00, 0x00, (byte)Math.Clamp(v, 0, 255));

    /// <summary>
    /// The three button packets. Button brightness is the colour itself (40 01 doesn't reach the buttons).
    /// The dock ignores pure black, so anything that rounds to black is sent as 010101, which looks off.
    /// </summary>
    public static List<byte[]> Buttons(string value, int percent)
    {
        string one = value == "off" ? "010101" : value;
        string[] colours = value == "default" ? DefaultButtons : new[] { one, one, one, one, one, one };
        var payload = new List<byte> { 0x44, 0x04, 0x00, 0x00 };
        foreach (var hex in colours)
        {
            var (r, g, b) = ParseHex(hex);
            byte sr = Scale(r, percent), sg = Scale(g, percent), sb = Scale(b, percent);
            if (sr == 0 && sg == 0 && sb == 0) { sr = sg = sb = 1; }
            payload.Add(sr); payload.Add(sg); payload.Add(sb);
        }
        return new List<byte[]>
        {
            Pkt(0x44, 0x03, 0x01, 0x01, 0x00, 0x02),
            Pkt(payload.ToArray()),
            Pkt(0x42, 0x02, 0x02, 0x00, 0x06),
        };
    }

    // Python's round() is banker's rounding; match it so the dock gets the same bytes as on Linux.
    static byte Scale(byte c, int percent) => (byte)Math.Round(c * Math.Clamp(percent, 0, 100) / 100.0, MidpointRounding.ToEven);

    public static bool IsHex(string? s)
    {
        if (s == null || s.Length != 6) return false;
        foreach (char ch in s)
            if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f'))) return false;
        return true;
    }

    public static (byte r, byte g, byte b) ParseHex(string hex)
    {
        int v = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    // ---- Audio settings block ------------------------------------------------------------------------------
    // 60 02 -> 61 02 5a 00 <12-byte block>; 60 01 + the same 12 bytes writes it back. Bytes 2, 3, 6, 7 unknown:
    // always preserved (read-modify-write). EQ (byte 11) is never changed by this app.
    public const int BlockMicMute = 0, BlockMicVolume = 1, BlockSidetone = 4, BlockSidetoneLevel = 5,
                     BlockChat = 8, BlockHeadphonesOn = 9, BlockVolume = 10, BlockEq = 11;

    static readonly (string name, int index, int lo, int hi)[] BlockRanges =
    {
        ("mic_mute", 0, 0, 1), ("mic_volume", 1, 0, 20), ("sidetone", 4, 0, 1), ("sidetone_level", 5, 0, 20),
        ("chat_raw", 8, 0x7B, 0x85), ("headphones_on", 9, 0, 1), ("volume", 10, 0, 20), ("eq", 11, 1, 3),
    };

    /// <summary>Takes the block out of a 61 02 reply, refusing anything that doesn't look like one.</summary>
    public static byte[] BlockFromReply(byte[] reply)
    {
        if (reply.Length < 16) throw new FormatException("short 61 02 reply");
        var b = new byte[12];
        Array.Copy(reply, 4, b, 0, 12);
        foreach (var (name, i, lo, hi) in BlockRanges)
            if (b[i] < lo || b[i] > hi)
                throw new FormatException($"unexpected {name}=0x{b[i]:x2} in the dock's settings block");
        return b;
    }
}

/// <summary>Everything the Dock tab shows, as last read from the base station.</summary>
internal sealed record AudioState
{
    public bool? HeadsetConnected { get; init; }
    public int Battery { get; init; } = -1;          // -1 unknown
    public bool Charging { get; init; }
    public bool MicMute { get; init; }
    public int MicVolume { get; init; }              // 0-20
    public bool MonitorOn { get; init; }
    public int MonitorLevel { get; init; }           // 0-20
    public int Chat { get; init; }                   // -5 all game .. 0 centre .. 5 all chat
    public bool HeadphoneMute { get; init; }
    public int Volume { get; init; }                 // 0-20
    public int Eq { get; init; }                     // 1-3

    public static AudioState FromBlock(byte[] b, AudioState? previous) => (previous ?? new AudioState()) with
    {
        MicMute = b[Protocol.BlockMicMute] == 1,
        MicVolume = b[Protocol.BlockMicVolume],
        MonitorOn = b[Protocol.BlockSidetone] == 1,
        MonitorLevel = b[Protocol.BlockSidetoneLevel],
        Chat = b[Protocol.BlockChat] - 0x80,
        HeadphoneMute = b[Protocol.BlockHeadphonesOn] == 0,
        Volume = b[Protocol.BlockVolume],
        Eq = b[Protocol.BlockEq],
    };
}

/// <summary>An audio setting the app may change, with its allowed range.</summary>
internal enum AudioKey { MicMute, MicVolume, Monitor, MonitorLevel, Chat, HeadphoneMute, Volume }

internal static class AudioKeys
{
    public static (int lo, int hi) Range(AudioKey k) => k switch
    {
        AudioKey.MicMute or AudioKey.Monitor or AudioKey.HeadphoneMute => (0, 1),
        AudioKey.Chat => (-5, 5),
        _ => (0, 20),
    };

    public static void Apply(byte[] block, AudioKey k, int v)
    {
        switch (k)
        {
            case AudioKey.MicMute: block[Protocol.BlockMicMute] = (byte)v; break;
            case AudioKey.MicVolume: block[Protocol.BlockMicVolume] = (byte)v; break;
            case AudioKey.Monitor: block[Protocol.BlockSidetone] = (byte)v; break;
            case AudioKey.MonitorLevel: block[Protocol.BlockSidetoneLevel] = (byte)v; break;
            case AudioKey.Chat: block[Protocol.BlockChat] = (byte)(0x80 + v); break;
            case AudioKey.HeadphoneMute: block[Protocol.BlockHeadphonesOn] = (byte)(1 - v); break;
            case AudioKey.Volume: block[Protocol.BlockVolume] = (byte)v; break;
        }
    }

    /// <summary>The state as it will be once the dock takes the change (shown at once; the re-read confirms it).</summary>
    public static AudioState With(AudioState s, AudioKey k, int v) => k switch
    {
        AudioKey.MicMute => s with { MicMute = v == 1 },
        AudioKey.MicVolume => s with { MicVolume = v },
        AudioKey.Monitor => s with { MonitorOn = v == 1 },
        AudioKey.MonitorLevel => s with { MonitorLevel = v },
        AudioKey.Chat => s with { Chat = v },
        AudioKey.HeadphoneMute => s with { HeadphoneMute = v == 1 },
        AudioKey.Volume => s with { Volume = v },
        _ => s,
    };

    public static int Read(AudioState s, AudioKey k) => k switch
    {
        AudioKey.MicMute => s.MicMute ? 1 : 0,
        AudioKey.MicVolume => s.MicVolume,
        AudioKey.Monitor => s.MonitorOn ? 1 : 0,
        AudioKey.MonitorLevel => s.MonitorLevel,
        AudioKey.Chat => s.Chat,
        AudioKey.HeadphoneMute => s.HeadphoneMute ? 1 : 0,
        AudioKey.Volume => s.Volume,
        _ => 0,
    };
}
