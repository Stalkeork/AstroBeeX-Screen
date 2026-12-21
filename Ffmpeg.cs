using System.Diagnostics;
using System.IO;
using System.Text;

namespace AstroBeeXScreen;

/// <summary>Поиск ffmpeg и извлечение кадров из видео (crop + fps).</summary>
public static class Ffmpeg
{
    private static readonly object _findLock = new();
    private static string? _cached;

    public static string? Find(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var c0 = configured.Trim().Trim('"');
            try { if (File.Exists(c0)) return c0; } catch { }
        }
        lock (_findLock) if (_cached != null) return _cached;

        string? found = null;
        var appDir = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(appDir)) found = appDir;

        // полный системный ffmpeg важнее минимального ThemeMix (больше кодеков)
        if (found == null)
        {
            try
            {
                var psi = new ProcessStartInfo("ffmpeg", "-version")
                { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                using var p = Process.Start(psi);
                if (p != null && p.WaitForExit(4000)) found = "ffmpeg";
            }
            catch { }
        }
        if (found == null && File.Exists(@"K:\JLcustom\JungleLeopard\ThemeMix\ffmpeg.exe"))
            found = @"K:\JLcustom\JungleLeopard\ThemeMix\ffmpeg.exe";
        if (found == null && File.Exists(@"C:\Program Files\ffmpeg\bin\ffmpeg.exe"))
            found = @"C:\Program Files\ffmpeg\bin\ffmpeg.exe";

        lock (_findLock) _cached = found;
        return found;
    }

    /// <summary>Размеры кадра источника (px) по выводу ffmpeg -i; кэш на путь.</summary>
    private static readonly Dictionary<string, (int w, int h)> _sizeCache = new();

    public static (int w, int h) ProbeSize(string ffmpeg, string input)
    {
        lock (_sizeCache) if (_sizeCache.TryGetValue(input, out var s)) return s;
        int w = 0, h = 0;
        try
        {
            var psi = new ProcessStartInfo(ffmpeg, $"-i \"{input}\"")
            { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
            using var p = Process.Start(psi);
            string err = p?.StandardError.ReadToEnd() ?? "";
            p?.WaitForExit(15_000);
            var m = System.Text.RegularExpressions.Regex.Match(err, @"(\d{2,5})x(\d{2,5})");
            if (m.Success) { w = int.Parse(m.Groups[1].Value); h = int.Parse(m.Groups[2].Value); }
        }
        catch { }
        lock (_sizeCache) _sizeCache[input] = (w, h);
        return (w, h);
    }

    /// <summary>
    /// Фильтр-цепочка: вырезка области (координаты источника), уменьшение до
    /// maxDim px и чётные размеры (mjpeg требует). maxDim &lt;= 0 — без
    /// уменьшения (первый кадр окна выбора области: его координаты должны
    /// совпадать с координатами источника, иначе кроп уезжает).
    /// Если область выходит за края файла — её пересечение с файлом вырезается
    /// и добирается чёрным до полного размера области (как в превью), а не
    /// сдвигается ffmpeg'ом (иначе картинка уезжает в сторону).
    /// </summary>
    private static string FilterChain(CropRect? crop, int srcW, int srcH, int maxDim = 480)
    {
        var sb = new StringBuilder();
        if (crop != null && crop.Enabled && crop.W > 0 && crop.H > 0)
        {
            int ix = Math.Max(0, crop.X);
            int iy = Math.Max(0, crop.Y);
            int iw = srcW > 0 ? Math.Min(crop.X + crop.W, srcW) - ix : crop.W;
            int ih = srcH > 0 ? Math.Min(crop.Y + crop.H, srcH) - iy : crop.H;
            if (srcW <= 0 || srcH <= 0)
            {
                sb.Append($"crop={crop.W}:{crop.H}:{crop.X}:{crop.Y},");
            }
            else if (iw <= 0 || ih <= 0)
            {
                // область целиком вне файла — чёрный кадр размера области
                sb.Append($"scale={crop.W}:{crop.H},drawbox=0:0:{crop.W}:{crop.H}:color=black:t=fill,");
            }
            else if (ix == crop.X && iy == crop.Y && iw == crop.W && ih == crop.H)
            {
                sb.Append($"crop={crop.W}:{crop.H}:{crop.X}:{crop.Y},");
            }
            else
            {
                sb.Append($"crop={iw}:{ih}:{ix}:{iy},");
                sb.Append($"pad={crop.W}:{crop.H}:{ix - crop.X}:{iy - crop.Y}:black,");
            }
        }
        if (maxDim > 0)
        {
            sb.Append($"scale={maxDim}:{maxDim}:force_original_aspect_ratio=decrease:flags=bicubic,");
            sb.Append("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        }
        else if (sb.Length > 0 && sb.ToString().EndsWith(','))
        {
            sb.Length--; // хвостовая запятая после crop при отсутствии scale
        }
        return sb.ToString();
    }

    /// <summary>Абсолютный потолок темпа извлечения кадров (fps). Экранчик
    /// гарантированно показывает ~30 fps; выше — эксперимент: селектор
    /// Media.FpsCap в окне конвертера (канал ~2 мс на кадр 60 fps держит,
    /// вопрос в прошивке панели). Источники быстрее потолка прореживаются
    /// при извлечении (-r выбрасывает кадры и СОХРАНЯЕТ длительность), а
    /// задержки таймлайна считаются по фактическому темпу — иначе анимация
    /// играла бы быстрее оригинала.</summary>
    public const int MaxFpsHard = 120;

    /// <summary>Приводит заданную частоту кадров к диапазону 1..cap
    /// (абсолютный потолок — MaxFpsHard).</summary>
    public static int ClampFps(int fps, int cap) => Math.Clamp(fps, 1, Math.Clamp(cap, 1, MaxFpsHard));

    /// <summary>Извлекает кадры видео в outDir (f_0000.jpg, f_0001.jpg, ...).
    /// fps &lt;= 0 — без -r, то есть как в оригинале (нативная частота кадров).</summary>
    public static bool Extract(string ffmpeg, string input, string outDir, int fps, CropRect? crop, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(outDir);
            var (sw, sh) = ProbeSize(ffmpeg, input);
            var sb = new StringBuilder();
            sb.Append($"-y -i \"{input}\" ");
            // кадры воспроизведения — в разрешении панельки 320x240:
            // меньше RAM и кодирование; первый кадр для выбора области остаётся 480
            sb.Append($"-vf \"{FilterChain(crop, sw, sh, 320)}\" ");
            if (fps > 0) sb.Append($"-r {Math.Clamp(fps, 1, MaxFpsHard)} ");
            sb.Append($"-q:v 3 \"{Path.Combine(outDir, "f_%04d.jpg")}\"");

            var psi = new ProcessStartInfo(ffmpeg, sb.ToString())
            { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (p == null) { error = "не удалось запустить ffmpeg"; return false; }
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(120_000);
            if (p.ExitCode != 0)
            {
                error = Tail(stderr);
                return false;
            }
            if (!Directory.EnumerateFiles(outDir, "f_*.jpg").Any())
            {
                error = "ffmpeg не вернул кадров: " + Tail(stderr);
                return false;
            }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>Первый кадр видео во временный файл (для выбора области).
    /// Старый временный файл удаляется — иначе при сбое ffmpeg возвращался
    /// кадр ПРЕДЫДУЩЕГО файла («подгрузился другой файл»).</summary>
    public static bool ExtractFirstFrame(string ffmpeg, string input, string outJpg, CropRect? crop)
    {
        try
        {
            if (File.Exists(outJpg)) { try { File.Delete(outJpg); } catch { } }
            var (sw, sh) = ProbeSize(ffmpeg, input);
            // без уменьшения: координаты первого кадра = координаты источника
            if (RunFirstFrame(ffmpeg, input, outJpg, FilterChain(crop, sw, sh, 0))) return true;
            // фолбэк: без фильтра (некоторые декодеры не любят цепочку)
            return RunFirstFrame(ffmpeg, input, outJpg, null);
        }
        catch { return false; }
    }

    private static bool RunFirstFrame(string ffmpeg, string input, string outJpg, string? vf)
    {
        var sb = new StringBuilder();
        sb.Append($"-y -i \"{input}\" ");
        if (vf != null) sb.Append($"-vf \"{vf}\" ");
        sb.Append($"-frames:v 1 -q:v 3 \"{outJpg}\"");
        var psi = new ProcessStartInfo(ffmpeg, sb.ToString())
        { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        using var p = Process.Start(psi);
        if (p == null) return false;
        p.StandardError.ReadToEnd();
        p.WaitForExit(60_000);
        try
        {
            return p.ExitCode == 0 && File.Exists(outJpg) && new FileInfo(outJpg).Length > 0;
        }
        catch { return false; }
    }

    private static string Tail(string s)
    {
        try
        {
            var lines = s.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
            return string.Join(" ", lines.TakeLast(3));
        }
        catch { return s; }
    }

    public static bool IsVideo(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".mp4" or ".mkv" or ".webm" or ".avi" or ".mov" or ".wmv" or ".flv" or ".m4v";
    }

    /// <summary>Читает нативную частоту кадров видео из вывода ffmpeg -i.</summary>
    public static double ProbeFps(string ffmpeg, string input)
    {
        try
        {
            var psi = new ProcessStartInfo(ffmpeg, $"-i \"{input}\"")
            { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (p == null) return 0;
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(15_000);
            var m = System.Text.RegularExpressions.Regex.Match(err, @"([\d]+(?:\.[\d]+)?)\s*fps");
            return m.Success ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        }
        catch { return 0; }
    }

    /// <summary>Каталог кэша кадров для файла (ключ — путь+fps+область).</summary>
    public static string CacheDir(string file, int fps, CropRect? crop)
    {
        string key = $"v3|{file}|{fps}|{(crop?.Enabled == true ? $"{crop.X},{crop.Y},{crop.W},{crop.H}" : "")}";
        int hash = 0;
        foreach (var ch in key) hash = (hash * 31) + ch;
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AstroBeeXScreen", "cache", hash.ToString("X8"));
        return dir;
    }

    // ---------- оптимизация в две копии (mediaoptimized) ----------

    /// <summary>Тип источника: 0 = картинка, 1 = gif, 2 = видео.</summary>
    public static int SourceKind(string path)
    {
        var e = Path.GetExtension(path).ToLowerInvariant();
        if (e == ".gif") return 1;
        if (IsVideo(path)) return 2;
        return 0;
    }

    /// <summary>Путь выходного файла: {имя}{суффикс}.mp4. Всё сохраняем в mp4 —
    /// программа одинаково хорошо читает и gif, и картинки, и видео из него.</summary>
    public static string OutPathFor(string input, string outDir, string suffix)
    {
        string name = Path.GetFileNameWithoutExtension(input);
        return Path.Combine(outDir, name + suffix + ".mp4");
    }

    /// <summary>Копия 1: оптимизированная, исходные пропорции, уменьшенное разрешение
    /// и качество. Частота кадров — как в оригинале (без -r). Чётные размеры
    /// обязательны: yuv420p/libx264 падает на нечётной высоте (1134x1080 → 457).</summary>
    public static bool OptimizeFull(string ffmpeg, string input, string outPath, int maxDim = 480, int quality = 90)
    {
        string chain = $"scale={maxDim}:{maxDim}:force_original_aspect_ratio=decrease:flags=lanczos," +
                       "scale=trunc(iw/2)*2:trunc(ih/2)*2";
        return RunOptimize(ffmpeg, input, outPath, chain, quality);
    }

    /// <summary>Копия 2: подогнанная под экран. Если область целиком внутри файла —
    /// её меньшее разрешение растягивается ровно на 320x240 (полный экранчик).
    /// Если область выходит за границы — вписка + чёрные поля.
    /// Частота кадров — как в оригинале.</summary>
    public static bool OptimizeFit(string ffmpeg, string input, string outPath,
        CropRect? area, int srcW, int srcH, int tw = 320, int th = 240, int quality = 90)
    {
        string chain;
        if (area != null && area.W > 0 && area.H > 0)
        {
            // пересечение области с файлом (область может выходить за границы)
            int ix = Math.Max(0, area.X);
            int iy = Math.Max(0, area.Y);
            int iw = Math.Min(area.X + area.W, srcW) - ix;
            int ih = Math.Min(area.Y + area.H, srcH) - iy;
            if (iw <= 0 || ih <= 0)
            {
                // область целиком вне файла — чёрный кадр
                var psi = new ProcessStartInfo(ffmpeg,
                    $"-y -f lavfi -i color=c=black:s={tw}x{th}:d=1 -frames:v 1 \"{outPath}\"")
                { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
                using var p = Process.Start(psi);
                p?.WaitForExit(30_000);
                return File.Exists(outPath) && new FileInfo(outPath).Length > 0;
            }
            bool fullyInside = ix >= 0 && iy >= 0 &&
                area.X + area.W <= srcW && area.Y + area.H <= srcH;
            if (fullyInside)
            {
                // меньшее разрешение сохраняем и растягиваем на весь экранчик
                chain = $"crop={iw}:{ih}:{ix}:{iy},scale={tw}:{th}:flags=lanczos";
            }
            else
            {
                chain = $"crop={iw}:{ih}:{ix}:{iy}," +
                        $"scale={tw}:{th}:force_original_aspect_ratio=decrease:flags=lanczos," +
                        $"pad={tw}:{th}:(ow-iw)/2:(oh-ih)/2";
            }
        }
        else
        {
            chain = $"scale={tw}:{th}:force_original_aspect_ratio=decrease:flags=lanczos," +
                    $"pad={tw}:{th}:(ow-iw)/2:(oh-ih)/2";
        }
        return RunOptimize(ffmpeg, input, outPath, chain, quality);
    }

    private static readonly Dictionary<string, bool> _x264Cache = new();

    /// <summary>Есть ли в этой сборке ffmpeg кодек libx264 (кэш на путь).</summary>
    private static bool HasX264(string ffmpeg)
    {
        lock (_x264Cache) if (_x264Cache.TryGetValue(ffmpeg, out var v)) return v;
        bool has = false;
        try
        {
            var psi = new ProcessStartInfo(ffmpeg, "-hide_banner -encoders")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            using var p = Process.Start(psi);
            string s = (p?.StandardOutput.ReadToEnd() ?? "") + (p?.StandardError.ReadToEnd() ?? "");
            p?.WaitForExit(10_000);
            has = s.Contains("libx264");
        }
        catch { }
        lock (_x264Cache) _x264Cache[ffmpeg] = has;
        return has;
    }

    private static bool RunOptimize(string ffmpeg, string input, string outPath, string chain, int quality = 90)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outPath) ?? ".");
            quality = Math.Clamp(quality, 50, 100);
            var sb = new StringBuilder();
            sb.Append($"-y -i \"{input}\" ");
            sb.Append($"-vf \"{chain}\" ");
            // всё выводим в mp4; в минимальных сборках ffmpeg нет libx264 — фолбэк mpeg4.
            // качество 50..100 → crf 40..18 (x264) или q:v 31..3 (mpeg4, ниже — лучше)
            if (HasX264(ffmpeg))
            {
                int crf = Math.Clamp(40 - quality * 22 / 100, 18, 40);
                sb.Append($"-c:v libx264 -crf {crf} -preset veryfast -an -pix_fmt yuv420p ");
            }
            else
            {
                int qv = Math.Clamp(31 - (quality - 50) * 28 / 50, 2, 31);
                sb.Append($"-c:v mpeg4 -q:v {qv} -an ");
            }
            sb.Append($"\"{outPath}\"");

            var psi = new ProcessStartInfo(ffmpeg, sb.ToString())
            { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (p == null) return false;
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(300_000);
            bool ok = p.ExitCode == 0 && File.Exists(outPath);
            if (!ok) Log.Info($"Optimize: {Path.GetFileName(outPath)} — ошибка ffmpeg: {Tail(stderr)}");
            return ok;
        }
        catch { return false; }
    }
}