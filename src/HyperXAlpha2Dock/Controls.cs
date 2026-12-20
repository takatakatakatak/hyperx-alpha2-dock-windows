using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using HyperXAlpha2Dock.Dock;

namespace HyperXAlpha2Dock;

internal static class Ui
{
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static Brush Fg => (Brush)Application.Current.Resources["Fg"];
    public static Brush Dim => (Brush)Application.Current.Resources["Dim"];

    public static Color Hex(string hex)
    {
        var (r, g, b) = Protocol.ParseHex(hex);
        return Color.FromRgb(r, g, b);
    }

    public static Color Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs(h * 6 % 2 - 1));
        double m = l - c / 2;
        (double r, double g, double b) = (h * 6) switch
        {
            < 1 => (c, x, 0d), < 2 => (x, c, 0d), < 3 => (0d, c, x), < 4 => (0d, x, c), < 5 => (x, 0d, c), _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    /// <summary>A TextBlock holding an icon glyph and/or text, in the right fonts.</summary>
    public static TextBlock IconText(string? glyphBefore, string text, string? glyphAfter = null, double size = 12)
    {
        var t = new TextBlock { FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        if (glyphBefore != null) t.Inlines.Add(new Run(glyphBefore + " ") { FontFamily = Icons, BaselineAlignment = BaselineAlignment.Center });
        t.Inlines.Add(new Run(text));
        if (glyphAfter != null) t.Inlines.Add(new Run(" " + glyphAfter) { FontFamily = Icons, BaselineAlignment = BaselineAlignment.Center });
        return t;
    }
}

/// <summary>
/// Label, slider, value. Sends once the user lets go (or pauses 350 ms), so a drag is one write to the dock.
/// While the user holds it, values read from the dock don't move it.
/// </summary>
internal sealed class LevelRow : Grid
{
    public readonly Slider Slider;
    readonly TextBlock _value;
    readonly Func<int, string>? _format;
    readonly DispatcherTimer _commit;
    bool _programmatic;
    bool _pending;
    int _pendingValue;

    public event Action<int>? Moving;
    public event Action<int>? Committed;

    public LevelRow(UIElement label, int min, int max, Func<int, string>? format, double labelWidth = 96, UIElement? right = null)
    {
        _format = format;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Margin = new Thickness(0, 2, 0, 2);

        if (label is TextBlock lt) { lt.Foreground = Ui.Dim; lt.FontSize = 12; lt.VerticalAlignment = VerticalAlignment.Center; }
        Children.Add(label);

        Slider = new Slider { Minimum = min, Maximum = max, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        SetColumn(Slider, 1);
        Children.Add(Slider);

        _value = new TextBlock { Foreground = Ui.Dim, FontSize = 12, MinWidth = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        UIElement rightEl = right ?? _value;
        if (rightEl is TextBlock rt) { rt.Foreground = Ui.Dim; rt.FontSize = 12; rt.VerticalAlignment = VerticalAlignment.Center; }
        SetColumn(rightEl, 2);
        Children.Add(rightEl);

        _commit = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _commit.Tick += (_, _) => Commit();

        Slider.ValueChanged += (_, e) =>
        {
            int v = (int)Math.Round(e.NewValue);
            if (_format != null) _value.Text = _format(v);
            if (_programmatic) return;
            _pendingValue = v;
            _pending = true;
            Moving?.Invoke(v);
            _commit.Stop();
            _commit.Start();
        };
        Slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Commit()));
        Slider.PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(Commit);
        Slider.KeyUp += (_, _) => Commit();
    }

    void Commit()
    {
        _commit.Stop();
        if (!_pending || Slider.IsMouseCaptureWithin) return;
        _pending = false;
        Committed?.Invoke(_pendingValue);
    }

    public bool Busy => _pending || Slider.IsMouseCaptureWithin;

    public void SetValue(int v)
    {
        if (Busy) return;
        _programmatic = true;
        Slider.Value = v;
        _programmatic = false;
        if (_format != null) _value.Text = _format(v);
    }
}

/// <summary>Colour presets, the Windows accent, a custom colour, (optionally) Off and the dock's own colours, a hex field.</summary>
internal sealed class SwatchRow : StackPanel
{
    // LED-friendly presets: fully saturated, since muted colours come out white-ish on LEDs.
    public static readonly (string hex, string name)[] Presets =
    {
        ("ff0000", "Red"), ("ff3000", "Orange"), ("ffa000", "Amber"), ("00ff00", "Green"), ("00ffc0", "Teal"),
        ("0040ff", "Blue"), ("8000ff", "Purple"), ("ff00a0", "Pink"), ("ffffff", "White"),
    };

    readonly List<(Func<string> key, Swatch swatch)> _swatches = new();
    readonly TextBox _hex;
    readonly Swatch _custom;
    string _current = "";

    public event Action<string>? Picked;
    public event Action? CustomRequested;

    public SwatchRow(bool withOffAndDefault, Func<string> customHex)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (withOffAndDefault)
        {
            Add(wrap, () => "off", new Swatch(SwatchKind.Off, "000000", "Off"), "off");
            Add(wrap, () => "default", new Swatch(SwatchKind.Default, "000000", "The dock's own colours"), "default");
        }
        foreach (var (hex, name) in Presets) Add(wrap, () => hex, new Swatch(SwatchKind.Solid, hex, name), hex);

        var accent = new Swatch(SwatchKind.Accent, WindowsAccent.Hex(), "Windows accent colour");
        accent.MouseEnter += (_, _) => accent.SetHex(WindowsAccent.Hex());
        _swatches.Add((() => WindowsAccent.Hex(), accent));
        accent.Clicked += () => Picked?.Invoke(WindowsAccent.Hex());
        wrap.Children.Add(accent);

        _custom = new Swatch(SwatchKind.Custom, Protocol.IsHex(customHex()) ? customHex() : "000000", "Pick any colour…");
        _custom.Clicked += () => CustomRequested?.Invoke();
        wrap.Children.Add(_custom);
        Children.Add(wrap);

        var hexRow = new StackPanel { Orientation = Orientation.Horizontal };
        hexRow.Children.Add(new TextBlock { Text = "#", Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        _hex = new TextBox { Width = 90, MaxLength = 7, ToolTip = "Type a colour as RRGGBB and press Enter" };
        _hex.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            string v = _hex.Text.Trim().TrimStart('#').ToLowerInvariant();
            if (Protocol.IsHex(v)) Picked?.Invoke(v);
            else _hex.Text = Protocol.IsHex(_current) ? _current.ToUpperInvariant() : "";
            e.Handled = true;
        };
        hexRow.Children.Add(_hex);
        Children.Add(hexRow);
    }

    void Add(Panel wrap, Func<string> key, Swatch s, string value)
    {
        s.Clicked += () => Picked?.Invoke(value);
        _swatches.Add((key, s));
        wrap.Children.Add(s);
    }

    public void SetCustom(string hex)
    {
        if (Protocol.IsHex(hex)) _custom.SetHex(hex);
    }

    public void SetCurrent(string current)
    {
        _current = current;
        bool matched = false;
        foreach (var (key, s) in _swatches)
        {
            bool sel = !matched && key() == current;
            s.Selected = sel;
            matched |= sel;
        }
        _custom.Selected = !matched && Protocol.IsHex(current);
        if (!_hex.IsKeyboardFocused) _hex.Text = Protocol.IsHex(current) ? current.ToUpperInvariant() : "";
    }
}

internal enum SwatchKind { Solid, Off, Default, Accent, Custom }

/// <summary>One round colour chip.</summary>
internal sealed class Swatch : Grid
{
    readonly Ellipse _chip;
    readonly SwatchKind _kind;
    bool _selected;

    public event Action? Clicked;

    public Swatch(SwatchKind kind, string hex, string name)
    {
        _kind = kind;
        Width = Height = 30;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        ToolTip = name;
        _chip = new Ellipse { Width = 24, Height = 24, StrokeThickness = 1 };
        Children.Add(_chip);
        switch (kind)
        {
            case SwatchKind.Off:
                _chip.Fill = Brushes.Transparent;
                Children.Add(new Line { X1 = 0, Y1 = 18, X2 = 18, Y2 = 0, Stroke = new SolidColorBrush(Color.FromArgb(0xB0, 0xE6, 0xE6, 0xE8)), StrokeThickness = 2,
                                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false });
                break;
            case SwatchKind.Default:
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                string[] stops = { "8a2be2", "1e50ff", "18fff0", "3cdc14", "f7ad00", "ff2000" };
                for (int i = 0; i < stops.Length; i++) g.GradientStops.Add(new GradientStop(Ui.Hex(stops[i]), i / 5.0));
                _chip.Fill = g;
                break;
            case SwatchKind.Accent:
                _chip.Fill = new SolidColorBrush(Ui.Hex(hex));
                Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Brushes.White, Opacity = 0.85, IsHitTestVisible = false });
                break;
            case SwatchKind.Custom:
                _chip.Fill = new SolidColorBrush(Ui.Hex(hex));
                Children.Add(new TextBlock { Text = "", FontFamily = Ui.Icons, FontSize = 11, Foreground = Brushes.White,
                                             HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false });
                break;
            default:
                _chip.Fill = new SolidColorBrush(Ui.Hex(hex));
                break;
        }
        UpdateStroke();
        MouseEnter += (_, _) => UpdateStroke();
        MouseLeave += (_, _) => UpdateStroke();
        MouseLeftButtonUp += (_, e) => { Clicked?.Invoke(); e.Handled = true; };
    }

    public void SetHex(string hex)
    {
        if (_kind is SwatchKind.Solid or SwatchKind.Accent or SwatchKind.Custom) _chip.Fill = new SolidColorBrush(Ui.Hex(hex));
    }

    public bool Selected
    {
        get => _selected;
        set { _selected = value; UpdateStroke(); }
    }

    void UpdateStroke()
    {
        bool hot = _selected || IsMouseOver;
        _chip.Stroke = hot ? Ui.Fg : new SolidColorBrush(Color.FromArgb(0x60, 0xE6, 0xE6, 0xE8));
        _chip.StrokeThickness = hot ? 2 : 1;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = IsMouseOver ? new ScaleTransform(1.1, 1.1) : Transform.Identity;
    }
}

/// <summary>What the knob's ring shows while a level changes: filled to the level from 6 o'clock, text in the centre.</summary>
internal sealed record Meter(double Fraction, string Text, string? GlyphBefore = null, string? GlyphAfter = null);

/// <summary>
/// The base station, drawn: dark body, the knob with its 21-LED ring in the live ring colour, the mic-mute centre
/// (clickable), and the six keys in their live colours with labels and tooltips. Layout follows the real dock.
/// </summary>
internal sealed class DockDrawing : Border
{
    public sealed record KeyInfo(string Id, string Glyph, string Label, string Tip, string Colour);

    // Top row, then bottom row, as on the dock. Glyphs: Segoe Fluent Icons / MDL2 Assets.
    public static readonly KeyInfo[] Keys =
    {
        new("mic", "", "Mic volume", "Mic volume. On the dock: press, then turn the knob (press again or wait to finish).", "8a2be2"),
        new("chat", "", "Game / Chat", "Game / chat balance. On the dock: press, then turn the knob. Hold to centre it.", "1e50ff"),
        new("monitor", "", "Mic monitoring", "Mic monitoring (hear your own voice). On the dock: press, then turn the knob for the level; hold to switch it on or off.", "18d8f0"),
        new("mute", "", "Mute", "Mute the headphones. Same on the dock: press to mute or unmute.", "ff3010"),
        new("eq", "", "EQ", "Hardware EQ preset. On the dock: press, then turn the knob.", "f0d000"),
        new("play", "", "Play / Pause", "Play / pause your media player. Same on the dock.", "3cdc14"),
    };

    const double KnobSize = 150, LedSize = 10, LedOrbit = KnobSize / 2 - 14, CentreSize = KnobSize * 0.58;

    readonly Ellipse[] _leds = new Ellipse[Protocol.RingLeds];
    readonly Border _centre;
    readonly Grid _micGlyph;
    readonly Line _micSlash;
    readonly TextBlock _micIcon;
    readonly TextBlock _meterText;
    readonly Border[] _caps = new Border[6];
    readonly TextBlock[] _labels = new TextBlock[6];
    readonly FrameworkElement[] _keys = new FrameworkElement[6];

    public event Action<string>? KeyClicked;
    public event Action? CentreClicked;

    public DockDrawing()
    {
        Width = 232;
        CornerRadius = new CornerRadius(22);
        Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x20));
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Center;
        var stack = new StackPanel { Margin = new Thickness(0, 16, 0, 16) };
        Child = stack;

        // ---- knob ----
        var knob = new Canvas { Width = KnobSize, Height = KnobSize, HorizontalAlignment = HorizontalAlignment.Center };
        knob.Children.Add(new Ellipse { Width = KnobSize, Height = KnobSize, Fill = new SolidColorBrush(Color.FromRgb(0x13, 0x13, 0x15)),
                                        Stroke = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2F)), StrokeThickness = 2 });
        for (int i = 0; i < _leds.Length; i++)
        {
            // LED 0 sits at 6 o'clock and the numbering runs clockwise, as on the hardware.
            double a = Math.PI / 2 + i * 2 * Math.PI / Protocol.RingLeds;
            var led = new Ellipse { Width = LedSize, Height = LedSize, Fill = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2C)) };
            Canvas.SetLeft(led, KnobSize / 2 + LedOrbit * Math.Cos(a) - LedSize / 2);
            Canvas.SetTop(led, KnobSize / 2 + LedOrbit * Math.Sin(a) - LedSize / 2);
            knob.Children.Add(led);
            _leds[i] = led;
        }

        _micIcon = new TextBlock { Text = "", FontFamily = Ui.Icons, FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _micSlash = new Line { X1 = 0, Y1 = 0, X2 = 30, Y2 = 30, StrokeThickness = 3, Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)),
                               HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
                               StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        _micGlyph = new Grid();
        _micGlyph.Children.Add(_micIcon);
        _micGlyph.Children.Add(_micSlash);
        _meterText = new TextBlock { FontSize = 22, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)),
                                     HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var centreGrid = new Grid();
        centreGrid.Children.Add(_micGlyph);
        centreGrid.Children.Add(_meterText);
        _centre = new Border
        {
            Width = CentreSize, Height = CentreSize, CornerRadius = new CornerRadius(CentreSize / 2),
            Background = new SolidColorBrush(Color.FromRgb(0x19, 0x19, 0x1C)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, Child = centreGrid,
        };
        _centre.MouseEnter += (_, _) => _centre.Background = new SolidColorBrush(Color.FromRgb(0x27, 0x27, 0x2B));
        _centre.MouseLeave += (_, _) => _centre.Background = new SolidColorBrush(Color.FromRgb(0x19, 0x19, 0x1C));
        _centre.MouseLeftButtonUp += (_, e) => { CentreClicked?.Invoke(); e.Handled = true; };
        Canvas.SetLeft(_centre, (KnobSize - CentreSize) / 2);
        Canvas.SetTop(_centre, (KnobSize - CentreSize) / 2);
        knob.Children.Add(_centre);
        stack.Children.Add(knob);

        // ---- keys ----
        var grid = new UniformGrid { Columns = 3, Rows = 2, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
        for (int i = 0; i < Keys.Length; i++)
        {
            var k = Keys[i];
            var cap = new Border { Width = 66, Height = 42, CornerRadius = new CornerRadius(6), Opacity = 0.82, BorderBrush = Brushes.White };
            cap.Child = new TextBlock { Text = k.Glyph, FontFamily = Ui.Icons, FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0x9E, 0, 0, 0)),
                                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(5) };
            var label = new TextBlock { Text = k.Label, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xC9, 0xC9)),
                                        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Width = 66, Margin = new Thickness(0, 4, 0, 0) };
            var key = new StackPanel { Margin = new Thickness(4), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = k.Tip };
            key.Children.Add(cap);
            key.Children.Add(label);
            string id = k.Id;
            key.MouseEnter += (_, _) => Refresh();
            key.MouseLeave += (_, _) => Refresh();
            key.MouseLeftButtonUp += (_, e) => { KeyClicked?.Invoke(id); e.Handled = true; };
            _caps[i] = cap;
            _labels[i] = label;
            _keys[i] = key;
            grid.Children.Add(key);
        }
        stack.Children.Add(grid);
    }

    string _selected = "";
    bool _headphoneMute;

    void Refresh()
    {
        for (int i = 0; i < Keys.Length; i++)
        {
            bool sel = Keys[i].Id == _selected;
            bool lit = Keys[i].Id == "mute" && _headphoneMute;
            _caps[i].Opacity = _keys[i].IsMouseOver || sel || lit ? 1 : 0.82;
            _caps[i].BorderThickness = new Thickness(sel || lit ? 2 : 0);
            _caps[i].BorderBrush = lit ? new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)) : Brushes.White;
            _labels[i].Text = lit ? "Muted" : Keys[i].Label;
            _labels[i].Foreground = lit ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x60)) : new SolidColorBrush(Color.FromRgb(0xC9, 0xC9, 0xC9));
        }
    }

    /// <param name="ring">21 LED colours (index 0 at 6 o'clock), or null when the meter is shown</param>
    public void Render(Color[] ring, double ringOpacity, Meter? meter, Color meterColour, bool micMute, Color[] keyColours,
                       string selectedKey, bool headphoneMute)
    {
        int lit = meter == null ? 0 : (int)Math.Round(Math.Clamp(meter.Fraction, 0, 1) * Protocol.RingLeds);
        for (int i = 0; i < _leds.Length; i++)
        {
            Color c = meter != null ? (i < lit ? meterColour : Color.FromRgb(0x2E, 0x2E, 0x33)) : ring[i];
            if (_leds[i].Fill is not SolidColorBrush sb || sb.Color != c) _leds[i].Fill = new SolidColorBrush(c);
            _leds[i].Opacity = meter != null ? 1 : ringOpacity;
        }

        if (meter != null)
        {
            _meterText.Inlines.Clear();
            if (meter.GlyphBefore != null) _meterText.Inlines.Add(new Run(meter.GlyphBefore + " ") { FontFamily = Ui.Icons, FontWeight = FontWeights.Normal, FontSize = 18 });
            _meterText.Inlines.Add(new Run(meter.Text));
            if (meter.GlyphAfter != null) _meterText.Inlines.Add(new Run(" " + meter.GlyphAfter) { FontFamily = Ui.Icons, FontWeight = FontWeights.Normal, FontSize = 18 });
        }
        _meterText.Visibility = meter != null ? Visibility.Visible : Visibility.Collapsed;
        _micGlyph.Visibility = meter == null ? Visibility.Visible : Visibility.Collapsed;

        _micIcon.Foreground = micMute ? new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)) : new SolidColorBrush(Color.FromRgb(0xD6, 0xD6, 0xD6));
        _micSlash.Visibility = micMute ? Visibility.Visible : Visibility.Collapsed;
        _centre.ToolTip = micMute
            ? "Mic muted. Click to unmute (or press the knob on the dock)."
            : "The knob: turn for volume, press to mute the mic. Click here to mute the mic.";

        for (int i = 0; i < _caps.Length; i++)
            if (_caps[i].Background is not SolidColorBrush cb || cb.Color != keyColours[i]) _caps[i].Background = new SolidColorBrush(keyColours[i]);
        _selected = selectedKey;
        _headphoneMute = headphoneMute;
        Refresh();
    }
}
