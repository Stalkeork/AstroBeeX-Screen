using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AstroBeeXScreen;

public class MediaFrame
{
    /// <summary>Кадр в сжатом виде. В памяти хранятся только байты
    /// (~20-40 КБ на кадр вместо ~300-700 КБ у декодированного битмапа),
    /// декодированный битмап — лениво и только у текущего кадра (Release).</summary>
    public byte[] Jpeg = Array.Empty<byte>();
    public TimeSpan Delay = TimeSpan.FromSeconds(5);
    public string Source = "";

    private BitmapSource? _dec;
    public BitmapSource Bitmap => _dec ??= Decode();
    public void Release() => _dec = null;

    private BitmapSource Decode()
    {
        using var ms = new MemoryStream(Jpeg);
        var dec = new JpegBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var src = dec.Frames[0];
        src.Freeze();
        return src;
    }
}

/// <summary>
/// Загрузка медиа: папка (картинки, GIF, видео) или один файл.
///
/// Защита от утечек памяти:
///  - ленивая загрузка: в памяти держатся кадры только текущих элементов (LRU, максимум MaxCachedItems);
///  - каждый кадр ужимается до MaxDim px (экран 320x240 — больше не нужно);
///  - видео раскладывается на кадры через ffmpeg (кэш в LocalAppData) уже в уменьшенном виде;
///  - на один элемент — не более MaxFramesPerItem кадров.
/// </summary>
public sealed class MediaSource
{
    private static readonly string[] Extensions =
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".mp4", ".mkv", ".webm", ".avi", ".mov", ".wmv", ".m4v" };

    /// <summary>Максимальная сторона кадра. Панель 320x240 — храним ровно её разрешение.</summary>
    public const int MaxDim = 320;
    private const int MaxFramesPerItem = 1500;
    private const int MaxCachedItems = 2;

    private readonly List<string> _items = new();
    private readonly Dictionary<string, List<MediaFrame>> _cache = new();
    private readonly LinkedList<string> _lru = new();
    private int _itemIndex = -1;
    private int _frameIndex;
    private int _generation;
    private AppConfig _cfg = new();

    public Random Rng { get; } = new();

    public string Source => _itemIndex >= 0 && _itemIndex < _items.Count ? _items[_itemIndex] : "";

    /// <summary>Индекс текущего кадра внутри кадров текущего элемента.</summary>
    public int CurrentIndex => _frameIndex;

    public void SetIndex(int index)
    {
        int count = CurrentFrames?.Count ?? 0;
        if (index >= 0 && index < count && index != _frameIndex)
        {
            if (_cache.TryGetValue(Source, out var old) &&
                _frameIndex >= 0 && _frameIndex < old.Count)
                old[_frameIndex].Release(); // декодированный битмап держим только у текущего кадра
            _frameIndex = index;
        }
    }

    public MediaFrame? Current
    {
        get
        {
            var src = Source;
            if (src.Length == 0 || !_cache.TryGetValue(src, out var frames)) return null;
            return _frameIndex >= 0 && _frameIndex < frames.Count ? frames[_frameIndex] : null;
        }
    }

    /// <summary>Текущий источник — анимация (GIF/видео)?</summary>
    public bool IsAnimated => Current != null && IsAnimatedExt(Current.Source);

    public static bool IsAnimatedExt(string file)
    {
        var e = Path.GetExtension(file).ToLowerInvariant();
        return e == ".gif" || Ffmpeg.IsVideo(file);
    }

    // ---------- загрузка ----------

    public void LoadFolder(AppConfig cfg, bool shuffle, Action? onReady = null)
    {
        _cfg = cfg;
        _generation++;
        _items.Clear(); _cache.Clear(); _lru.Clear();
        _itemIndex = -1; _frameIndex = 0;

        var folder = cfg.ResolvePath(cfg.Media.Folder);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) { Log.Info($"Media: папка не найдена: '{folder}'"); onReady?.Invoke(); return; }

        var files = Directory.EnumerateFiles(folder)
            .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .ToList();
        Log.Info($"Media: найдено файлов: {files.Count}");
        if (shuffle) files = files.OrderBy(_ => Rng.Next()).ToList();
        else files.Sort(StringComparer.OrdinalIgnoreCase);

        _items.AddRange(files);
        if (_items.Count == 0) { onReady?.Invoke(); return; }
        LoadItem(0, onReady);
    }

    /// <summary>Несменное медиа: один файл (картинка / GIF / видео).</summary>
    public void LoadFile(AppConfig cfg, Action? onReady = null)
    {
        _cfg = cfg;
        _generation++;
        _items.Clear(); _cache.Clear(); _lru.Clear();
        _itemIndex = -1; _frameIndex = 0;

        var file = cfg.ResolvePath(cfg.Media.StaticFile);
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) { onReady?.Invoke(); return; }
        _items.Add(file);
        LoadItem(0, onReady);
    }

    /// <summary>Готовит элемент к показу. Картинки/GIF декодируются сразу,
    /// видео без кэша — конвертируется ffmpeg'ом в фоне.</summary>
    private void LoadItem(int index, Action? onReady)
    {
        int gen = _generation;
        _itemIndex = index;
        _frameIndex = 0;
        var file = _items[index];

        if (_cache.ContainsKey(file)) { TouchLru(file); onReady?.Invoke(); return; }

        Log.Info($"Media: загрузка элемента {index + 1}/{_items.Count}: {Path.GetFileName(file)}");
        var sync = SynchronizationContext.Current;
        void Ready()
        {
            if (gen != _generation) return; // устаревшая загрузка
            if (sync != null) sync.Post(_ => onReady?.Invoke(), null);
            else onReady?.Invoke();
        }

        try
        {
            if (Ffmpeg.IsVideo(file))
            {
                // VideoFps <= 0 — нативная частота кадров оригинала (1:1)
                int fps = _cfg.Media.VideoFps;
                var ff = Ffmpeg.Find(_cfg.Media.FfmpegPath);
                if (ff != null)
                {
                    // кроп в координатах источника: старые кропы (легаси в
                    // координатах 480-пиксельного первого кадра) мигрируем
                    // до вычисления ключа кэша
                    var (pw, ph) = Ffmpeg.ProbeSize(ff, file);
                    _cfg.UpgradeCropForVideo(file, pw);
                    if (fps <= 0)
                    {
                        double native = Ffmpeg.ProbeFps(ff, file);
                        fps = native > 0 ? (int)Math.Round(native) : 30;
                    }
                }
                // источники быстрее потолка (Media.FpsCap, селектор в окне
                // конвертера) прореживаются при извлечении (длительность
                // сохраняется); задержки кадров ниже считаются по этому же темпу
                fps = Ffmpeg.ClampFps(fps, _cfg.Media.FpsCap);
                var dir = Ffmpeg.CacheDir(file, fps, CropFor(file));
                var cached = Directory.Exists(dir) ? Directory.GetFiles(dir, "f_*.jpg") : Array.Empty<string>();
                if (cached.Length > 0)
                {
                    AddVideoFrames(file, cached, fps);
                    TouchLru(file);
                    Ready();
                    return;
                }
                Task.Run(() =>
                {
                    try
                    {
                        var ffmpeg = Ffmpeg.Find(_cfg.Media.FfmpegPath);
                        if (ffmpeg == null)
                        {
                            Log.Info($"Media: ffmpeg не найден, видео пропущено: {Path.GetFileName(file)}");
                            Ready();
                            return;
                        }
                        Log.Info($"Media: ffmpeg={ffmpeg}, извлечение кадров: {Path.GetFileName(file)}");
                        if (Ffmpeg.Extract(ffmpeg, file, dir, fps, CropFor(file), out var err))
                        {
                            var frames = Directory.GetFiles(dir, "f_*.jpg");
                            if (gen == _generation)
                            {
                                AddVideoFrames(file, frames, fps);
                                TouchLru(file);
                            }
                        }
                        else Log.Info($"Media: ffmpeg-ошибка {Path.GetFileName(file)}: {err}");
                    }
                    catch (Exception ex) { Log.Info($"Media: {ex.Message}"); }
                    Ready();
                });
            }
            else if (file.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                AddGif(file);
                TouchLru(file);
                Ready();
            }
            else
            {
                AddImage(file);
                TouchLru(file);
                Ready();
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Media: {Path.GetFileName(file)} — {ex.Message}");
            Ready();
        }
    }

    private CropRect? CropFor(string file) =>
        _cfg.Media.Crops.TryGetValue(file, out var c) ? c : null;

    // ---------- декодирование ----------

    private void AddVideoFrames(string file, string[] frameFiles, int fps)
    {
        fps = Math.Clamp(fps, 1, 120);
        int ms = 1000 / fps;
        // Автоматический бюджет кадров: длинное видео прореживается ровно
        // настолько, чтобы уложиться в бюджет памяти (Media.FrameBudgetMB,
        // меряется по фактическим размерам jpeg-кадров); короткое берётся
        // целиком, без прореживания. Прореживание с сохранением длительности:
        // задержка кадра умножается на шаг.
        long budgetBytes = (long)Math.Clamp(_cfg.Media.FrameBudgetMB, 16, 512) * 1024L * 1024L;
        long totalBytes = 0;
        foreach (var f in frameFiles)
        {
            try { totalBytes += new FileInfo(f).Length; } catch { }
        }
        int step = totalBytes > budgetBytes ? (int)Math.Ceiling(totalBytes / (double)budgetBytes) : 1;
        if (step > 1) ms *= step;
        Log.Info($"Media: {Path.GetFileName(file)} — кадров {frameFiles.Length}, {totalBytes / 1048576} МБ, бюджет {_cfg.Media.FrameBudgetMB} МБ, шаг {step}");

        var frames = new List<MediaFrame>();
        for (int i = 0; i < frameFiles.Length; i += step)
        {
            try
            {
                // jpg-файлы кэша читаем как есть: декодирование отложено до показа
                frames.Add(new MediaFrame { Jpeg = File.ReadAllBytes(frameFiles[i]), Delay = TimeSpan.FromMilliseconds(ms), Source = file });
            }
            catch { }
        }
        _cache[file] = frames;
        if (_items.Count > 0 && _items[_itemIndex] == file) _frameIndex = 0;
    }

    private void AddGif(string file)
    {
        var delays = ParseGifDelays(file);
        // GDI+ композитит кадры GIF корректнее, чем WPF BitmapDecoder
        // (тот на части файлов отдаёт 1x1-дельта-кадры).
        var decoded = new List<BitmapSource>();
        using (var gdi = new System.Drawing.Bitmap(file))
        {
            int count = gdi.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time);
            for (int i = 0; i < count; i++)
            {
                gdi.SelectActiveFrame(System.Drawing.Imaging.FrameDimension.Time, i);
                using var copy = new System.Drawing.Bitmap(gdi);
                var bs = FromGdi(copy);
                if (bs != null) decoded.Add(bs);
            }
        }

        var frames = new List<MediaFrame>();
        int step = (int)Math.Ceiling(decoded.Count / (double)MaxFramesPerItem);
        for (int i = 0; i < decoded.Count && frames.Count < MaxFramesPerItem; i += step)
        {
            try
            {
                var frame = Downscale(ApplyCrop(decoded[i], file));
                int ms = i < delays.Count && delays[i] > 0 ? delays[i] : 500;
                if (step > 1) ms *= step;
                frames.Add(new MediaFrame { Jpeg = EncodeJpeg(frame), Delay = TimeSpan.FromMilliseconds(ms), Source = file });
            }
            catch { }
        }
        _cache[file] = frames;
        if (_items.Count > 0 && _items[_itemIndex] == file) _frameIndex = 0;
    }

    private static BitmapSource? FromGdi(System.Drawing.Bitmap bmp)
    {
        try
        {
            var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int stride = Math.Abs(data.Stride);
            var buf = new byte[stride * bmp.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            bmp.UnlockBits(data);
            var src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Bgra32, null, buf, stride);
            src.Freeze();
            return src;
        }
        catch { return null; }
    }

    private void AddImage(string file)
    {
        using var fs = File.OpenRead(file);
        var img = new BitmapImage();
        img.BeginInit();
        img.StreamSource = fs;
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        img.EndInit();
        img.Freeze();
        var result = Downscale(ApplyCrop(img, file));
        var frames = new List<MediaFrame> { new() { Jpeg = EncodeJpeg(result), Source = file } };
        _cache[file] = frames;
        if (_items.Count > 0 && _items[_itemIndex] == file) _frameIndex = 0;
    }

    /// <summary>Кодирование кадра в jpeg при загрузке (хранение в сжатом виде).</summary>
    private static byte[] EncodeJpeg(BitmapSource src)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
        encoder.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Уменьшает кадр до MaxDim по большей стороне (панель всего 320x240).</summary>
    private static BitmapSource Downscale(BitmapSource src)
    {
        int pw = src.PixelWidth, ph = src.PixelHeight;
        if (Math.Max(pw, ph) <= MaxDim) return src;
        double s = MaxDim / (double)Math.Max(pw, ph);
        var tb = new TransformedBitmap(src, new ScaleTransform(s, s));
        tb.Freeze();
        return tb;
    }

    /// <summary>Применяет сохранённую область вырезки (координаты источника).</summary>
    private BitmapSource ApplyCrop(BitmapSource src, string file)
    {
        if (!_cfg.Media.Crops.TryGetValue(file, out var crop)) return src;
        if (!crop.Enabled || crop.W <= 0 || crop.H <= 0) return src;
        // пересечение области с файлом; если область целиком внутри — обычная вырезка.
        // если выходит за края — вырезаем пересечение и добираем чёрным до полного
        // размера области (позиция сохраняется, как в превью окна области)
        int ix = Math.Max(0, crop.X);
        int iy = Math.Max(0, crop.Y);
        int iw = Math.Min(crop.X + crop.W, src.PixelWidth) - ix;
        int ih = Math.Min(crop.Y + crop.H, src.PixelHeight) - iy;
        if (iw <= 0 || ih <= 0) return src; // область вне файла — не режем
        if (ix == crop.X && iy == crop.Y && iw == crop.W && ih == crop.H)
        {
            if (iw == src.PixelWidth && ih == src.PixelHeight) return src;
            try
            {
                var cropped = new CroppedBitmap(src, new System.Windows.Int32Rect(ix, iy, iw, ih));
                cropped.Freeze();
                return cropped;
            }
            catch { return src; }
        }
        try
        {
            var piece = new CroppedBitmap(src, new System.Windows.Int32Rect(ix, iy, iw, ih));
            piece.Freeze();
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, crop.W, crop.H));
                dc.DrawImage(piece, new Rect(ix - crop.X, iy - crop.Y, iw, ih));
            }
            var rt = new RenderTargetBitmap(crop.W, crop.H, 96, 96, PixelFormats.Pbgra32);
            rt.Render(dv);
            rt.Freeze();
            return rt;
        }
        catch { return src; }
    }

    // ---------- навигация ----------

    private void TouchLru(string file)
    {
        _lru.Remove(file);
        _lru.AddFirst(file);
        while (_lru.Count > MaxCachedItems && _lru.Last != null)
        {
            var old = _lru.Last.Value;
            _lru.RemoveLast();
            if (old != Source) _cache.Remove(old);
        }
    }

    /// <summary>Шаг внутри текущей анимации (GIF/видео).</summary>
    public void AdvanceAnimated()
    {
        if (!IsAnimated) return;
        if (!_cache.TryGetValue(Source, out var frames) || frames.Count <= 1) return;
        frames[_frameIndex].Release();
        _frameIndex = (_frameIndex + 1) % frames.Count;
    }

    /// <summary>Кадры текущего элемента (для таймлайна).</summary>
    public List<MediaFrame>? CurrentFrames =>
        _cache.TryGetValue(Source, out var f) ? f : null;

    /// <summary>Минимальная задержка кадров текущей анимации, мс — темп тика
    /// для отправки (16 мс при 60 fps). Нет анимации — 30 мс.</summary>
    public int MinFrameDelayMs
    {
        get
        {
            var f = CurrentFrames;
            if (f == null || f.Count == 0) return 30;
            return (int)Math.Round(f.Min(x => Math.Max(x.Delay.TotalMilliseconds, 1)));
        }
    }

    /// <summary>Индекс кадра, который должен показываться в момент tSec от начала
    /// анимации (таймлайн с зацикливанием; кадры дублируются, если источник медленнее
    /// целевого темпа — это даёт плавные 30 fps на устройстве).</summary>
    // префикс-суммы задержек: строимся один раз на список кадров,
    // поиск индекса — бинарный ( FrameIndexAt вызывается на каждый тик 30 fps)
    private List<MediaFrame>? _prefixFor;
    private double[] _prefixSum = Array.Empty<double>();

    public int FrameIndexAt(double tSec)
    {
        var frames = CurrentFrames;
        if (frames == null || frames.Count == 0) return -1;
        if (_prefixFor != frames)
        {
            _prefixFor = frames;
            _prefixSum = new double[frames.Count];
            double acc = 0;
            for (int i = 0; i < frames.Count; i++)
            {
                acc += Math.Max(frames[i].Delay.TotalSeconds, 0.001);
                _prefixSum[i] = acc;
            }
        }
        double total = _prefixSum[^1];
        if (total <= 0) return 0;
        tSec = ((tSec % total) + total) % total;
        int lo = 0, hi = frames.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (tSec < _prefixSum[mid]) hi = mid; else lo = mid + 1;
        }
        return lo;
    }

    /// <summary>Переход к следующему элементу (слайдшоу). Загружает его кадры.</summary>
    public void AdvanceToNext(bool shuffle, Action? onReady = null)
    {
        if (_items.Count == 0) { onReady?.Invoke(); return; }
        int next = shuffle ? Rng.Next(_items.Count) : (_itemIndex + 1) % _items.Count;
        LoadItem(next, onReady);
    }

    // ---------- задержки GIF ----------

    /// <summary>Читает задержки кадров GIF напрямую из файла (Graphic Control Extension).</summary>
    private static List<int> ParseGifDelays(string path)
    {
        var result = new List<int>();
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 14) return result;
            int i = 13;
            if ((bytes[10] & 0x80) != 0)
            {
                int n = (bytes[10] & 0x7F) + 1;
                i += n * 3;
            }

            while (i < bytes.Length)
            {
                byte b = bytes[i];
                if (b == 0x21)
                {
                    byte label = bytes[i + 1];
                    i += 2;
                    if (label == 0xF9)
                    {
                        byte blockSize = bytes[i];
                        if (blockSize >= 4)
                        {
                            int delay = bytes[i + 2] | (bytes[i + 3] << 8);
                            result.Add(delay * 10);
                        }
                        i += blockSize + 1;
                    }
                    else
                    {
                        while (i < bytes.Length)
                        {
                            byte bs = bytes[i];
                            i += bs + 1;
                            if (bs == 0) break;
                        }
                    }
                }
                else if (b == 0x2C)
                {
                    i += 1;
                    byte packed = bytes[i + 8];
                    i += 9;
                    if ((packed & 0x80) != 0)
                    {
                        int n = (packed & 0x7F) + 1;
                        i += n * 3;
                    }
                    i += 1; // LZW minimum code size — пропускаем
                    while (i < bytes.Length)
                    {
                        byte bs = bytes[i];
                        i += bs + 1;
                        if (bs == 0) break;
                    }
                }
                else if (b == 0x3B) break;
                else i++;
            }
        }
        catch { }
        return result;
    }
}