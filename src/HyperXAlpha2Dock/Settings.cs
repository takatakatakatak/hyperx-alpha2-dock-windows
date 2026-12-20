using System;
using System.IO;
using System.Text.Json;
using HyperXAlpha2Dock.Dock;

namespace HyperXAlpha2Dock;

/// <summary>Saved in %APPDATA%\HyperX Alpha 2 Dock\settings.json. Anything malformed falls back to the default.</summary>
internal sealed class Settings
{
    public string Colour { get; set; } = "ff0000";        // rrggbb | off | rainbow
    public string LastColour { get; set; } = "ff0000";    // what "lights on" goes back to
    public string Buttons { get; set; } = "keep";         // rrggbb | off | default | keep (= never sent yet)
    public int Brightness { get; set; } = 255;            // ring, 0-255
    public int ButtonBrightness { get; set; } = 100;      // 0-100 %
    public string CustomColour { get; set; } = "";        // last colour picked in the Windows colour dialog

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HyperX Alpha 2 Dock");
    static string FilePath => Path.Combine(Folder, "settings.json");

    public Lighting ToLighting() => new(Colour, Buttons, Brightness, ButtonBrightness);

    public static Settings Load()
    {
        var s = new Settings();
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath));
                if (loaded != null) s = loaded;
            }
        }
        catch (Exception)
        {
            // unreadable: defaults
        }
        s.Sanitise();
        return s;
    }

    void Sanitise()
    {
        var d = new Settings();
        Colour = Norm(Colour);
        if (!Protocol.IsHex(Colour) && Colour != "off" && Colour != "rainbow") Colour = d.Colour;
        LastColour = Norm(LastColour);
        if (!Protocol.IsHex(LastColour)) LastColour = d.LastColour;
        Buttons = Norm(Buttons);
        if (!Protocol.IsHex(Buttons) && Buttons != "off" && Buttons != "default" && Buttons != "keep") Buttons = d.Buttons;
        Brightness = Math.Clamp(Brightness, 0, 255);
        ButtonBrightness = Math.Clamp(ButtonBrightness, 0, 100);
        CustomColour = Norm(CustomColour);
        if (!Protocol.IsHex(CustomColour)) CustomColour = "";
    }

    static string Norm(string? v) => (v ?? "").Trim().TrimStart('#').ToLowerInvariant();

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception)
        {
            // not fatal: the dock still gets the change
        }
    }
}
