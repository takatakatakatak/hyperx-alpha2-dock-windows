using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HyperXAlpha2Dock.Dock;

namespace HyperXAlpha2Dock;

/// <summary>The window the tray icon opens: Dock tab (the drawn dock and its controls) and Lighting tab.</summary>
public partial class FlyoutWindow : Window
{
    const string GameGlyph = "", ChatGlyph = "";

    readonly Controller _ctl;
    readonly DockDrawing _drawing = new();
    readonly LevelRow _volume, _mic, _chat, _monitorLevel, _buttonBrightness, _ringBrightness;
    readonly SwatchRow _ringSwatches, _buttonSwatches;
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _meterHide = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _noticeHide = new() { Interval = TimeSpan.FromSeconds(8) };

    string _selectedKey = "";       // "", mic, chat, monitor, eq: which control shows under the drawing
    Meter? _meter;
    AudioState? _lastAudio;
    bool _suppressHide;
    long _hiddenAt;
    bool _allowClose;
    readonly bool _ready;   // false while InitializeComponent runs (XAML fires Checked early)

    internal FlyoutWindow(Controller ctl)
    {
        _ctl = ctl;
        InitializeComponent();

        DrawingHost.Content = _drawing;
        _drawing.KeyClicked += KeyPressed;
        _drawing.CentreClicked += () => ToggleAudio(AudioKey.MicMute, a => a.MicMute);

        _volume = Level("Volume", AudioKey.Volume);
        VolumeHost.Content = _volume;
        _mic = Level("Mic volume", AudioKey.MicVolume);
        MicHost.Content = _mic;
        _monitorLevel = Level("Level", AudioKey.MonitorLevel);
        MonitorHost.Content = _monitorLevel;

        _chat = new LevelRow(Ui.IconText(GameGlyph, "Game"), -5, 5, null, 74, Ui.IconText(null, "Chat", ChatGlyph));
        _chat.Moving += v => { ShowChat(v); ChatCaption.Text = ChatText(v); };
        _chat.Committed += v => { ShowChat(v); _ctl.Dock.SetAudio(AudioKey.Chat, v); };
        ChatHost.Content = _chat;

        _ringSwatches = new SwatchRow(false, () => _ctl.Settings.CustomColour);
        _ringSwatches.Picked += hex => _ctl.SetRing(hex);
        _ringSwatches.CustomRequested += () => PickCustom(hex => _ctl.SetRing(hex), _ctl.Settings.Colour);
        RingSwatchHost.Content = _ringSwatches;

        _buttonSwatches = new SwatchRow(true, () => _ctl.Settings.CustomColour);
        _buttonSwatches.Picked += v => _ctl.SetButtons(v);
        _buttonSwatches.CustomRequested += () => PickCustom(hex => _ctl.SetButtons(hex), _ctl.Settings.Buttons);
        ButtonSwatchHost.Content = _buttonSwatches;

        _buttonBrightness = new LevelRow(new TextBlock { Text = "Brightness" }, 0, 100, v => v + "%", 76);
        _buttonBrightness.Committed += v => _ctl.SetButtonBrightness(v);
        ButtonBrightnessHost.Content = _buttonBrightness;

        _ringBrightness = new LevelRow(new TextBlock { Text = "Ring" }, 0, 100, v => v + "%", 76);
        _ringBrightness.Committed += v => _ctl.SetRingBrightnessPercent(v);
        RingBrightnessHost.Content = _ringBrightness;

        // While the Dock tab is open, follow the real dock (its knob and keys change these too; events also arrive).
        _poll.Tick += (_, _) => { if (IsVisible && TabDock.IsChecked == true) _ctl.Dock.RequestAudioRead(); };
        _meterHide.Tick += (_, _) => { _meterHide.Stop(); _meter = null; UpdateAll(); };
        _noticeHide.Tick += (_, _) => { _noticeHide.Stop(); NoticeText.Visibility = Visibility.Collapsed; };

        Deactivated += (_, _) =>
        {
            if (_suppressHide) return;
            HideFlyout();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) HideFlyout(); };
        SizeChanged += (_, _) => { if (IsVisible) Reposition(); };
        _ready = true;
    }

    LevelRow Level(string label, AudioKey key)
    {
        var row = new LevelRow(new TextBlock { Text = label }, 0, 20, Pct);
        row.Moving += ShowLevel;
        row.Committed += v => { ShowLevel(v); _ctl.Dock.SetAudio(key, v); };
        return row;
    }

    static string Pct(int level) => (level * 5).ToString(CultureInfo.CurrentCulture) + "%";

    static string ChatText(int v) => v == 0 ? "Centre (balanced)" : v < 0 ? $"{-v} toward game" : $"{v} toward chat";

    // ---- showing and hiding ------------------------------------------------------------------------------------

    public void Toggle()
    {
        if (IsVisible) { HideFlyout(); return; }
        // A click on the tray icon while open first deactivates (hides) the window; don't reopen it at once.
        if (Environment.TickCount64 - _hiddenAt < 400) return;
        ShowNearTray();
    }

    public void ShowNearTray()
    {
        UpdateAll();
        if (!IsVisible) Show();
        UpdateLayout();
        Reposition();
        Activate();
        _poll.Start();
        _ctl.Dock.RequestAudioRead();
    }

    void HideFlyout()
    {
        if (!IsVisible) return;
        _hiddenAt = Environment.TickCount64;
        _poll.Stop();
        Hide();
    }

    /// <summary>Above the notification area: the corner of the work area next to the taskbar.</summary>
    void Reposition()
    {
        var wa = SystemParameters.WorkArea;
        double w = ActualWidth > 0 ? ActualWidth : Width, h = ActualHeight;
        double screenW = SystemParameters.PrimaryScreenWidth, screenH = SystemParameters.PrimaryScreenHeight;
        bool taskbarLeft = wa.Left > 0, taskbarTop = wa.Top > 0 && wa.Height < screenH;
        Left = taskbarLeft ? wa.Left : wa.Right - w;
        Top = taskbarTop ? wa.Top : wa.Bottom - h;
        if (Left + w > screenW) Left = screenW - w;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose) { e.Cancel = true; HideFlyout(); }
        base.OnClosing(e);
    }

    public new void Close()
    {
        _allowClose = true;
        base.Close();
    }

    public void ShowNotice(string msg)
    {
        NoticeText.Text = msg;
        NoticeText.Visibility = Visibility.Visible;
        _noticeHide.Stop();
        _noticeHide.Start();
    }

    // ---- actions -------------------------------------------------------------------------------------------------

    void KeyPressed(string id)
    {
        if (id == "mute") ToggleAudio(AudioKey.HeadphoneMute, a => a.HeadphoneMute);
        else if (id == "play") MediaKeys.PlayPause();
        else _selectedKey = _selectedKey == id ? "" : id;
        UpdateAll();
    }

    void ToggleAudio(AudioKey key, Func<AudioState, bool> current)
    {
        var a = _ctl.Dock.Audio;
        if (a == null) return;
        _ctl.Dock.SetAudio(key, current(a) ? 0 : 1);
    }

    void ShowMeter(Meter m)
    {
        _meter = m;
        _meterHide.Stop();
        _meterHide.Start();
        UpdateDrawing();
    }

    void ShowLevel(int level) => ShowMeter(new Meter(level / 20.0, Pct(level)));

    // Game side shows the controller icon, chat side the chat icon, like the dock's key.
    void ShowChat(int v) => ShowMeter(ChatMeter(v));

    void PickCustom(Action<string> apply, string current)
    {
        using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
        string start = Protocol.IsHex(current) ? current : _ctl.Settings.CustomColour;
        if (Protocol.IsHex(start))
        {
            var (r, g, b) = Protocol.ParseHex(start);
            dlg.Color = System.Drawing.Color.FromArgb(r, g, b);
        }
        _suppressHide = true;
        try
        {
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            string hex = $"{dlg.Color.R:x2}{dlg.Color.G:x2}{dlg.Color.B:x2}";
            _ctl.SetCustomColour(hex);
            _ringSwatches.SetCustom(hex);
            _buttonSwatches.SetCustom(hex);
            apply(hex);
        }
        finally
        {
            _suppressHide = false;
            Activate();
        }
    }

    void LightsSwitch_Click(object sender, RoutedEventArgs e) => _ctl.ToggleLights();

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (TabDock.IsChecked == true) _ctl.Dock.RequestAudioRead();
        UpdateAll();
    }

    void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (sender == ModeColour) _ctl.SetRing(_ctl.Settings.LastColour);
        else if (sender == ModeOff) _ctl.SetRing("off");
        else if (sender == ModeRainbow) _ctl.SetRing("rainbow");
    }

    void CentreButton_Click(object sender, RoutedEventArgs e)
    {
        ShowChat(0);
        _ctl.Dock.SetAudio(AudioKey.Chat, 0);
    }

    void MonitorSwitch_Click(object sender, RoutedEventArgs e) => ToggleAudio(AudioKey.Monitor, a => a.MonitorOn);

    // ---- rendering -------------------------------------------------------------------------------------------------

    static readonly Color Dark = Color.FromRgb(0x2A, 0x2A, 0x2C);

    public void UpdateAll()
    {
        if (!_ready) return;
        var s = _ctl.Settings;
        bool dock = _ctl.Dock.Connected;
        var a = _ctl.Dock.Audio;
        bool onDockTab = TabDock.IsChecked == true;

        // Dock changes seen while open (its own knob and keys) show on the drawing too; the first read doesn't.
        if (a != null && _lastAudio != null && IsVisible)
        {
            if (a.Volume != _lastAudio.Volume) ShowLevelQuiet(a.Volume);
            else if (_selectedKey == "mic" && a.MicVolume != _lastAudio.MicVolume) ShowLevelQuiet(a.MicVolume);
            else if (_selectedKey == "monitor" && a.MonitorLevel != _lastAudio.MonitorLevel) ShowLevelQuiet(a.MonitorLevel);
            else if (_selectedKey == "chat" && a.Chat != _lastAudio.Chat && !_chat.Busy) SetMeterQuiet(ChatMeter(a.Chat));
        }
        _lastAudio = a;

        bool hex = Protocol.IsHex(s.Colour);
        Color accent = hex ? Ui.Hex(s.Colour) : Ui.Hex(WindowsAccent.Hex());
        Application.Current.Resources["Accent"] = new SolidColorBrush(accent);
        HeroRing.Stroke = hex ? new SolidColorBrush(accent)
            : s.Colour == "rainbow" ? RainbowBrush()
            : new SolidColorBrush(Color.FromArgb(0x66, 0xE6, 0xE6, 0xE8));

        if (!dock) MetaText.Text = "Base station not connected";
        else if (onDockTab) MetaText.Text = DockMeta(a);
        else MetaText.Text = $"Ring {Controller.Describe(s.Colour)} · buttons {Controller.Describe(s.Buttons)}";

        LightsSwitch.IsChecked = s.Colour != "off";
        LightsSwitch.ToolTip = s.Colour == "off"
            ? $"Lights on: ring back to {Controller.Describe(s.LastColour)}"
            : "Lights off: ring dark (buttons unchanged)";

        NgenuityBanner.Visibility = _ctl.NgenuityRunning ? Visibility.Visible : Visibility.Collapsed;
        NoDockText.Visibility = dock ? Visibility.Collapsed : Visibility.Visible;
        ReadyPanel.Visibility = dock ? Visibility.Visible : Visibility.Collapsed;
        DockTab.Visibility = onDockTab ? Visibility.Visible : Visibility.Collapsed;
        LightingTab.Visibility = onDockTab ? Visibility.Collapsed : Visibility.Visible;

        // ---- Dock tab ----
        OffNote.Visibility = a?.HeadsetConnected == false ? Visibility.Visible : Visibility.Collapsed;
        bool haveAudio = a != null;
        foreach (var row in new[] { _volume, _mic, _chat, _monitorLevel }) row.IsEnabled = haveAudio;
        if (a != null)
        {
            _volume.SetValue(a.Volume);
            _mic.SetValue(a.MicVolume);
            _chat.SetValue(a.Chat);
            if (!_chat.Busy) ChatCaption.Text = ChatText(a.Chat);
            _monitorLevel.SetValue(a.MonitorLevel);
            _monitorLevel.IsEnabled = a.MonitorOn;
            _monitorLevel.Opacity = a.MonitorOn ? 1 : 0.45;
            MonitorSwitch.IsChecked = a.MonitorOn;
            CentreButton.IsEnabled = a.Chat != 0;
            EqNote.Text = $"Preset {a.Eq} of 3. The dock switches between three stored EQ curves: press EQ on the dock, then turn the knob. "
                        + "This app shows the preset but never changes it.";
        }
        MonitorSwitch.IsEnabled = haveAudio;
        MicPanel.Visibility = _selectedKey == "mic" ? Visibility.Visible : Visibility.Collapsed;
        ChatPanel.Visibility = _selectedKey == "chat" ? Visibility.Visible : Visibility.Collapsed;
        MonitorPanel.Visibility = _selectedKey == "monitor" ? Visibility.Visible : Visibility.Collapsed;
        EqPanel.Visibility = _selectedKey == "eq" ? Visibility.Visible : Visibility.Collapsed;
        UpdateDrawing();

        // ---- Lighting tab ----
        ModeColour.IsChecked = hex;
        ModeOff.IsChecked = s.Colour == "off";
        ModeRainbow.IsChecked = s.Colour == "rainbow";
        _ringSwatches.SetCurrent(s.Colour);
        _buttonSwatches.SetCurrent(s.Buttons);
        _buttonBrightness.SetValue(s.ButtonBrightness);
        _buttonBrightness.IsEnabled = s.Buttons != "off";
        _buttonBrightness.Opacity = s.Buttons != "off" ? 1 : 0.45;
        _ringBrightness.SetValue((int)Math.Round(s.Brightness / 2.55));
    }

    void ShowLevelQuiet(int level) => SetMeterQuiet(new Meter(level / 20.0, Pct(level)));

    static Meter ChatMeter(int v) => new((v + 5) / 10.0, v == 0 ? "0" : Math.Abs(v).ToString(CultureInfo.CurrentCulture),
                                        v < 0 ? GameGlyph : null, v > 0 ? ChatGlyph : null);

    void SetMeterQuiet(Meter m)
    {
        _meter = m;
        _meterHide.Stop();
        _meterHide.Start();
    }

    static string DockMeta(AudioState? a)
    {
        if (a == null) return "Reading…";
        if (a.HeadsetConnected == false) return "Headset off or out of range";
        if (a.Battery >= 0) return $"Headset on · battery {a.Battery}%" + (a.Charging ? " (charging)" : "");
        return "Headset on";
    }

    static LinearGradientBrush RainbowBrush()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        for (int i = 0; i <= 6; i++) g.GradientStops.Add(new GradientStop(Ui.Hsl(i / 7.0, 1, 0.55), i / 6.0));
        return g;
    }

    void UpdateDrawing()
    {
        if (!_ready) return;
        var s = _ctl.Settings;
        var a = _ctl.Dock.Audio;
        var ring = new Color[Protocol.RingLeds];
        for (int i = 0; i < ring.Length; i++)
            ring[i] = s.Colour == "off" ? Dark
                : s.Colour == "rainbow" ? Ui.Hsl(i / (double)Protocol.RingLeds, 1, 0.55)
                : Protocol.IsHex(s.Colour) ? Ui.Hex(s.Colour) : Dark;
        double opacity = s.Colour == "off" ? 1 : Math.Max(0.35, s.Brightness / 255.0);

        // What the drawing shows for each key: the colour the dock really has (see the Lighting tab).
        var keys = new Color[DockDrawing.Keys.Length];
        for (int i = 0; i < keys.Length; i++)
            keys[i] = s.Buttons == "off" ? Dark
                : Protocol.IsHex(s.Buttons) ? Ui.Hex(s.Buttons)
                : Ui.Hex(DockDrawing.Keys[i].Colour);

        Color meterColour = Protocol.IsHex(s.Colour) ? Ui.Hex(s.Colour) : Ui.Hex(WindowsAccent.Hex());
        _drawing.Render(ring, opacity, _meter, meterColour, a?.MicMute == true, keys, _selectedKey, a?.HeadphoneMute == true);
    }
}
