# AstroBeeX Screen

[Русский](README.md) | English

**A lightweight alternative to JungleLeopard** — puts images, GIFs/videos and
live **CPU / GPU / RAM / VRAM** metrics on the cooler's display
(Jungle Leopard Astroshel V2G, USB `VID_264A&PID_233D`, 240×320 panel).

The app renders frames natively in the panel proportions and compensates the
device rotation, so the picture is never squashed.

![Main window (EN)](docs/screenshot_en.png)
![About window](docs/screenshot_about.png)

## Features

- **Monitor mode** — CPU / GPU / RAM / VRAM gauges with several styles
  (text, bar, ring, segments, badge, thermometer…), per-element colour,
  fill intensity, brightness and size, a 4×3 grid layout or free
  drag-and-drop; elements combine freely (several gauges of one metric,
  including textless ones).
- **Images / GIF mode** — slideshow from a folder (png/jpg/gif/bmp + video);
  GIFs and videos play frame-by-frame, shuffle and rotation interval
  supported.
- **Fixed media mode** — a single file that never rotates.
- **Overlay mode** — metrics drawn on top of the current media background,
  like the original software.
- **Built-in media converter** («Область и конвертация медиа»): crop an area
  to tile the media across the whole screen, convert video to frames via
  ffmpeg, produce optimized `full`/`fit` copies.
- **Presets** — save/restore mode, monitoring elements and media settings.
- **RU / EN interface** — language selector in the left column, stored in
  `config.json`.
- Cyberpunk settings UI with animated neon frames.

![Media converter](docs/screenshot_crop_en.png)

## Install

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Run `AstroBeeXScreen.exe` (or `Запуск.bat`).
3. The port is detected automatically — the cooler is already plugged into
   the motherboard USB header inside the case.
   Close the original JungleLeopard first: both apps cannot hold the COM
   port at the same time.

On first launch the built-in example — `mediaoptimized\example.fit.mp4` —
plays on the display. Replace it with your own media: «Fixed media» mode
(a single file) or «Images / GIF» (a folder).

Optional: [ffmpeg](https://ffmpeg.org) on PATH (or set `Media.FfmpegPath`
in the config) for video extraction and the built-in converter.

Settings live in `config.json` next to the executable; logs in
`astrobeexscreen.log` (logging can be disabled with the checkbox in the UI).

## Build from source

```powershell
dotnet publish -c Release -o publish
```

Requires the .NET 8 SDK. The release already ships the `mediaoptimized`
folder with the example inside; it is not part of the repository — put your
own images/GIFs/videos there and enable «Медиа из mediaoptimized».

## Author

- **Stalkeork** — <https://github.com/Stalkeork>
- Co-developed with **qwen4 35b a3b** — local model,
  <https://huggingface.co/Qwen/Qwen4-35B-A3B>