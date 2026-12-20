# HyperX Cloud Alpha 2 Dock for Windows (unofficial)

> **ONLY for the HyperX Cloud Alpha 2 Wireless base station (USB `03F0:08BE`).** Other HyperX headsets, docks and
> keyboards speak other protocols; this app looks for that exact device and does nothing without it.
>
> **Not affiliated with, endorsed by or supported by HyperX or HP.** "HyperX" and "NGENUITY" are their trademarks.
> Use at your own risk.
>
> **The exe is unsigned**, so Windows SmartScreen will warn the first time ("Windows protected your PC"):
> click *More info*, then *Run anyway*. Build it yourself from this source if you prefer.

> [!IMPORTANT]
> **This replaces NGENUITY. It is not meant to run alongside it.** Uninstall NGENUITY first (Settings > Apps), and the
> HyperX Audio Engine too unless you want its spatial sound. If NGENUITY runs anyway, this app pauses its lighting so
> the two don't fight over the ring.
>
> It is deliberately small: the base station's core controls in one tray icon. One exe, no installer, no account, no
> network access, no background service, no driver. Remove it by unticking *Start with Windows*, quitting it and
> deleting the exe (and
> `%APPDATA%\HyperX Alpha 2 Dock` if you want the settings gone).
>
> **Not included:** spatial / surround sound (Windows Sonic, Dolby Atmos or DTS Sound Unbound do that), EQ editing,
> mic effects such as noise reduction, key remapping and macros, firmware updates, and other HyperX devices.

A small tray app that does the base station's lighting and dock controls without NGENUITY. It is the Windows twin of
the Omarchy (Linux) bar plugin [omarchy-hyperx-alpha2-dock](https://github.com/takatakatakatak/omarchy-hyperx-alpha2-dock),
and uses the same reverse-engineered protocol ([PROTOCOL.md](https://github.com/takatakatakatak/omarchy-hyperx-alpha2-dock/blob/main/PROTOCOL.md)).

| Dock | Lighting |
|---|---|
| ![Dock tab: a drawing of the base station with its live ring and key colours, and the volume slider](docs/dock.png) | ![Lighting tab: ring colour, button colours and brightness](docs/lighting.png) |

**[Download the latest release](https://github.com/takatakatakatak/hyperx-alpha2-dock-windows/releases/latest)** (one exe, nothing to install).

## What it does

- **Tray icon**: a small ring in the current ring colour. Left-click opens the window; middle-click switches the ring
  lights off/on; right-click: ring lights on/off, start with Windows, quit.

  ![Tray menu: ring lights on, start with Windows, quit](docs/tray-menu.png)

- **Dock tab**: a drawing of the base station with the live ring and key colours. Hover a key to see what the real key
  does; click it to get its control underneath:
  - knob centre: mic mute (red when muted)
  - Volume (always shown), Mic volume, Game / Chat balance (with Centre), Mic monitoring on/off and level
  - Mute: headphone mute; Play / Pause: sends the media play/pause key
  - EQ: shows the dock's preset (1-3). The app never changes the EQ.
  - Levels are 0-20 on the dock and shown as percentages; the drawn ring fills like the real knob while a level changes.
  - Changes made on the dock itself (knob, keys) show up live.
- **Lighting tab**: ring colour (presets, Windows accent, any colour, hex), Off, or Rainbow (hands the ring back to
  the dock's own rainbow); button colours (one colour, Off, or the dock's own six colours) with brightness; ring brightness.
- Reconnects by itself after unplugging, errors and sleep. No admin rights and no driver needed.
  With the headset off it shows the settings stored on the dock (changes apply when the headset reconnects);
  without the base station it says so and waits for it.

  | Headset off | Base station unplugged |
  |---|---|
  | ![Headset off: the dock's stored settings are shown](docs/headset-off.png) | ![Base station not connected](docs/not-connected.png) |

- If NGENUITY is running, lighting pauses (both would stream the ring) and resumes when NGENUITY closes.

Settings live in `%APPDATA%\HyperX Alpha 2 Dock\settings.json`; problems are logged to `error.log` in the same folder.
"Start with Windows" is a per-user entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

On first start the ring is set to red and the button colours are left exactly as the dock has them until you pick some.

## How it works

The ring has no "set colour" command: NGENUITY streams per-LED frames, and the dock falls back to its rainbow about 1-2 s
after frames stop. So the app re-sends the ring frame every 0.4 s while it runs; quitting it hands the ring back to the
dock's rainbow. Button colours and the audio settings are stored on the dock and are sent once per change.
Audio settings are changed the way NGENUITY does it: read the 12-byte block (`60 02`), change one value, write it back
(`60 01`), read it again to confirm. System and firmware commands (`10`-`15`, `f0`+) are blocked in code; `10 02`
reboots the dock.

## Build

.NET 10 SDK, on Windows or Linux:

```
cd src/HyperXAlpha2Dock
dotnet publish -c Release -o ../../publish
```

The result is one self-contained `publish/HyperXAlpha2Dock.exe` (Windows 10/11 x64, about 66 MB because it carries
.NET and WPF inside). HID access is plain Win32 (`hid.dll`, SetupAPI); there are no third-party packages.

## License

MIT. See [LICENSE](LICENSE).
