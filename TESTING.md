# Windows test checklist (v0.1.0)

Built on Linux, never run on Windows yet. Close NGENUITY first (it isn't installed on the test PC).
Run `D:\hyperx-handoff\windows-app\HyperXAlpha2Dock.exe` (SmartScreen: More info → Run anyway).

| # | Check | Expected |
|---|---|---|
| 1 | Start it | Tray ring icon in red (overflow ^ area at first); window opens above the tray |
| 2 | Ring | Dock ring turns red within a second and stays red (no rainbow flicker) |
| 3 | Header | "Headset on · battery NN%" (or "Headset off…" with the headset off) |
| 4 | Turn the dock's knob | Volume slider and the drawn ring meter follow within ~2 s |
| 5 | Volume slider | Dock volume changes; the knob's own LED level matches |
| 6 | Knob centre click | Mic mutes (red mic in the drawing, dock mutes too); click again to unmute |
| 7 | Mic volume / Game-Chat / Mic monitoring keys | Each opens its control; changes reach the dock (hear it) |
| 8 | Mute key | Headphones mute; label says "Muted"; again to unmute |
| 9 | Play / Pause key | Media in a browser/player pauses and resumes |
| 10 | EQ key | Shows "Preset N of 3"; nothing is changed |
| 11 | Lighting tab | Presets, hex, "any colour", Off, Rainbow, ring brightness all show on the dock |
| 12 | Buttons | Off, dock's own colours, a colour, brightness reach the six keys |
| 13 | Middle-click tray icon | Ring off / back on |
| 14 | Unplug the dock, wait, replug | "Base station not connected", then reconnects and the ring returns |
| 15 | Sleep and wake the PC | Ring colour returns after wake |
| 16 | Right-click → Start with Windows, sign out/in | Starts in the tray (no window) |
| 17 | Right-click → Quit | Icon goes; the dock's ring returns to its rainbow after ~1-2 s |
| 18 | Launch twice | Second launch just opens the first one's window |

Anything odd: `%APPDATA%\HyperX Alpha 2 Dock\error.log`, plus a phone photo or a window-only screenshot.
