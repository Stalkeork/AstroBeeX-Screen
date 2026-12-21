# AstroBeeX Screen

**A lightweight alternative to JungleLeopard** — puts images, GIFs/videos and live
**CPU / GPU / RAM / VRAM** metrics on the cooler's display
(Jungle Leopard Astroshel V2G, USB `VID_264A&PID_233D`, 240×320 panel).

The app renders frames natively in the panel proportions and compensates the
device rotation, so the picture is never squashed.

![Main window (RU)](docs/screenshot_ru.png)
![Main window (EN)](docs/screenshot_en.png)

## Features

- **Monitor mode** — CPU / GPU / RAM / VRAM gauges with several styles
  (text, bar, ring, segments, badge, thermometer…), per-element colour,
  temperature, position on a 4×3 grid or free drag-and-drop, combinable
  elements (several gauges of one metric, including textless ones).
- **Images / GIF mode** — slideshow from a folder (png/jpg/gif/bmp + video);
  GIFs and videos play frame-by-frame, shuffle and rotation interval supported.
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

![About window](docs/screenshot_about.png)
![Media converter (EN)](docs/screenshot_crop_en.png)

## Install

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Run `AstroBeeXScreen.exe` (or `Запуск.bat`).
3. Plug the cooler in over USB — the port is detected automatically.
   Close the original JungleLeopard first: both apps cannot hold the COM port
   at the same time.

Optional: [ffmpeg](https://ffmpeg.org) on PATH (or set `Media.FfmpegPath`)
for video extraction and the built-in converter.

Settings live in `config.json` next to the executable; logs in
`astrobeexscreen.log`.

## Build from source

```powershell
dotnet publish -c Release -o publish
```

Requires the .NET 8 SDK. The media folder (`publish/mediaoptimized`) is not
part of the repository — put your own images/GIFs/videos there and press
«Медиа из mediaoptimized» / «Use mediaoptimized folder».

## Author

- **Stalkeork** — <https://github.com/Stalkeork>
- Co-developed with **qwen4 35b a3b** — local model,
  <https://huggingface.co/Qwen/Qwen4-35B-A3B>

## По-русски

Лёгкая программа для вывода картинок, GIF/видео и метрик CPU/GPU/RAM/VRAM на
экранчик кулера Jungle Leopard Astroshel V2G (USB). Альтернатива оригинальной
JungleLeopard: свой конвертер медиа, пресеты, переключатель языка RU/EN и
киберпанк-интерфейс настроек. Настройки — в `config.json` рядом с программой.