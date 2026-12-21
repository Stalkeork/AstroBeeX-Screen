using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AstroBeeXScreen;

/// <summary>
/// Выбор области вырезки (drag по превью) и конвертация видео в кадры через ffmpeg.
/// Область сохраняется в config.json по пути файла и учитывается при загрузке медиа.
/// </summary>
public partial class MediaCropWindow : Window
{
    private readonly AppConfig _cfg;
    private string _loadedPath = "";
    private BitmapSource? _src;
    /// <summary>Выделенная область в координатах источника (всегда видна;
    /// равна полному кадру, если пользователь её не менял).</summary>
    private Rect _sel;
    private enum DragMode { None, Create, Move, Resize }
    private DragMode _mode = DragMode.None;
    private int _handle;            // угол, за который тянут: 1=LT 2=RT 4=RB 8=LB
    private Point _dragStart;       // точка старта в координатах источника
    private Rect _selStart;         // область на момент старта

    // элементы оверлея строятся один раз и только перемещаются:
    // при захвате мыши элемент не должен исчезать из дерева (иначе захват сбрасывается)
    private System.Windows.Shapes.Rectangle? _selRect;
    private readonly System.Windows.Shapes.Rectangle[] _handles = new System.Windows.Shapes.Rectangle[4];

    public event Action? Saved;

    public MediaCropWindow(AppConfig cfg, string? initialFile)
    {
        InitializeComponent();
        _cfg = cfg;
        InitQualitySlider();
        InitSelectors();
        Loaded += (_, _) => { if (Loc.IsEn) Loc.ApplyTo(this); };

        // перерисовка области после раскладки и при ресайзе окна —
        // иначе маркеры рисуются в нулевой laid-out-области
        Loaded += (_, _) => RedrawSelection();
        SizeChanged += (_, _) => Log.Info($"win size {ActualWidth}x{ActualHeight}");
        CropPreview.SizeChanged += (_, _) =>
        {
            Log.Info($"preview size {CropPreview.ActualWidth}x{CropPreview.ActualHeight}");
            RedrawSelection();
        };

        if (!string.IsNullOrWhiteSpace(initialFile) && File.Exists(initialFile))
            LoadFile(initialFile);
        else
            LoadFirstFromFolder();
    }

    private void LoadFirstFromFolder()
    {
        var folder = _cfg.Media.Folder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        var first = Directory.EnumerateFiles(folder)
            .Where(f => File.Exists(f))
            .FirstOrDefault(f => MediaSourceExtensions(f));
        if (first != null) LoadFile(first);
    }

    private void FileBox_Changed(object sender, RoutedEventArgs e)
    {
        var p = FilePathBox.Text.Trim();
        if (p.Length > 0 && File.Exists(p) &&
            !string.Equals(p, _loadedPath, StringComparison.OrdinalIgnoreCase))
            LoadFile(p);
    }

    private static bool MediaSourceExtensions(string f)
    {
        var e = Path.GetExtension(f).ToLowerInvariant();
        return e is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".mp4" or ".mkv" or ".webm" or ".avi" or ".mov";
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = Loc.T("Медиа и видео|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.mp4;*.mkv;*.webm;*.avi;*.mov|Все файлы|*.*")
        };
        if (Directory.Exists(_cfg.Media.Folder)) dlg.InitialDirectory = _cfg.Media.Folder;
        if (dlg.ShowDialog(this) == true) LoadFile(dlg.FileName);
    }

    private void LoadFile(string path)
    {
        _loadedPath = path;
        FilePathBox.Text = path;
        _mode = DragMode.None;
        _src = null;
        CropPreview.Source = null;
        ConvertButton.Visibility = Ffmpeg.IsVideo(path) ? Visibility.Visible : Visibility.Collapsed;

        if (Ffmpeg.IsVideo(path))
        {
            // видео: первый кадр достаём в фоне, чтобы не морозить окно
            SetStatus("Загрузка первого кадра видео…");
            var ffmpeg = Ffmpeg.Find(_cfg.Media.FfmpegPath);
            if (ffmpeg == null)
            {
                SetStatus("ffmpeg не найден — превью видео недоступно, область и конвертацию можно сохранить.");
                return;
            }
            var tmp = Path.Combine(Path.GetTempPath(), "astrobeexscreen_first.jpg");
            System.Threading.Tasks.Task.Run(() =>
            {
                bool ok = Ffmpeg.ExtractFirstFrame(ffmpeg, path, tmp, null);
                Dispatcher.BeginInvoke(() =>
                {
                    if (ok) Decode(tmp, path);
                    else SetStatus("Не удалось получить первый кадр видео.");
                });
            });
        }
        else
        {
            try
            {
                using var fs = File.OpenRead(path);
                var img = new BitmapImage();
                img.BeginInit();
                img.StreamSource = fs;
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.EndInit();
                img.Freeze();
                _src = img;
                CropPreview.Source = img;
            }
            catch (Exception ex) { SetStatus("Ошибка загрузки: " + ex.Message); }
            InitSelection(path);
        }
    }

    private void Decode(string path, string srcPath)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var img = new BitmapImage();
            img.BeginInit();
            img.StreamSource = fs;
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            _src = img;
            CropPreview.Source = img;
            // первый кадр теперь в координатах источника: старые кропы
            // (сохранённые в координатах 480-пиксельного кадра) мигрируем
            // до инициализации выделения
            _cfg.UpgradeCropForVideo(srcPath, img.PixelWidth);
        }
        catch (Exception ex) { SetStatus("Ошибка загрузки: " + ex.Message); }
        InitSelection(srcPath);
    }

    /// <summary>Область видна всегда. По умолчанию — сразу 4:3 (пропорции экранчика),
    /// максимального размера по центру файла; сохранённая вырезка — если есть.</summary>
    private void InitSelection(string path)
    {
        if (_src == null) return;
        if (_cfg.Media.Crops.TryGetValue(path, out var c) && c.Enabled && c.W > 0 && c.H > 0)
            _sel = new Rect(c.X, c.Y, c.W, c.H);
        else
        {
            double w = Math.Min(_src.PixelWidth, _src.PixelHeight * 4.0 / 3.0);
            double h = w * 3.0 / 4.0;
            if (h > _src.PixelHeight) { h = _src.PixelHeight; w = h * 4.0 / 3.0; }
            int x = (int)Math.Round((_src.PixelWidth - w) / 2);
            int y = (int)Math.Round((_src.PixelHeight - h) / 2);
            _sel = new Rect(x, y, (int)Math.Round(w), (int)Math.Round(h));
        }
        SyncNumberBoxes();
        RedrawSelection();
    }

    private bool IsFullFrame =>
        _src != null && _sel.X == 0 && _sel.Y == 0 &&
        (int)_sel.Width == _src.PixelWidth && (int)_sel.Height == _src.PixelHeight;

    // ---------- выделение мышью: область видна всегда ----------

    /// <summary>Старт перетаскивания: вызывается самим маркером (Resize)
    /// или самой заливкой области (Move). Захват мыши включается на том
    /// элементе, по которому кликнули, — он и получает все последующие
    /// MouseMove/MouseUp, где бы курсор ни уходил.</summary>
    private void BeginDrag(DragMode mode, int handle, MouseButtonEventArgs e)
    {
        if (_src == null) return;
        _mode = mode;
        _handle = handle;
        _selStart = _sel;
        _dragStart = ToSource(e.GetPosition(CropPreview));
        if (e.Source is UIElement ue) ue.CaptureMouse();
        RedrawSelection();
        e.Handled = true;
    }

    /// <summary>Колёсико мыши — масштаб существующей области вокруг центра.
    /// Вешается на контейнер превью (Border), а не на Image: иначе над
    /// заливкой области/маркерами колёсико не доходило до Image (он там
    /// сосед, а не предок по цепочке событий).</summary>
    private void Preview_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_src == null) return;
        double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
        double w = Math.Clamp(_sel.Width * factor, 4, 8192);
        double h = Math.Clamp(_sel.Height * factor, 3, 8192);
        if (LockAspectCheck.IsChecked == true) h = w * 3.0 / 4.0;
        double cx = _sel.X + _sel.Width / 2.0;
        double cy = _sel.Y + _sel.Height / 2.0;
        _sel = new Rect(cx - w / 2.0, cy - h / 2.0, w, h);
        NormalizeSelection();
        SyncNumberBoxes();
        RedrawSelection();
        ScheduleWheelSave();
        e.Handled = true;
    }

    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (_mode == DragMode.None || _src == null) return;
        var p = ToSource(e.GetPosition(CropPreview));
        bool lockAspect = LockAspectCheck.IsChecked == true;

        switch (_mode)
        {
            case DragMode.Move:
                _sel = new Rect(_selStart.X + (p.X - _dragStart.X),
                                _selStart.Y + (p.Y - _dragStart.Y),
                                _selStart.Width, _selStart.Height);
                break;

            case DragMode.Create:
                if (lockAspect)
                {
                    double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
                    double aw = Math.Abs(dx), ah = Math.Abs(dy);
                    double w, h;
                    if (aw >= ah * 4.0 / 3.0) { w = aw; h = w * 3.0 / 4.0; }
                    else { h = ah; w = h * 4.0 / 3.0; }
                    double x = dx < 0 ? _dragStart.X - w : _dragStart.X;
                    double y = dy < 0 ? _dragStart.Y - h : _dragStart.Y;
                    _sel = new Rect(x, y, w, h);
                }
                else _sel = new Rect(_dragStart, p);
                break;

            case DragMode.Resize:
                // якорь — противоположный угол; при блокировке пропорций держим 4:3
                double ax = (_handle == 1 || _handle == 8) ? _selStart.X + _selStart.Width : _selStart.X;
                double ay = (_handle == 1 || _handle == 2) ? _selStart.Y + _selStart.Height : _selStart.Y;
                double w2 = Math.Abs(p.X - ax), h2 = Math.Abs(p.Y - ay);
                if (lockAspect)
                {
                    if (w2 >= h2 * 4.0 / 3.0) h2 = w2 * 3.0 / 4.0;
                    else w2 = h2 * 4.0 / 3.0;
                }
                w2 = Math.Max(w2, 1); h2 = Math.Max(h2, 1);
                double x2 = p.X >= ax ? ax : ax - w2;
                double y2 = p.Y >= ay ? ay : ay - h2;
                _sel = new Rect(x2, y2, w2, h2);
                break;
        }
        SyncNumberBoxes();   // числа живут в реальном времени вместе с областью
        RedrawSelection();
        e.Handled = true;
    }

    private void Preview_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode == DragMode.None) return;
        _mode = DragMode.None;
        if (Mouse.Captured is UIElement ue) ue.ReleaseMouseCapture();
        NormalizeSelection();
        SyncNumberBoxes();
        RedrawSelection();
        AutoSaveCrop();          // экранчик сразу переходит на видимую область
        e.Handled = true;
    }

    // отложенное автосохранение после колёсика (чтобы не перезагружать
    // экранчик на каждый тик прокрутки)
    private readonly System.Windows.Threading.DispatcherTimer _wheelSave =
        new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(600)
        };

    private void ScheduleWheelSave()
    {
        _wheelSave.Stop();
        _wheelSave.Tick += (_, _) =>
        {
            _wheelSave.Stop();
            AutoSaveCrop();
        };
        _wheelSave.Start();
    }

    /// <summary>Сохраняет текущую область в конфиг и сообщает главному окну,
    /// чтобы экранчик немедленно показывал то же, что и превью.</summary>
    private void AutoSaveCrop()
    {
        if (_src == null) return;
        var file = FilePathBox.Text.Trim();
        if (file.Length == 0) return;
        NormalizeSelection();
        bool full = IsFullFrame;
        var crop = new CropRect
        {
            Enabled = !full,
            X = (int)_sel.X, Y = (int)_sel.Y,
            W = (int)_sel.Width,
            H = (int)_sel.Height,
            Ver = 2,
        };
        _cfg.Media.Crops[file] = crop;
        _cfg.Save();
        SetStatus(full ? "Область сброшена: весь кадр."
                       : (Loc.IsEn ? $"Area saved: {crop.W}×{crop.H} + {crop.X},{crop.Y}"
                                   : $"Область сохранена: {crop.W}×{crop.H} + {crop.X},{crop.Y}"));
        Saved?.Invoke();
    }

    /// <summary>Координата источника → координаты контрола превью.</summary>
    private Point ToControl(Point src)
    {
        var nat = _src!;
        double actW = CropPreview.ActualWidth, actH = CropPreview.ActualHeight;
        if (actW <= 0 || actH <= 0) return new Point(0, 0);
        double s = Math.Min(actW / nat.PixelWidth, actH / nat.PixelHeight);
        double cw = nat.PixelWidth * s, ch = nat.PixelHeight * s;
        double ox = (actW - cw) / 2, oy = (actH - ch) / 2;
        return new Point(ox + src.X * s, oy + src.Y * s);
    }

    private Point ToSource(Point controlPos)
    {
        var nat = _src!;
        double actW = CropPreview.ActualWidth, actH = CropPreview.ActualHeight;
        if (actW <= 0 || actH <= 0) return new Point(0, 0);
        double s = Math.Min(actW / nat.PixelWidth, actH / nat.PixelHeight);
        double cw = nat.PixelWidth * s, ch = nat.PixelHeight * s;
        double ox = (actW - cw) / 2, oy = (actH - ch) / 2;
        double x = (controlPos.X - ox) / s;
        double y = (controlPos.Y - oy) / s;
        // без клампа: курсор может быть в letterbox-полях или за пределами файла —
        // область тогда просто выходит за границы (чёрные полосы)
        return new Point(x, y);
    }

    private void NormalizeSelection()
    {
        if (_src == null) return;
        // область может выходить за границы файла — x,y не ограничиваем
        int x = (int)Math.Round(_sel.X), y = (int)Math.Round(_sel.Y);
        int w = Math.Clamp((int)Math.Round(_sel.Width), 1, 8192);
        int h = Math.Clamp((int)Math.Round(_sel.Height), 1, 8192);
        _sel = new Rect(x, y, w, h);
    }

    /// <summary>Смещение элемента превью относительно оверлейного canvas
    /// (элемент не обязан совпадать с левым верхним углом ячейки).</summary>
    private Point VisualOffsetOnCanvas()
    {
        try
        {
            var t = CropPreview.TransformToVisual(CropCanvas);
            return t != null ? t.Transform(new Point(0, 0)) : new Point(0, 0);
        }
        catch { return new Point(0, 0); }
    }

    /// <summary>Оверлей строится один раз; при каждом обновлении только
    /// перемещаются/меняют размеры уже существующих элементов — захват
    /// мыши на маркере/заливке не сбрасывается пересозданием.</summary>
    private void RedrawSelection()
    {
        if (_src == null || _sel.IsEmpty)
        {
            if (_selRect != null) _selRect.Visibility = Visibility.Collapsed;
            foreach (var h in _handles) if (h != null) h.Visibility = Visibility.Collapsed;
            return;
        }
        BuildOverlayIfNeeded();

        double actW = CropPreview.ActualWidth, actH = CropPreview.ActualHeight;
        if (actW <= 0 || actH <= 0) return;
        double s = Math.Min(actW / _src.PixelWidth, actH / _src.PixelHeight);
        double cw = _src.PixelWidth * s, ch = _src.PixelHeight * s;
        // картинка может быть меньше ячейки и центрироваться в ней —
        // оверлей живёт на canvas, поэтому добавляем реальное смещение
        // элемента превью относительно canvas, иначе при ресайзе окна
        // область остаётся на старой сетке
        Point off = VisualOffsetOnCanvas();
        double ox = off.X + (actW - cw) / 2, oy = off.Y + (actH - ch) / 2;
        double left = ox + _sel.X * s, top = oy + _sel.Y * s;
        Log.Info($"redraw act={actW:0.#}x{actH:0.#} off={off.X:0.#},{off.Y:0.#} src={_src.PixelWidth}x{_src.PixelHeight} s={s:0.###} sel={_sel.X:0},{_sel.Y:0},{_sel.Width:0},{_sel.Height:0} left={left:0.#} top={top:0.#} w={_sel.Width * s:0.#} h={_sel.Height * s:0.#}");

        _selRect!.Visibility = Visibility.Visible;
        Canvas.SetLeft(_selRect, left);
        Canvas.SetTop(_selRect, top);
        _selRect.Width = Math.Max(_sel.Width * s, 1);
        _selRect.Height = Math.Max(_sel.Height * s, 1);

        // угловые маркеры — за них можно тянуть
        var pts = new (double, double)[]
        {
            (left, top),
            (left + _sel.Width * s, top),
            (left + _sel.Width * s, top + _sel.Height * s),
            (left, top + _sel.Height * s),
        };
        for (int i = 0; i < 4; i++)
        {
            _handles[i].Visibility = Visibility.Visible;
            Canvas.SetLeft(_handles[i], pts[i].Item1 - 6);
            Canvas.SetTop(_handles[i], pts[i].Item2 - 6);
        }
    }

    private void BuildOverlayIfNeeded()
    {
        if (_selRect != null) return;
        var orange = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x35));

        // заливка области: клик внутри — перемещение области
        _selRect = new System.Windows.Shapes.Rectangle
        {
            Stroke = orange,
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0x6B, 0x35)),
            Cursor = Cursors.SizeAll,
        };
        _selRect.MouseLeftButtonDown += (s, e) => BeginDrag(DragMode.Move, 0, e);
        _selRect.MouseMove += Preview_MouseMove;
        _selRect.MouseLeftButtonUp += Preview_MouseUp;
        CropCanvas.Children.Add(_selRect);

        // маркеры углов: клик по маркеру — растягивание за этот угол
        int[] flags = { 1, 2, 4, 8 };
        for (int i = 0; i < 4; i++)
        {
            int flag = flags[i];
            var h = new System.Windows.Shapes.Rectangle
            {
                Width = 12, Height = 12,
                Fill = orange,
                Stroke = Brushes.Black,
                StrokeThickness = 1,
                Cursor = Cursors.SizeNWSE,
            };
            h.MouseLeftButtonDown += (s, e) => BeginDrag(DragMode.Resize, flag, e);
            h.MouseMove += Preview_MouseMove;
            h.MouseLeftButtonUp += Preview_MouseUp;
            _handles[i] = h;
            CropCanvas.Children.Add(h);
        }
    }

    // ---------- числовые поля ----------

    private void SyncNumberBoxes()
    {
        if (_src == null) return;
        XBox.Text = ((int)_sel.X).ToString();
        YBox.Text = ((int)_sel.Y).ToString();
        WBox.Text = ((int)_sel.Width).ToString();
        HBox.Text = ((int)_sel.Height).ToString();
    }

    private void CropNumbers_Changed(object sender, RoutedEventArgs e)
    {
        if (_src == null) return;
        int x = ParseInt(XBox.Text, 0);
        int y = ParseInt(YBox.Text, 0);
        int w = Math.Clamp(ParseInt(WBox.Text, _src.PixelWidth), 1, 8192);
        int h = Math.Clamp(ParseInt(HBox.Text, _src.PixelHeight), 1, 8192);
        _sel = new Rect(x, y, w, h);
        RedrawSelection();
    }

    private static int ParseInt(string s, int fallback)
    {
        return int.TryParse(s, out var v) ? v : fallback;
    }

    private void ResetCrop_Click(object sender, RoutedEventArgs e)
    {
        if (_src == null) return;
        _sel = new Rect(0, 0, _src.PixelWidth, _src.PixelHeight);
        SyncNumberBoxes();
        RedrawSelection();
    }

    // ---------- слайдер качества копий ----------

    private bool _initQuality;

    private void InitQualitySlider()
    {
        _initQuality = true;
        QualityCopySlider.Value = Math.Clamp(_cfg.Media.OptimizeQuality, 50, 100);
        QualityCopyValue.Text = ((int)QualityCopySlider.Value).ToString();
        _initQuality = false;
    }

    private void CopyQuality_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QualityCopyValue == null) return;
        QualityCopyValue.Text = ((int)QualityCopySlider.Value).ToString();
        if (_initQuality) return;
        _cfg.Media.OptimizeQuality = (int)QualityCopySlider.Value;
        _cfg.Save();
    }

    // ---------- селекторы частоты кадров и бюджета кадров ----------

    private static readonly int[] FpsCapOptions = { 15, 24, 30, 60, 120 };
    private bool _initSelectors;

    private void InitSelectors()
    {
        _initSelectors = true;
        FpsCapCombo.ItemsSource = FpsCapOptions;
        FpsCapCombo.SelectedItem = NearestOption(FpsCapOptions, _cfg.Media.FpsCap);
        _initSelectors = false;
    }

    /// <summary>Ближайший вариант из списка (большего — если точного нет).</summary>
    private static int NearestOption(int[] options, int value)
    {
        foreach (var o in options) if (o == value) return o;
        foreach (var o in options) if (o > value) return o;
        return options[^1];
    }

    private void FpsCap_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initSelectors || FpsCapCombo.SelectedItem is not int cap) return;
        if (cap == _cfg.Media.FpsCap) return;
        _cfg.Media.FpsCap = cap;
        _cfg.Save();
        SetStatus(Loc.IsEn
            ? $"Cap {cap} fps. The cache for the new rate is rebuilt on the next video conversion/load."
            : $"Потолок {cap} fps. Кэш под новый темп создастся при конвертации/загрузке видео заново.");
    }

    // ---------- сохранение / конвертация ----------

    private void SaveCrop_Click(object sender, RoutedEventArgs e)
    {
        var file = FilePathBox.Text.Trim();
        if (_src == null || file.Length == 0) { SetStatus("Нет файла."); return; }
        NormalizeSelection();
        bool full = IsFullFrame;
        var crop = new CropRect
        {
            Enabled = !full,
            X = (int)_sel.X, Y = (int)_sel.Y,
            W = (int)_sel.Width,
            H = (int)_sel.Height,
            Ver = 2,
        };
        _cfg.Media.Crops[file] = crop;
        _cfg.Save();
        SetStatus(full ? "Область сброшена: весь кадр."
                     : (Loc.IsEn ? $"Area saved: {crop.W}×{crop.H} + {crop.X},{crop.Y}"
                                 : $"Область сохранена: {crop.W}×{crop.H} + {crop.X},{crop.Y}"));
        Saved?.Invoke();
    }

    private void Convert_Click(object sender, RoutedEventArgs e)
    {
        var file = FilePathBox.Text.Trim();
        if (_src == null || !Ffmpeg.IsVideo(file)) return;
        var ffmpeg = Ffmpeg.Find(_cfg.Media.FfmpegPath);
        if (ffmpeg == null) { SetStatus("ffmpeg не найден. Укажите путь в конфиге (Media.FfmpegPath)."); return; }

        NormalizeSelection();
        bool full = IsFullFrame;
        var crop = full ? null : new CropRect { Enabled = true, X = (int)_sel.X, Y = (int)_sel.Y, W = (int)_sel.Width, H = (int)_sel.Height };
        // тот же порядок, что в MediaSource: VideoFps<=0 — нативная частота
        // оригинала, затем потолок Media.FpsCap (селектор выше)
        int fps = _cfg.Media.VideoFps;
        if (fps <= 0)
        {
            double native = Ffmpeg.ProbeFps(ffmpeg, file);
            fps = native > 0 ? (int)Math.Round(native) : 30;
        }
        fps = Ffmpeg.ClampFps(fps, _cfg.Media.FpsCap);
        var dir = Ffmpeg.CacheDir(file, fps, crop);
        SetStatus("Конвертация…");
        bool ok = Ffmpeg.Extract(ffmpeg, file, dir, fps, crop, out var err);
        if (ok)
        {
            int n = Directory.GetFiles(dir, "f_*.jpg").Length;
            if (!full) { _cfg.Media.Crops[file] = crop!; }
            _cfg.Save();
            SetStatus(Loc.IsEn ? $"Done: {n} frames cached." : $"Готово: {n} кадров в кэше.");
            Saved?.Invoke();
        }
        else SetStatus(Loc.T("Ошибка: ") + err);
    }

    /// <summary>Создаёт оптимизированную копию в папку mediaoptimized:
    /// .full — исходные пропорции, уменьшенные разрешение/качество;
    /// .fit — подогнана под экран по выделенной области (чёрные поля при
    /// выходе за файл) — только когда область НЕ «вся картинка»; при «вся
    /// картинка» создаётся лишь .full, а устаревший .fit удаляется (иначе
    /// в папке лежат две копии одного и того же файла).
    /// Частота кадров сохраняется как в оригинале.</summary>
    private void Optimize_Click(object sender, RoutedEventArgs e)
    {
        var file = FilePathBox.Text.Trim();
        if (_src == null || file.Length == 0 || !File.Exists(file)) { SetStatus("Нет файла."); return; }
        var ffmpeg = Ffmpeg.Find(_cfg.Media.FfmpegPath);
        if (ffmpeg == null) { SetStatus("ffmpeg не найден. Укажите путь в config.json (Media.FfmpegPath)."); return; }

        NormalizeSelection();
        bool fullOnly = IsFullFrame;
        CropRect? area = fullOnly
            ? null
            : new CropRect { Enabled = true, X = (int)_sel.X, Y = (int)_sel.Y, W = (int)_sel.Width, H = (int)_sel.Height, Ver = 2 };
        int sw = _src.PixelWidth, sh = _src.PixelHeight;
        string outDir = _cfg.GetOptimizedDir();

        SetStatus(fullOnly ? "Создание оптимизированной копии…" : "Создание оптимизированных копий…");
        OptimizeButton.IsEnabled = false;
        System.Threading.Tasks.Task.Run(() =>
        {
            string full = Ffmpeg.OutPathFor(file, outDir, ".full");
            string fit = Ffmpeg.OutPathFor(file, outDir, ".fit");
            int q = Math.Clamp(_cfg.Media.OptimizeQuality, 50, 100);
            bool okFull = Ffmpeg.OptimizeFull(ffmpeg, file, full, 480, q);
            bool okFit = true;
            if (fullOnly)
            {
                // «вся картинка»: fit не нужна — убираем возможную старую
                if (File.Exists(fit)) { try { File.Delete(fit); } catch { } }
            }
            else
                okFit = Ffmpeg.OptimizeFit(ffmpeg, file, fit, area, sw, sh, 320, 240, q);
            Dispatcher.BeginInvoke(() =>
            {
                OptimizeButton.IsEnabled = true;
                if (okFull && okFit)
                {
                    long kb1 = new FileInfo(full).Length / 1024;
                    SetStatus(fullOnly
                        ? $"Готово: {Path.GetFileName(full)} ({kb1} КБ) → {outDir}. Копия fit не создавалась (вся картинка)."
                        : $"Готово: {Path.GetFileName(full)} ({kb1} КБ) и {Path.GetFileName(fit)} ({new FileInfo(fit).Length / 1024} КБ) → {outDir}");
                    Saved?.Invoke();
                }
                else
                {
                    SetStatus(Loc.T("Ошибка конвертации (") +
                        Loc.T(okFull ? "копия fit" : "копия full") + Loc.T("). Смотрите astrobeexscreen.log"));
                }
            });
        });
    }

    /// <summary>Отдельная кнопка «Создать fit»: создаёт ТОЛЬКО копию .fit
    /// (подгонка под экран по выделенной области; при «вся картинка» —
    /// вписка всего кадра в 320x240 с чёрными полями). Копию .full не трогает
    /// и не пересоздаёт — fit можно сделать позже, уже после full.</summary>
    private void OptimizeFitOnly_Click(object sender, RoutedEventArgs e)
    {
        var file = FilePathBox.Text.Trim();
        if (_src == null || file.Length == 0 || !File.Exists(file)) { SetStatus("Нет файла."); return; }
        var ffmpeg = Ffmpeg.Find(_cfg.Media.FfmpegPath);
        if (ffmpeg == null) { SetStatus("ffmpeg не найден. Укажите путь в config.json (Media.FfmpegPath)."); return; }

        NormalizeSelection();
        bool full = IsFullFrame;
        CropRect? area = full
            ? null
            : new CropRect { Enabled = true, X = (int)_sel.X, Y = (int)_sel.Y, W = (int)_sel.Width, H = (int)_sel.Height, Ver = 2 };
        int sw = _src.PixelWidth, sh = _src.PixelHeight;
        string outDir = _cfg.GetOptimizedDir();

        SetStatus("Создание копии fit…");
        FitButton.IsEnabled = false;
        System.Threading.Tasks.Task.Run(() =>
        {
            string fit = Ffmpeg.OutPathFor(file, outDir, ".fit");
            int q = Math.Clamp(_cfg.Media.OptimizeQuality, 50, 100);
            bool okFit = Ffmpeg.OptimizeFit(ffmpeg, file, fit, area, sw, sh, 320, 240, q);
            Dispatcher.BeginInvoke(() =>
            {
                FitButton.IsEnabled = true;
                if (okFit)
                {
                    SetStatus(Loc.IsEn
                        ? $"Done: {Path.GetFileName(fit)} ({new FileInfo(fit).Length / 1024} KB) → {outDir}"
                        : $"Готово: {Path.GetFileName(fit)} ({new FileInfo(fit).Length / 1024} КБ) → {outDir}");
                    Saved?.Invoke();
                }
                else
                    SetStatus("Ошибка конвертации копии fit. Смотрите astrobeexscreen.log");
            });
        });
    }

    private void SetStatus(string text) => CropStatus.Text = Loc.T(text);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}