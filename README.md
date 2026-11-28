# Glow

**Ctrl+F for your whole screen.**

Press **Ctrl+Alt+F**, type a word, and every match **glows** on every monitor at once: in any app, a PDF,
the browser, a game launcher, even text inside pictures and videos. **Tab** jumps to the next match,
**Esc** closes and puts you back where you were.

Free and open source (MIT) · Windows 10 and 11 · by [p4rkr](https://p4rkr.online)

## Get it

1. Download **Glow-…-win-x64.zip** from the [latest release](../../releases/latest) and unzip it.
2. Run **Glow.exe**. A note says Glow is running in the tray; that's it.

Nothing to install, no account, no internet needed. It's one file; put it wherever you like (for example
`Documents\Apps\Glow.exe`) before the first run. Glow **starts with Windows** from the first run (tray →
*Start with Windows* to turn that off).

> **"Windows protected your PC"?** New downloads that aren't code-signed yet get that screen. Click
> **More info → Run anyway**. Every line of the code is in this repository if you'd like to check first.

## Using it

- **Ctrl+Alt+F** (or left-click the tray icon) opens a small search pill at the top of the screen you're on.
- **Type** at least two letters: every match glows, and the pill counts them ("12 matches · 3 screens").
- **Tab** or **Enter** steps to the next match and moves the mouse onto it; **Shift+Tab** goes back.
- **Esc**, or clicking anywhere else, closes it.

Matching ignores case and works inside and across words ("dark mo" finds "dark mode"). While the pill is
open Glow keeps reading the screens, so scrolling a page updates the glows.

## How it finds text

Glow takes a screenshot of each monitor into memory and reads it with **Windows' own text recognition**
(OCR), in every recognition language Windows has installed. That's why it works on everything, images
included. Arabic searches fold the way people type them (harakat ignored, أ/إ/آ = ا, ى = ي, ة = ه).

Windows includes text recognition for its display language. If yours is missing, Glow says so and the
tray's **Add a text recognition language…** opens the right Settings page (Time & language → Language →
your language → *Optical character recognition*).

## Privacy

Everything happens on your PC. Glow never connects to the internet. Screenshots and the text read from
them live only in memory while the pill is open and are dropped when it closes; nothing is saved. Glow's
own windows are hidden from screen captures, so it never reads itself. It keeps two small files in
`%APPDATA%\Glow`: `settings.json` and `glow.log` (timings and counts only, never what you typed or what
was on screen; capped at 500 KB).

## Tray menu

**Find on screen** · **On** · **Key** · **Move the mouse to each match** · **Start with Windows** · the
languages it reads · **Add a text recognition language…** · **About** · **Quit**

## Uninstall

Tray → untick **Start with Windows** → **Quit Glow**. Delete `Glow.exe` and, if you like, the
`%APPDATA%\Glow` folder.

## For tinkerers

- `settings.json`: `Enabled`, `Key` (`Ctrl+Alt+F`, `Ctrl+Alt+L`, `Ctrl+Alt+Y`, `Ctrl+Alt+F7` or `Off`),
  `MoveCursor`, `RefreshMs` (500–10000), `MinLength` (1–10), `ShowInCaptures` (only for taking
  screenshots of Glow itself). Edit it, then run `Glow.exe --reload`.
- `Glow.exe --open`, `--quit` and `--reload` talk to the running copy (only your own Windows user can).

## Building

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
cd src\Glow
dotnet build                  # quick debug build
dotnet publish -c Release     # one self-contained Glow.exe in bin\Release\net10.0-windows10.0.19041.0\win-x64\publish
```

C# / WinForms, with the Windows SDK projection for `Windows.Media.Ocr`. The pill and the glow layers are
per-pixel-alpha Win32 windows drawn with GDI+, one click-through layer per monitor sized to its scaling.

Built with help from AI coding tools; designed, tested and released by p4rkr.

## License

[MIT](LICENSE) © 2026 p4rkr
