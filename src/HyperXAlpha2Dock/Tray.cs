using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using HyperXAlpha2Dock.Dock;

namespace HyperXAlpha2Dock;

/// <summary>The notification-area icon: a small ring in the current ring colour, and its right-click menu.</summary>
internal sealed class Tray : IDisposable
{
    readonly NotifyIcon _icon;
    readonly ContextMenuStrip _menu;
    readonly ToolStripMenuItem _status;
    readonly ToolStripMenuItem _lights;
    readonly ToolStripMenuItem _autostart;
    IntPtr _hIcon;
    string _iconKey = "";

    public event Action? LeftClick;
    public event Action? MiddleClick;
    public event Action? ToggleLights;
    public event Action? Quit;

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    public Tray()
    {
        _menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkColours()), ShowImageMargin = false, ShowCheckMargin = true };
        _menu.BackColor = Color.FromArgb(0x24, 0x24, 0x29);
        _menu.ForeColor = Color.FromArgb(0xE6, 0xE6, 0xE8);

        _status = new ToolStripMenuItem("HyperX Cloud Alpha 2 Dock") { Enabled = false };
        var open = new ToolStripMenuItem("Open") { Font = new Font(_menu.Font, System.Drawing.FontStyle.Bold) };
        open.Click += (_, _) => LeftClick?.Invoke();
        _lights = new ToolStripMenuItem("Ring lights on");
        _lights.Click += (_, _) => ToggleLights?.Invoke();
        _autostart = new ToolStripMenuItem("Start with Windows");
        _autostart.Click += (_, _) =>
        {
            try
            {
                Autostart.Set(!Autostart.IsEnabled());
            }
            catch (Exception e)
            {
                MessageBox.Show("Could not change the startup entry: " + e.Message, "HyperX Cloud Alpha 2 Dock");
            }
        };
        var quit = new ToolStripMenuItem("Quit");
        quit.Click += (_, _) => Quit?.Invoke();

        _menu.Items.AddRange(new ToolStripItem[]
        {
            _status, new ToolStripSeparator(), open, _lights, new ToolStripSeparator(), _autostart, new ToolStripSeparator(), quit,
        });
        _menu.Opening += (_, _) => _autostart.Checked = Autostart.IsEnabled();

        _icon = new NotifyIcon { ContextMenuStrip = _menu, Text = "HyperX Cloud Alpha 2 Dock" };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) LeftClick?.Invoke();
            else if (e.Button == MouseButtons.Middle) MiddleClick?.Invoke();
        };
        SetIcon("none", false);
        _icon.Visible = true;
    }

    /// <param name="colour">rrggbb | off | rainbow</param>
    public void Update(string colour, bool dockFound, string tooltip, string status, bool lightsOn)
    {
        SetIcon(colour, dockFound);
        _icon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        _status.Text = status;
        _lights.Checked = lightsOn;
    }

    public void ShowBalloon(string text)
    {
        _icon.ShowBalloonTip(4000, "HyperX Cloud Alpha 2 Dock", text, ToolTipIcon.Warning);
    }

    void SetIcon(string colour, bool dockFound)
    {
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        string key = $"{colour}|{dockFound}|{size}";
        if (key == _iconKey) return;
        _iconKey = key;

        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float w = Math.Max(2f, size * 0.24f);
            var rect = new RectangleF(w / 2 + 0.5f, w / 2 + 0.5f, size - w - 1f, size - w - 1f);
            if (dockFound && colour == "rainbow")
            {
                for (int i = 0; i < Protocol.RingLeds; i++)
                {
                    using var pen = new Pen(Hsv(i / (double)Protocol.RingLeds), w);
                    g.DrawArc(pen, rect, 90f + i * 360f / Protocol.RingLeds, 360f / Protocol.RingLeds + 1f);
                }
            }
            else
            {
                Color c = dockFound && Protocol.IsHex(colour)
                    ? FromHex(colour)
                    : Color.FromArgb(dockFound ? 150 : 90, 0xA0, 0xA0, 0xA0);
                using var pen = new Pen(c, w);
                g.DrawEllipse(pen, rect);
            }
        }
        IntPtr h = bmp.GetHicon();
        var old = _hIcon;
        _icon.Icon = Icon.FromHandle(h);
        _hIcon = h;
        if (old != IntPtr.Zero) DestroyIcon(old);
    }

    static Color FromHex(string hex)
    {
        var (r, g, b) = Protocol.ParseHex(hex);
        return Color.FromArgb(r, g, b);
    }

    static Color Hsv(double h)
    {
        double r = Math.Clamp(Math.Abs(h * 6 - 3) - 1, 0, 1);
        double g = Math.Clamp(2 - Math.Abs(h * 6 - 2), 0, 1);
        double b = Math.Clamp(2 - Math.Abs(h * 6 - 4), 0, 1);
        return Color.FromArgb((int)(r * 255), (int)(g * 255), (int)(b * 255));
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
    }

    sealed class DarkColours : ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(0x24, 0x24, 0x29);
        static readonly Color Hover = Color.FromArgb(0x38, 0x38, 0x40);
        static readonly Color Line = Color.FromArgb(0x3A, 0x3A, 0x42);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Hover;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
    }
}
