using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AstroBeeXScreen;

public class GaugeSettings
{
    public bool Enabled { get; set; }
    /// <summary>0=Текст, 1=Шкала, 2=Кольцо</summary>
    public int Style { get; set; } = 2;
    public string Color { get; set; } = "#FF6B35";
    public bool ShowTemp { get; set; } = true;
    /// <summary>Шрифт вывода (Source установленного шрифта Windows);
    /// пусто / «Segoe UI» — системный.</summary>
    public string Font { get; set; } = "";
    /// <summary>Метрика элемента списка Gauges: CPU / GPU / RAM.</summary>
    public string Metric { get; set; } = "";
    /// <summary>Рисовать только форму шкалы, без цифр и подписи.</summary>
    public bool HideText { get; set; }
    /// <summary>Интенсивность (прозрачность) заправки шкалы, 0..100.</summary>
    public int FillOpacity { get; set; } = 100;
    /// <summary>Яркость цвета шкалы, 0..200 (100 — как задан).</summary>
    public int Brightness { get; set; } = 100;
    /// <summary>Размер шкалы, 50..150 (проценты от базового).</summary>
    public int Scale { get; set; } = 100;
    /// <summary>Устарело: 0..3 (углы). Используется только для миграции на сетку.</summary>
    public int Position { get; set; }
    /// <summary>Сеточное позиционирование: столбец 0..3, строка 0..2. -1 = мигрировать из Position.</summary>
    public int GridX { get; set; } = -1;
    public int GridY { get; set; } = -1;
    /// <summary>Свободное позиционирование: центр значка в пикселях панели
    /// (320x240), перетаскивание мышкой. -1 = не задано, мигрировать из
    /// GridX/GridY (центы ячейки 80x80).</summary>
    public int FreeX { get; set; } = -1;
    public int FreeY { get; set; } = -1;

    [JsonIgnore] public int GX => GridX >= 0 ? Math.Clamp(GridX, 0, 3) : Math.Clamp(Position % 4, 0, 3);
    [JsonIgnore] public int GY => GridY >= 0 ? Math.Clamp(GridY, 0, 2) : 0;
    [JsonIgnore] public int PX => FreeX >= 0 ? Math.Clamp(FreeX, 0, 320) : GX * 80 + 40;
    [JsonIgnore] public int PY => FreeY >= 0 ? Math.Clamp(FreeY, 0, 240) : GY * 80 + 40;
}

/// <summary>Область вырезки кадра (для «замостки» медиа на весь экран).</summary>
public class CropRect
{
    public bool Enabled { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    /// <summary>Система координат: 2 = координаты источника (px).
    /// 0/1 = легаси: для видео сохранялись в координатах 480-пиксельного
    /// первого кадра (см. UpgradeCropForVideo).</summary>
    public int Ver { get; set; }
}

public class MediaSettings
{
    public string Folder { get; set; } = "";
    public int IntervalSec { get; set; } = 10;
    public bool Shuffle { get; set; }
    /// <summary>Несменное медиа: путь к файлу (картинка / GIF / видео).
    /// Относительный путь разрешается от папки программы (ResolvePath),
    /// поэтому пример переживает перенос релиза на другой диск.</summary>
    public string StaticFile { get; set; } = "mediaoptimized\\example.fit.mp4";
    /// <summary>Частота кадров при извлечении видео (fps); 0 — как в оригинале.
    /// Значения выше 30 приводятся к 30 (устройство показывает ~30 fps; более
    /// быстрый источник прореживается при извлечении с сохранением длительности).</summary>
    public int VideoFps { get; set; } = 10;
    /// <summary>Потолок частоты кадров при извлечении видео (1..120), селектор
    /// в окне конвертера. Источники быстрее этого значения прореживаются при
    /// извлечении с сохранением длительности. 30 — темп, который экранчик
    /// гарантированно показывает; 60+ — эксперимент: канал (USB CDC, ~2 мс
    /// на кадр) 60 fps держит, вопрос в том, успевает ли прошивка панели.
    /// Смена значения меняет ключ кэша — видео переконвертируется.</summary>
    public int FpsCap { get; set; } = 30;
    /// <summary>Путь к ffmpeg; пусто — автопоиск.</summary>
    public string FfmpegPath { get; set; } = "";
    /// <summary>Качество оптимизированных копий (50..100), слайдер в окне конвертера.</summary>
    public int OptimizeQuality { get; set; } = 90;
    /// <summary>Бюджет памяти на кадры одного видео (МБ), автоматический —
    /// без селектора. Длинные видео прореживаются ровно настолько, чтобы
    /// уложиться в бюджет (замеряется по фактическим размерам jpeg-кадров);
    /// короткие берутся целиком. Прореживание сохраняет длительность.
    /// Короткие видео и 60-fps тесты (до ~8000 кадров) не затрагиваются.</summary>
    public int FrameBudgetMB { get; set; } = 96;
    /// <summary>Области вырезки по полным путям файлов.</summary>
    public Dictionary<string, CropRect> Crops { get; set; } = new();
    /// <summary>Папка оптимизированных копий; пусто — авто:
    /// &lt;папка медиа&gt;\mediaoptimized или AppDir\mediaoptimized.</summary>
    public string OptimizedFolder { get; set; } = "";
}

/// <summary>Сохранённый пресет: снимок настроек (режим, шкалы, медиа-опции).</summary>
public class Preset
{
    public string Name { get; set; } = "";
    public string Data { get; set; } = "";
}

public class AppConfig
{
    public string Mode { get; set; } = "static"; // dashboard | media | static
    public int Brightness { get; set; } = 80;
    /// <summary>0..3 (умножить на 90 — градусы поворота картинки)</summary>
    public int Rotation { get; set; } = 0;
    public int JpegQuality { get; set; } = 90;
    /// <summary>"auto" или имя COM-порта</summary>
    public string ComPort { get; set; } = "auto";
    public bool StartWithWindows { get; set; }
    /// <summary>Совместный режим: метрики поверх медиа-фонa.</summary>
    public bool Overlay { get; set; }
    /// <summary>Язык интерфейса: "ru" или "en".</summary>
    public string Language { get; set; } = "ru";
    /// <summary>Ведение файла astrobeexscreen.log (тумблер в левой колонке).
    /// По умолчанию включено; выключение убирает постоянную запись на диск.</summary>
    public bool Logging { get; set; } = true;
    public GaugeSettings Cpu { get; set; } = new() { Enabled = true, GridX = 0, GridY = 0 };
    public GaugeSettings Gpu { get; set; } = new() { Enabled = true, GridX = 2, GridY = 0, Color = "#35C6FF" };
    public GaugeSettings Ram { get; set; } = new() { Enabled = false, GridX = 1, GridY = 0, Color = "#4ADE80" };
    /// <summary>Элементы монитора (комбинируемые: несколько шкал одной метрики).
    /// Пустой список = легаси-конфиг: мигрируется из Cpu/Gpu/Ram.</summary>
    public List<GaugeSettings> Gauges { get; set; } = new();
    public MediaSettings Media { get; set; } = new();
    public List<Preset> Presets { get; set; } = new();

    [JsonIgnore]
    public string Path => System.IO.Path.Combine(AppDir, "config.json");

    public static string AppDir => AppContext.BaseDirectory;

    public static AppConfig Load()
    {
        try
        {
            var path = System.IO.Path.Combine(AppDir, "config.json");
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, new JsonSerializerOptions
                {
                    Converters = { new JsonStringEnumConverter() },
                    PropertyNameCaseInsensitive = true,
                });
                if (cfg != null) { cfg.MigrateGauges(); return cfg; }
            }
        }
        catch { }
        var def = new AppConfig();
        def.Save();
        return def;
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path, json);
        }
        catch { }
    }

    /// <summary>Миграция легаси-конфигa: если список Gauges пуст, строим его
    /// из фиксированных Cpu/Gpu/Ram (позиции и настройки сохраняются).</summary>
    public void MigrateGauges()
    {
        if (Gauges.Count > 0) return;
        Cpu.Metric = "CPU"; Gpu.Metric = "GPU"; Ram.Metric = "RAM";
        Gauges = new List<GaugeSettings> { Cpu, Gpu, Ram };
    }

    /// <summary>Снимок текущих настроек для пресета.</summary>
    public string Snapshot()
    {
        var copy = new AppConfig
        {
            Mode = Mode,
            Brightness = Brightness,
            Rotation = Rotation,
            JpegQuality = JpegQuality,
            Overlay = Overlay,
            Cpu = Cpu,
            Gpu = Gpu,
            Ram = Ram,
            Gauges = Gauges.ToList(),
        };
        copy.Media = new MediaSettings
        {
            Folder = Media.Folder,
            IntervalSec = Media.IntervalSec,
            Shuffle = Media.Shuffle,
            StaticFile = Media.StaticFile,
            VideoFps = Media.VideoFps,
            FpsCap = Media.FpsCap,
            FrameBudgetMB = Media.FrameBudgetMB,
        };
        return JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Относительный медиа-путь (папка / файл) разрешается от папки
    /// программы, абсолютный — возвращается как есть.</summary>
    public string ResolvePath(string p)
    {
        p = (p ?? "").Trim().Trim('"');
        if (p.Length == 0) return p;
        return System.IO.Path.IsPathRooted(p)
            ? p
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDir, p));
    }

    /// <summary>Папка для оптимизированных копий: всегда внутри папки программы
    /// (AppDir\mediaoptimized), чтобы не вкладываться в саму себя при повторных
    /// конвертациях. Можно переопределить в config.json (Media.OptimizedFolder).</summary>
    public string GetOptimizedDir()
    {
        if (!string.IsNullOrWhiteSpace(Media.OptimizedFolder))
            return Media.OptimizedFolder.Trim().Trim('"');
        return System.IO.Path.Combine(AppDir, "mediaoptimized");
    }

    /// <summary>Миграция кропов видео из системы координат 480-пиксельного
    /// первого кадра (легаси: окно выбора рисовало выделение на уменьшенном
    /// кадре) в координаты источника — в них работают ffmpeg и ApplyCrop.
    /// Один раз на файл: масштабируем на srcW/480 и помечаем Ver=2.
    /// Возвращает true, если кроп был изменён (нужно переконвертировать).</summary>
    public bool UpgradeCropForVideo(string file, int srcW)
    {
        if (!Ffmpeg.IsVideo(file)) return false;
        if (srcW <= 480) return false;
        if (!Media.Crops.TryGetValue(file, out var c) || c.Ver >= 2) return false;
        double s = srcW / 480.0;
        c.X = (int)Math.Round(c.X * s);
        c.Y = (int)Math.Round(c.Y * s);
        c.W = (int)Math.Round(c.W * s);
        c.H = (int)Math.Round(c.H * s);
        c.Ver = 2;
        Save();
        Log.Info($"Crop: мигрирован кроп {System.IO.Path.GetFileName(file)} в координаты источника (x{s:0.###}) → {c.W}×{c.H} + {c.X},{c.Y}");
        return true;
    }

    /// <summary>Применить пресет (настройки, не считая пресетов и COM-порта).</summary>
    public bool ApplySnapshot(string json)
    {
        try
        {
            var s = JsonSerializer.Deserialize<AppConfig>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (s == null) return false;
            Mode = s.Mode;
            Brightness = s.Brightness;
            Rotation = s.Rotation;
            JpegQuality = s.JpegQuality;
            Overlay = s.Overlay;
            Cpu = s.Cpu;
            Gpu = s.Gpu;
            Ram = s.Ram;
            if (s.Gauges.Count > 0) Gauges = s.Gauges.ToList();
            Media.Folder = s.Media.Folder;
            Media.IntervalSec = s.Media.IntervalSec;
            Media.Shuffle = s.Media.Shuffle;
            Media.StaticFile = s.Media.StaticFile;
            Media.VideoFps = s.Media.VideoFps;
            Media.FpsCap = Math.Clamp(s.Media.FpsCap, 1, 120);
            Media.FrameBudgetMB = s.Media.FrameBudgetMB > 0 ? s.Media.FrameBudgetMB : 96;
            return true;
        }
        catch { return false; }
    }
}