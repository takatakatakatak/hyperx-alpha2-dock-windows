using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using HyperXAlpha2Dock.Hid;

namespace HyperXAlpha2Dock.Dock;

/// <summary>What the lighting should be. Colour: rrggbb | off | rainbow. Buttons: rrggbb | off | default | keep.</summary>
internal sealed record Lighting(string Colour, string Buttons, int Brightness, int ButtonBrightness);

/// <summary>
/// Owns the connection to the base station. One worker thread does every write (ring frames every 0.4 s, buttons
/// and brightness once per change or reconnect, audio reads and read-modify-writes); one reader thread per
/// connection collects replies and the dock's own change events (fb ..).
/// </summary>
internal sealed class DockService : IDisposable
{
    const int FramePeriodMs = 400;      // the dock reverts to its rainbow ~1-2 s after frames stop
    const int RetryMs = 2000;

    public event Action? Changed;               // raised on a background thread
    public event Action<string>? Notice;        // a problem worth showing the user; background thread

    readonly object _stateLock = new();
    readonly ConcurrentQueue<Action> _jobs = new();
    readonly ConcurrentQueue<byte[]> _replies = new();
    readonly AutoResetEvent _replyEvent = new(false);
    readonly AutoResetEvent _wake = new(false);
    readonly Thread _worker;

    volatile Lighting _lighting;
    volatile bool _paused;
    volatile bool _stop;
    volatile bool _reconnect;
    volatile bool _readerFailed;
    volatile bool _resendLighting;
    long _audioDue = long.MaxValue;   // Environment.TickCount64 when the next audio read is due

    HidDevice? _dev;
    Thread? _reader;
    ManualResetEvent? _readerStop;
    bool _connected;
    AudioState? _audio;

    public DockService(Lighting lighting)
    {
        _lighting = lighting;
        _worker = new Thread(Run) { IsBackground = true, Name = "dock worker" };
    }

    public void Start() => _worker.Start();

    public bool Connected { get { lock (_stateLock) return _connected; } }
    public AudioState? Audio { get { lock (_stateLock) return _audio; } }
    public bool Paused => _paused;

    public void SetLighting(Lighting l)
    {
        _lighting = l;
        _wake.Set();
    }

    /// <summary>Stop all lighting traffic (NGENUITY is running). On resume the lighting is sent again.</summary>
    public void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (!paused) _resendLighting = true;
        _wake.Set();
        Changed?.Invoke();
    }

    /// <summary>Close and reopen the device (after resume from sleep).</summary>
    public void ForceReconnect()
    {
        _reconnect = true;
        _wake.Set();
    }

    public void RequestAudioRead(int delayMs = 0)
    {
        long due = Environment.TickCount64 + delayMs;
        long cur;
        do
        {
            cur = Interlocked.Read(ref _audioDue);
            if (cur <= due) break;
        } while (Interlocked.CompareExchange(ref _audioDue, due, cur) != cur);
        _wake.Set();
    }

    /// <summary>Change one audio setting the way NGENUITY does: read the block, change one value, write it, re-read.</summary>
    public void SetAudio(AudioKey key, int value)
    {
        var (lo, hi) = AudioKeys.Range(key);
        if (value < lo || value > hi) return;
        lock (_stateLock)
            if (_audio != null) _audio = AudioKeys.With(_audio, key, value);
        _jobs.Enqueue(() => DoSetAudio(key, value));
        _wake.Set();
        Changed?.Invoke();
    }

    // ---- worker ----------------------------------------------------------------------------------------------

    void Run()
    {
        (string, int)? appliedButtons = null;
        int? appliedBrightness = null;
        long nextFrame = 0;

        while (!_stop)
        {
            if (_reconnect || _readerFailed)
            {
                _reconnect = false;
                bool failed = _readerFailed;
                CloseDevice();
                if (failed) { _wake.WaitOne(RetryMs); continue; }
            }

            if (_dev == null)
            {
                if (!TryOpen())
                {
                    _wake.WaitOne(RetryMs);
                    continue;
                }
                appliedButtons = null;
                appliedBrightness = null;
                nextFrame = 0;
                RequestAudioRead();
            }

            try
            {
                if (_resendLighting)
                {
                    _resendLighting = false;
                    appliedButtons = null;
                    appliedBrightness = null;
                }

                var s = _lighting;
                if (!_paused)
                {
                    var wantButtons = (s.Buttons, s.ButtonBrightness);
                    if (appliedButtons != wantButtons)
                    {
                        if (s.Buttons != "keep")
                            foreach (var p in Protocol.Buttons(s.Buttons, s.ButtonBrightness))
                            {
                                _dev!.Write(p);
                                Thread.Sleep(10);
                            }
                        appliedButtons = wantButtons;
                    }
                    if (appliedBrightness != s.Brightness)
                    {
                        _dev!.Write(Protocol.Brightness(s.Brightness));
                        appliedBrightness = s.Brightness;
                    }
                }

                while (!_stop && _jobs.TryDequeue(out var job)) job();

                long now = Environment.TickCount64;
                if (now >= Interlocked.Read(ref _audioDue))
                {
                    Interlocked.Exchange(ref _audioDue, long.MaxValue);
                    ReadAudio();
                }

                now = Environment.TickCount64;
                bool streaming = !_paused && s.Colour != "rainbow";
                if (streaming && now >= nextFrame)
                {
                    var (r, g, b) = s.Colour == "off" ? ((byte)0, (byte)0, (byte)0) : Protocol.ParseHex(s.Colour);
                    foreach (var p in Protocol.Frame(r, g, b)) _dev!.Write(p);
                    nextFrame = now + FramePeriodMs;
                }

                now = Environment.TickCount64;
                long until = streaming ? nextFrame : now + 1000;
                long due = Interlocked.Read(ref _audioDue);
                if (due < until) until = due;
                int wait = (int)Math.Clamp(until - now, 1, 1000);
                if (_jobs.IsEmpty) _wake.WaitOne(wait);
            }
            catch (Exception e) when (e is IOException || e is TimeoutException || e is ObjectDisposedException)
            {
                CloseDevice();
                _wake.WaitOne(RetryMs);
            }
        }
        CloseDevice();
    }

    bool TryOpen()
    {
        string? chosen = null;
        try
        {
            foreach (var path in HidDevice.EnumeratePaths(Protocol.Vid, Protocol.Pid))
            {
                if (!HidDevice.TryGetInfo(path, out var vid, out var pid, out var page, out var usage)) continue;
                if (vid != Protocol.Vid || pid != Protocol.Pid || page != Protocol.UsagePage || usage != Protocol.Usage) continue;
                chosen = path;
                if (path.Contains("mi_02", StringComparison.OrdinalIgnoreCase)) break;
            }
            if (chosen == null) return false;

            var dev = HidDevice.Open(chosen);
            var stop = new ManualResetEvent(false);
            while (_replies.TryDequeue(out _)) { }
            _readerFailed = false;
            _dev = dev;
            _readerStop = stop;
            _reader = new Thread(() => ReadLoop(dev, stop)) { IsBackground = true, Name = "dock reader" };
            _reader.Start();
            SetConnected(true);
            return true;
        }
        catch (IOException e)
        {
            Debug.WriteLine(e);
            return false;
        }
    }

    void CloseDevice()
    {
        if (_dev != null)
        {
            _readerStop?.Set();
            _reader?.Join(2000);
            _dev.Dispose();
            _readerStop?.Dispose();
            _dev = null;
            _reader = null;
            _readerStop = null;
        }
        _readerFailed = false;
        while (_replies.TryDequeue(out _)) { }
        SetConnected(false);
    }

    void SetConnected(bool connected)
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _connected != connected;
            _connected = connected;
            if (!connected) _audio = null;
        }
        if (changed) Changed?.Invoke();
    }

    // ---- reader ----------------------------------------------------------------------------------------------

    void ReadLoop(HidDevice dev, WaitHandle stop)
    {
        try
        {
            while (true)
            {
                var r = dev.Read(stop);
                if (r == null) return;              // asked to stop
                if (r.Length < 2) continue;
                if (r[0] == 0xFB) { HandleEvent(r); continue; }
                _replies.Enqueue(r);
                while (_replies.Count > 256) _replies.TryDequeue(out _);   // ring-frame ACKs nobody waits for
                _replyEvent.Set();
            }
        }
        catch (Exception e) when (e is IOException || e is ObjectDisposedException)
        {
            _readerFailed = true;
            _wake.Set();
        }
    }

    /// <summary>The dock reports changes made on the hardware as fb &lt;id&gt; &lt;value&gt; (battery: fb 13 00 &lt;pct&gt;).</summary>
    void HandleEvent(byte[] r)
    {
        byte id = r[1];
        byte v = r.Length > 2 ? r[2] : (byte)0;
        lock (_stateLock)
        {
            var a = _audio;
            if (a != null)
            {
                switch (id)
                {
                    case 0x13 when r.Length > 3 && r[3] <= 100: a = a with { Battery = r[3] }; break;
                    case 0x19 when v <= 20: a = a with { Volume = v }; break;
                    case 0x10 when v <= 20: a = a with { MicVolume = v }; break;
                    case 0x1D when v <= 20: a = a with { MonitorLevel = v }; break;
                    case 0x17 when v >= 0x7B && v <= 0x85: a = a with { Chat = v - 0x80 }; break;
                    case 0x18 when v <= 1: a = a with { HeadphoneMute = v == 1 }; break;
                    case 0x0E when v <= 1: a = a with { MonitorOn = v != 1 }; break;
                    case 0x1A when v >= 1 && v <= 3: a = a with { Eq = v }; break;
                }
                _audio = a;
            }
        }
        // Read the block shortly after anyway: it is the authority (mic mute, headset on/off and unknown ids too).
        if (id != 0x13) RequestAudioRead(300);
        Changed?.Invoke();
    }

    // ---- queries (worker thread only) ------------------------------------------------------------------------

    byte[]? Query(byte[] packet, Func<byte[], bool> match, int timeoutMs = 800)
    {
        while (_replies.TryDequeue(out _)) { }
        _dev!.Write(packet);
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            while (_replies.TryDequeue(out var r))
                if (match(r)) return r;
            _replyEvent.WaitOne((int)Math.Max(1, timeoutMs - sw.ElapsedMilliseconds));
        }
        return null;
    }

    static Func<byte[], bool> Reply(byte cmd, byte sub) => r => r.Length >= 2 && r[0] == cmd && r[1] == sub;

    bool ReadAudio()
    {
        var st = Audio ?? new AudioState();
        var r = Query(Protocol.Pkt(0x52, 0x01), Reply(0x53, 0x01));
        if (r != null && r.Length > 2) st = st with { HeadsetConnected = r[2] == 1 };
        r = Query(Protocol.Pkt(0x50, 0x02), Reply(0x51, 0x02), 500);
        if (r != null && r.Length > 3 && r[2] <= 100) st = st with { Battery = r[2], Charging = r[3] == 1 };
        r = Query(Protocol.Pkt(0x60, 0x02), Reply(0x61, 0x02));
        if (r == null) return false;
        try
        {
            st = AudioState.FromBlock(Protocol.BlockFromReply(r), st);
        }
        catch (FormatException e)
        {
            Notice?.Invoke(e.Message);
            return false;
        }
        lock (_stateLock) _audio = st;
        Changed?.Invoke();
        return true;
    }

    void DoSetAudio(AudioKey key, int value)
    {
        var r = Query(Protocol.Pkt(0x60, 0x02), Reply(0x61, 0x02));
        if (r == null) { Notice?.Invoke("Not changed: no reply from the base station."); return; }
        byte[] block;
        try
        {
            block = Protocol.BlockFromReply(r);
        }
        catch (FormatException e)
        {
            Notice?.Invoke("Not changed: " + e.Message);
            return;
        }
        AudioKeys.Apply(block, key, value);
        var pkt = new byte[64];
        pkt[0] = 0x60;
        pkt[1] = 0x01;
        Array.Copy(block, 0, pkt, 2, 12);
        var ack = Query(pkt, a => a.Length >= 16 && a[0] == 0xFF && a[14] == 0x60 && a[15] == 0x01);
        if (ack == null || ack[1] != 0x01)
        {
            Notice?.Invoke("Not changed: the base station did not accept the setting.");
            RequestAudioRead();
            return;
        }
        Thread.Sleep(150);
        if (ReadAudio())
        {
            var now = Audio;
            if (now != null && AudioKeys.Read(now, key) != value)
                Notice?.Invoke("The base station reports a different value than the one sent.");
        }
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        if (_worker.IsAlive) _worker.Join(3000);
    }
}
