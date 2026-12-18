[Русский](README.md) · **English**

# ![ScreenFormat](docs/banner.png)

[![Windows 10 and 11 x64 · .NET 8 · 0.1.0-beta.1 · MIT](docs/badges.svg)](LICENSE)

Select a region and compare PNG, JPG, WebP and BMP file sizes before saving. Use the same toolbar to annotate the screenshot, copy text with OCR or record an MP4.

[![Download for Windows x64](docs/download-en.svg)](https://github.com/QWEBBBBNOKN/ScreenFormat/releases/download/v0.1.0-beta.1/ScreenFormat-0.1.0-beta.1-win-x64-minimal.zip)

**Windows x64 · Russian interface · Unsigned beta build**

## Quick start

1. Download the ZIP above and extract it. The standalone build includes .NET.
2. Run `ScreenFormat.exe`. Right-click the icon in the Windows notification area to open settings.
3. Press **Ctrl + Alt + S**, drag to select a region and choose a format. ScreenFormat remembers your last choice.

Requires 64-bit Windows 10 version 2004 (build 19041) or later. Only one instance can run at a time. Before updating, choose **Выход** (Exit) from the tray menu.

## Screenshots and annotations

In this example, a 1000 × 480 selection takes 52 KB as a PNG and 8 KB as a WebP. Results vary with the contents of the image.

<img src="docs/panel.png" width="432" alt="ScreenFormat toolbar with estimated file sizes and audio sources">

| Action | Shortcut |
| --- | --- |
| Select a region | Ctrl + Alt + S |
| Cancel selection | Esc or right-click |
| Arrow, rectangle, text, pixelation | A, R, T, B |
| Undo annotation | Ctrl + Z |
| Save as PNG, JPG, WebP or BMP | 1, 2, 3 or 4 |
| Save in the last format | Enter |
| Copy the image | Ctrl + C |
| Pin above other windows | P |
| Copy recognized text | O |

Drag a pinned image to move it. Scroll to adjust opacity or double-click to close. OCR uses the language components installed in Windows.

## Recording

| Action | Shortcut or tray command |
| --- | --- |
| Record a region | Ctrl + Alt + R, then drag and release |
| Record from the screenshot editor | V or **Записать видео** |
| Record a full monitor | **Записать весь экран** |
| Pause or resume | Ctrl + Alt + P |
| Stop and save | Ctrl + Alt + R |

Choose **Звук ПК** (system audio) and **Микрофон** (microphone) on the toolbar or in the tray before starting. Only system audio is on by default. Both sources use the default Windows devices and mix into one stereo AAC track at 48 kHz. Clear both boxes for silent video. Your choices persist between sessions.

The tray icon is red while recording and orange while paused. Hover for elapsed time. Pausing keeps the devices open and excludes new frames and audio from the file. You can stop while paused. If a shortcut is unavailable, use the tray menu.

**Hide sensitive information before recording.** Video captures the live screen. Screenshot annotations and pixelation do not appear in the recording.

## Files and settings

- Screenshots and recordings are stored locally under `Pictures\Screenshots`. Choose **Папка сохранения…** in the tray to change the folder.
- Settings and errors are stored in `%APPDATA%\ScreenFormat` as `settings.json` and `error.log`. Check logs for private paths before sharing them.
- ScreenFormat handles Win + Shift + S and PrtScn by default. You can restore either Windows shortcut from the tray.
- When you copy an image, a popup offers to save it. Disable **Окно формата для картинок из буфера** to turn this off. The popup may intercept 1–4 and Esc while waiting for a choice.
- If you enabled **Запускать вместе с Windows** (start with Windows), turn it off before removing the app.

## Beta limitations

Selections stay within one monitor. Video requires at least 64 × 64 pixels. Odd dimensions round down to even numbers. Output is H.264 in MP4 with a target of 30 fps. ScreenFormat screenshot capture is unavailable during recording.

## Source and build

The [source tree](src/) groups app and tray logic in `App`, image processing and OCR in `Capture`, video and audio in `Recording`, WPF windows in `UI`, and Windows integration in `Interop`.

Use Windows x64 with the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Run the following commands from the repository root in PowerShell.

| Command | Result |
| --- | --- |
| `dotnet run -c Release` | Run from source |
| `.\build.bat` | Compact executable requiring .NET 8 Desktop Runtime x64 |
| `.\build.bat standalone` | Standalone executable in `dist` |
| `.\package.ps1` | Standalone ZIP and SHA-256 checksum in `artifacts` |

ScreenFormat uses C#, WPF, Windows Media Foundation, [SkiaSharp](https://github.com/mono/SkiaSharp) for WebP and [NAudio](https://github.com/naudio/NAudio) for sound. ScreenFormat is released under the [MIT license](LICENSE). See [third-party notices](licenses/).

[Changelog (RU)](CHANGELOG.md) · [Release checks (RU)](docs/release.md)
