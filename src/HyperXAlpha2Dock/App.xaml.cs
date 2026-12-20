using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using HyperXAlpha2Dock.Dock;
using Microsoft.Win32;

namespace HyperXAlpha2Dock;

/// <summary>Settings plus the dock connection; the one place lighting changes are made and saved.</summary>
internal sealed class Controller
{
    public Settings Settings { get; }
    public DockService Dock { get; }
    public bool NgenuityRunning { get; set; }

    public event Action? LightingChanged;

    public Controller(Settings settings)
    {
        Settings = settings;
        Dock = new DockService(settings.ToLighting());
    }

    void Commit()
    {
        Settings.Save();
        Dock.SetLighting(Settings.ToLighting());
        LightingChanged?.Invoke();
    }

    public void SetRing(string v)
    {
        v = v.Trim().TrimStart('#').ToLowerInvariant();
        if (v == "off" || v == "rainbow") Settings.Colour = v;
        else if (Protocol.IsHex(v)) { Settings.Colour = v; Settings.LastColour = v; }
        else return;
        Commit();
    }

    public void ToggleLights() => SetRing(Settings.Colour == "off" ? Settings.LastColour : "off");

    public void SetButtons(string v)
    {
        v = v.Trim().TrimStart('#').ToLowerInvariant();
        if (v != "off" && v != "default" && !Protocol.IsHex(v)) return;
        Settings.Buttons = v;
        Commit();
    }

    public void SetRingBrightnessPercent(int p)
    {
        Settings.Brightness = Math.Clamp((int)Math.Round(p * 2.55), 0, 255);
        Commit();
    }

    public void SetButtonBrightness(int p)
    {
        Settings.ButtonBrightness = Math.Clamp(p, 0, 100);
        Commit();
    }

    public void SetCustomColour(string hex)
    {
        if (!Protocol.IsHex(hex)) return;
        Settings.CustomColour = hex;
        Settings.Save();
    }

    public static string Describe(string v) => v switch
    {
        "off" => "off",
        "rainbow" => "rainbow",
        "default" => "default",
        "keep" => "unchanged",
        _ => Protocol.IsHex(v) ? "#" + v.ToUpperInvariant() : "—",
    };
}

public partial class App : Application
{
    const string MutexName = @"Local\HyperXAlpha2Dock";
    const string ShowEventName = @"Local\HyperXAlpha2Dock.Show";

    Mutex? _mutex;
    EventWaitHandle? _showEvent;
    Controller? _ctl;
    Tray? _tray;
    FlyoutWindow? _flyout;
    DispatcherTimer? _ngenuityTimer;
    bool _updateQueued;
    bool _ngenuityChecking;

    static string LogPath => Path.Combine(Settings.Folder, "error.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            Log(ex.Exception);
            ex.Handled = true;
        };

        // One copy only: a second launch asks the running one to open its window, then quits.
        _mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch (Exception)
            {
                // the other copy is still starting
            }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var showThread = new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(() => _flyout?.ShowNearTray());
        }) { IsBackground = true, Name = "show listener" };
        showThread.Start();

        try { Autostart.Refresh(); } catch (Exception) { /* not fatal */ }

        _ctl = new Controller(Settings.Load());
        _flyout = new FlyoutWindow(_ctl);
        _tray = new Tray();
        _tray.LeftClick += () => _flyout.Toggle();
        _tray.MiddleClick += () => _ctl.ToggleLights();
        _tray.ToggleLights += () => _ctl.ToggleLights();
        _tray.Quit += Quit;

        _ctl.LightingChanged += QueueUpdate;
        _ctl.Dock.Changed += QueueUpdate;
        _ctl.Dock.Notice += msg => Dispatcher.BeginInvoke(() => _flyout.ShowNotice(msg));
        _ctl.Dock.Start();

        // The dock drops off the bus over sleep; reopen it on resume and send the lighting again.
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _ngenuityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _ngenuityTimer.Tick += (_, _) => CheckNgenuity();
        _ngenuityTimer.Start();
        CheckNgenuity();

        UpdateTray();
        bool fromAutostart = Array.Exists(e.Args, a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        if (!fromAutostart) _flyout.ShowNearTray();
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _ctl?.Dock.ForceReconnect();
    }

    void CheckNgenuity()
    {
        if (_ngenuityChecking || _ctl == null) return;
        _ngenuityChecking = true;
        Task.Run(Ngenuity.IsRunning).ContinueWith(t =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _ngenuityChecking = false;
                if (t.IsFaulted || _ctl == null) return;
                bool running = t.Result;
                if (running == _ctl.NgenuityRunning) return;
                _ctl.NgenuityRunning = running;
                _ctl.Dock.SetPaused(running);
                if (running) _tray?.ShowBalloon("NGENUITY is running, so lighting is paused here. It resumes when NGENUITY closes.");
                QueueUpdate();
            });
        });
    }

    void QueueUpdate()
    {
        if (_updateQueued) return;
        _updateQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _updateQueued = false;
            UpdateTray();
            _flyout?.UpdateAll();
        });
    }

    void UpdateTray()
    {
        if (_ctl == null || _tray == null) return;
        var s = _ctl.Settings;
        bool dock = _ctl.Dock.Connected;
        var a = _ctl.Dock.Audio;
        string status;
        if (!dock) status = "Base station not connected";
        else if (_ctl.NgenuityRunning) status = "NGENUITY running: lighting paused";
        else
        {
            status = $"Ring {Controller.Describe(s.Colour)} · buttons {Controller.Describe(s.Buttons)}";
            if (a?.HeadsetConnected == true && a.Battery >= 0) status += $" · battery {a.Battery}%";
            else if (a?.HeadsetConnected == false) status += " · headset off";
        }
        _tray.Update(s.Colour, dock, "HyperX Cloud Alpha 2 Dock\n" + status, status, s.Colour != "off");
    }

    void Quit()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _ngenuityTimer?.Stop();
        // Nothing needs sending: the ring returns to the dock's own rainbow by itself; buttons stay as set.
        _ctl?.Dock.Dispose();
        _tray?.Dispose();
        _flyout?.Close();
        _mutex?.ReleaseMutex();
        Shutdown();
    }

    internal static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}\n\n");
        }
        catch (Exception)
        {
            // nowhere to log
        }
    }
}
