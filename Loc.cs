using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AstroBeeXScreen;

/// <summary>
/// Локализация RU/EN. Стратегия: словарь строк + обход визуального дерева
/// (статические надписи XAML заменяются на лету), а динамические строки
/// переводятся через <see cref="T"/> в местах присвоения.
/// </summary>
public static class Loc
{
    /// <summary>Текущий язык: "ru" или "en".</summary>
    public static string Lang = "ru";

    /// <summary>Срабатывает после смены языка (трей и т.п.).</summary>
    public static event Action? Changed;

    public static bool IsEn => Lang == "en";

    private static readonly Dictionary<string, string> RuToEn = new()
    {
        // --- главное окно ---
        ["AstroBeeX Screen — экран кулера"] = "AstroBeeX Screen — cooler screen",
        ["Яркость"] = "Brightness",
        ["Поворот"] = "Rotation",
        ["Качество"] = "Quality",
        ["COM-порт"] = "COM port",
        ["Найти"] = "Find",
        ["Авто"] = "Auto",
        ["Монитор CPU/GPU"] = "CPU/GPU monitor",
        ["Картинки / GIF"] = "Images / GIF",
        ["Фиксированное медиа"] = "Fixed media",
        ["Мониторинг — элементы и раскладка"] = "Monitoring — elements and layout",
        ["Добавить элемент"] = "Add element",
        ["Сбросить позицию"] = "Reset positions",
        ["Элементы комбинируются: несколько шкал одной метрики, в т.ч. «без текста». Значки двигаются мышкой, в том числе частично за краем панели; позиции сохраняются в пресет."] =
            "Elements combine freely: several gauges of one metric, including textless ones. Drag the icons with the mouse, even partly past the panel edge; positions are stored in presets.",
        ["Медиа"] = "Media",
        ["Папка для смены (слайдшоу / GIF / видео)"] = "Slideshow folder (images / GIF / video)",
        ["Обзор…"] = "Browse…",
        ["Фиксированное медиа (один файл, не сменяется)"] = "Fixed media (single file, never rotated)",
        ["Смена кадра каждые"] = "Rotate every",
        ["5 сек"] = "5 s",
        ["10 сек"] = "10 s",
        ["30 сек"] = "30 s",
        ["60 сек"] = "60 s",
        ["300 сек"] = "300 s",
        ["В случайном порядке"] = "Shuffle",
        ["Метрики поверх медиа (совместный режим)"] = "Metrics over media (overlay mode)",
        ["Область и конвертация…"] = "Crop area & convert…",
        ["Медиа из mediaoptimized"] = "Use mediaoptimized folder",
        ["Выделение области — чтобы замостить медиа на весь экран; видео конвертируется в кадры через ffmpeg."] =
            "Select an area to tile the media across the whole screen; video is converted to frames via ffmpeg.",
        ["Мало фпс? Используй встроенный конвертор"] = "Low fps? Use the built-in converter",
        ["Пресеты"] = "Presets",
        ["Удалить"] = "Delete",
        ["Обновить"] = "Update",
        ["Загрузить"] = "Load",
        ["Сохранить"] = "Save",
        ["Пресет сохраняет режим, элементы мониторинга и медиа-настройки (без COM-порта)."] =
            "A preset stores the mode, the monitoring elements and the media settings (without the COM port).",
        ["Запускать вместе с Windows (в трей)"] = "Start with Windows (to tray)",
        ["Информация"] = "Information",
        ["Логирование"] = "Logging",
        ["Запись служебного лога astrobeexscreen.log"] = "Writes the diagnostic log astrobeexscreen.log",
        ["Свернуть в трей"] = "Minimize to tray",
        ["Выход"] = "Exit",
        // --- карточки элементов мониторинга ---
        ["Показ."] = "Show",
        ["без текста"] = "no text",
        ["Рисовать только форму шкалы, без цифр и подписи"] = "Draw only the gauge shape, without digits or captions",
        ["Удалить элемент"] = "Remove element",
        ["Температура"] = "Temperature",
        ["интенс."] = "fill",
        ["яркость"] = "bright",
        ["размер"] = "scale",
        ["Интенсивность заправки шкалы (прозрачность)"] = "Gauge fill intensity (opacity)",
        ["Яркость цвета шкалы"] = "Gauge color brightness",
        ["Размер шкалы, % от базового"] = "Gauge size, % of the base",
        ["МБ"] = "MB",
        // --- стили шкал ---
        ["Текст"] = "Text",
        ["Шкала"] = "Bar",
        ["Кольцо"] = "Ring",
        ["Гориз. шкала"] = "Horiz. bar",
        ["Сегменты"] = "Segments",
        ["Сегменты (верт.)"] = "Segments (vert.)",
        ["Бейдж"] = "Badge",
        ["Кольцо 360"] = "Ring 360",
        ["Термометр"] = "Thermometer",
        // --- цвета ---
        ["Оранжевый"] = "Orange",
        ["Голубой"] = "Sky blue",
        ["Зелёный"] = "Green",
        ["Жёлтый"] = "Yellow",
        ["Красный"] = "Red",
        ["Сиреневый"] = "Lilac",
        ["Розовый"] = "Pink",
        ["Белый"] = "White",
        // --- окно конвертации ---
        ["Область и конвертация медиа"] = "Media area & conversion",
        ["Качество копий"] = "Copy quality",
        ["Влияет на размер и качество оптимизированных копий (full/fit)."] =
            "Affects the size and quality of the optimized copies (full/fit).",
        ["Кадры в секунду"] = "Frames per second",
        ["60+ — эксперимент. Число кадров на видео — автоматическое, по памяти. Смена меняет кэш — видео переконвертируется."] =
            "60+ is experimental. The frame count per video is automatic, bounded by memory. Changing it rebuilds the cache — the video is reconverted.",
        ["Пропорции экранчика 4:3"] = "Panel aspect ratio 4:3",
        ["Область может выходить за файл — по краям останутся чёрные полосы."] =
            "The area may extend beyond the file — black bars will remain at the edges.",
        ["Ширина"] = "Width",
        ["Высота"] = "Height",
        ["Вся картинка"] = "Full image",
        ["Создать оптимизированные копии"] = "Create optimized copies",
        ["Создать fit"] = "Create fit",
        ["Создать только копию .fit — подгонка под экран по выделенной области. Можно после копии full."] =
            "Create only the .fit copy — fitted to the screen from the selected area. Can be done after the full copy.",
        ["Конвертировать видео в кадры"] = "Convert video to frames",
        ["Сохранить область"] = "Save area",
        ["Закрыть"] = "Close",
        // --- статусы и сообщения ---
        ["Загрузка первого кадра видео…"] = "Loading the first video frame…",
        ["ffmpeg не найден — превью видео недоступно, область и конвертацию можно сохранить."] =
            "ffmpeg not found — video preview unavailable; the area and the conversion can still be saved.",
        ["Не удалось получить первый кадр видео."] = "Could not get the first video frame.",
        ["Ошибка загрузки: "] = "Load error: ",
        ["Область сброшена: весь кадр."] = "Area reset: full frame.",
        ["Нет файла."] = "No file.",
        ["ffmpeg не найден. Укажите путь в конфиге (Media.FfmpegPath)."] = "ffmpeg not found. Set the path in the config (Media.FfmpegPath).",
        ["ffmpeg не найден. Укажите путь в config.json (Media.FfmpegPath)."] = "ffmpeg not found. Set the path in config.json (Media.FfmpegPath).",
        ["Конвертация…"] = "Converting…",
        ["Ошибка: "] = "Error: ",
        ["Создание оптимизированной копии…"] = "Creating the optimized copy…",
        ["Создание оптимизированных копий…"] = "Creating the optimized copies…",
        ["Ошибка конвертации ("] = "Conversion error (",
        ["). Смотрите astrobeexscreen.log"] = "). See astrobeexscreen.log",
        ["Создание копии fit…"] = "Creating the fit copy…",
        ["Ошибка конвертации копии fit. Смотрите astrobeexscreen.log"] = "Fit copy conversion error. See astrobeexscreen.log",
        ["копия fit"] = "fit copy",
        ["копия full"] = "full copy",
        ["Подключение к экрану…"] = "Connecting to the screen…",
        ["Экран не найден. Повтор через 5 секунд…"] = "Screen not found. Retrying in 5 seconds…",
        ["Открыть"] = "Open",
        ["Медиа и видео|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.mp4;*.mkv;*.webm;*.avi;*.mov|Все файлы|*.*"] =
            "Media & video|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.mp4;*.mkv;*.webm;*.avi;*.mov|All files|*.*",
        // --- окно «Информация» ---
        ["Версия 1.0.0"] = "Version 1.0.0",
        ["Автор: "] = "Author: ",
        [" — локальная модель"] = " — local model",
        ["Лёгкая программа для вывода картинок, GIF и видео, а также метрик "] =
            "Lightweight app for images, GIF and video, plus CPU / GPU / RAM / VRAM metrics ",
        ["CPU / GPU / RAM / VRAM на экранчик кулера (Jungle Leopard Astroshel V2G, "] =
            "on the cooler's display (Jungle Leopard Astroshel V2G, ",
        ["подключение по USB). Альтернатива оригинальной JungleLeopard: свой конвертер "] =
            "USB connection). An alternative to the original JungleLeopard: its own media converter, ",
        ["медиа, пресеты, киберпанк-интерфейс настроек."] = "presets and a cyberpunk settings interface.",
        ["экран кулера"] = "cooler screen",
    };

    private static Dictionary<string, string>? _rev;

    private static Dictionary<string, string> Map() =>
        Lang == "en" ? RuToEn : _rev ??= RuToEn.ToDictionary(p => p.Value, p => p.Key);

    /// <summary>Переводит строку, если она есть в словаре (RU→EN при Lang=en).</summary>
    public static string T(string s) => Lang == "en" && RuToEn.TryGetValue(s, out var v) ? v : s;

    /// <summary>Перевести все открытые окна (обход визуального дерева).</summary>
    public static void ApplyAll()
    {
        foreach (Window w in Application.Current.Windows) ApplyTo(w);
    }

    public static void ApplyTo(Window w)
    {
        var map = Map();
        if (w.Title is string t && map.TryGetValue(t, out var nt)) w.Title = nt;
        Walk(w, map);
    }

    private static void Walk(DependencyObject d, Dictionary<string, string> map)
    {
        if (d is TextBlock tb && tb.Text is string s && map.TryGetValue(s, out var v)) tb.Text = v;
        if (d is ContentControl cc && cc.Content is string cs && map.TryGetValue(cs, out var cv)) cc.Content = cv;
        if (d is Expander ex && ex.Header is string hs && map.TryGetValue(hs, out var hv)) ex.Header = hv;
        if (ToolTipService.GetToolTip(d) is string tt && map.TryGetValue(tt, out var tv)) ToolTipService.SetToolTip(d, tv);
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(d, i), map);
    }

    /// <summary>Сменить язык и перерисовать открытые окна.</summary>
    public static void SetLang(string lang)
    {
        if (lang == Lang) return;
        Lang = lang;
        ApplyAll();
        Changed?.Invoke();
    }
}