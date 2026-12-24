using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace AstroBeeXScreen;

public partial class MainWindow : Window
{
    private readonly ScreenController _controller;
    private AppConfig Config => _controller.Config;
    private bool _initializing = true;
    private DispatcherTimer? _liveTimer;

    private static readonly (string Hex, string Name)[] ColorPresets =
    {
        ("#FF6B35", "Оранжевый"),
        ("#35C6FF", "Голубой"),
        ("#4ADE80", "Зелёный"),
        ("#FACC15", "Жёлтый"),
        ("#EF4444", "Красный"),
        ("#A78BFA", "Сиреневый"),
        ("#F472B6", "Розовый"),
        ("#FFFFFF", "Белый"),
    };

    private static readonly int[] IntervalValues = { 5, 10, 30, 60, 300 };

    public MainWindow(ScreenController controller)
    {
        InitializeComponent();
        _controller = controller;
        // иконка окна из XaiBeese
        try
        {
            Icon = new System.Windows.Media.Imaging.BitmapImage(
                new System.Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "app.png")));
        }
        catch { /* иконка не найдена — остаётся дефолтная */ }
        // при старте с английским языком переводим статические надписи XAML
        Loaded += (_, _) => { if (Loc.IsEn) Loc.ApplyTo(this); };

        _controller.StatusChanged += status => Dispatcher.BeginInvoke(() => StatusText.Text = status);
        _controller.ConnectionChanged += ok => Dispatcher.BeginInvoke(() =>
        {
            StatusText.Foreground = ok
                ? new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80))
                : new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        });
        _controller.FrameShown += frame => Dispatcher.BeginInvoke(() =>
        {
            if (IsLoaded) PreviewImage.Source = frame;
        });

        InitControls();
        _initializing = false;

        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _liveTimer.Tick += (_, _) => UpdateLiveValues();
        _liveTimer.Start();

        // Debounce for the brightness slider: during dragging ValueChanged
        // fires in a barrage, and each command to the device holds the send
        // gate for up to 2 seconds waiting for confirmation — the video's
        // frames get starved and the screen freezes. Send once, after the
        // slider has come to rest.
        _brightTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _brightTimer.Tick += (_, _) =>
        {
            _brightTimer.Stop();
            if (_brightPending < 0) return;
            int v = _brightPending; _brightPending = -1;
            Task.Run(() => _controller.ApplyBrightness(v));
        };

        Closing += (_, e) =>
        {
            // закрытие окна — только в трей
            if (!_allowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };

        _controller.Start();
    }

    private bool _allowClose;

    private void InitControls()
    {
        Config.MigrateGauges();

        RefreshPortList();

        ModeDashboard.IsChecked = Config.Mode == "dashboard";
        ModeMedia.IsChecked = Config.Mode == "media";
        ModeStatic.IsChecked = Config.Mode == "static";

        BuildElementRows();

        OverlayCheck.IsChecked = Config.Overlay;

        BrightnessSlider.Value = Math.Clamp(Config.Brightness, 10, 100);
        BrightnessValue.Text = ((int)Config.Brightness).ToString();
        QualitySlider.Value = Math.Clamp(Config.JpegQuality, 50, 100);
        QualityValue.Text = ((int)Config.JpegQuality).ToString();
        RotationBox.SelectedIndex = Math.Clamp(Config.Rotation, 0, 3);

        MediaFolderBox.Text = Config.ResolvePath(Config.Media.Folder);
        StaticFileBox.Text = Config.ResolvePath(Config.Media.StaticFile);
        MediaIntervalBox.SelectedIndex = Array.FindIndex(IntervalValues, v => v == Config.Media.IntervalSec);
        if (MediaIntervalBox.SelectedIndex < 0) MediaIntervalBox.SelectedIndex = 1;
        MediaShuffle.IsChecked = Config.Media.Shuffle;

        InitPresetBox();
        AutoStartCheck.IsChecked = IsAutoStartEnabled();

        LangBox.SelectedIndex = Loc.IsEn ? 1 : 0;
        Loc.Changed += RebuildLocalizedUi;

        Log.Enabled = Config.Logging;
        LogToggle.IsChecked = Config.Logging;
    }

    private void LogToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Log.Enabled = LogToggle.IsChecked == true;
        Config.Logging = Log.Enabled;
        Config.Save();
        Log.Info(Log.Enabled ? "Логирование включено" : "Логирование выключено");
    }

    /// <summary>Перестроить карточки элементов и статус под новый язык.</summary>
    private void RebuildLocalizedUi() => BuildElementRows();

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        var lang = LangBox.SelectedIndex == 1 ? "en" : "ru";
        Config.Language = lang;
        Config.Save();
        Loc.SetLang(lang);
    }

    // ---------- Мониторинг: комбинируемые элементы ----------

    private static readonly string[] MetricNames = { "CPU", "GPU", "RAM", "VRAM" };
    private List<FontFamily>? _fontFamilies;

    private List<FontFamily> FontFamilies
    {
        get
        {
            if (_fontFamilies != null) return _fontFamilies;
            var l = new List<FontFamily> { new FontFamily("Segoe UI") };
            foreach (var f in Fonts.SystemFontFamilies) l.Add(f);
            return _fontFamilies = l;
        }
    }

    /// <summary>Строки настроек для каждого элемента списка Gauges.</summary>
    private void BuildElementRows()
    {
        ElementsHost.Children.Clear();
        foreach (var g in Config.Gauges)
            ElementsHost.Children.Add(MakeElementRow(g));
        BuildChips();
    }

    private UIElement MakeElementRow(GaugeSettings g)
    {
        var frame = new CyberFrame { Accent = DashboardRenderer.ParseColor(g.Color, Colors.Cyan) };
        frame.SetValue(CyberFrame.GroupProperty, "Мониторинг");
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        for (int c = 0; c < 6; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Set(Control c, int row, int col)
        {
            Grid.SetRow(c, row); Grid.SetColumn(c, col); grid.Children.Add(c);
        }

        var enabled = new CheckBox { IsChecked = g.Enabled, Content = Loc.T("Показ."), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        enabled.Checked += (_, _) => { g.Enabled = true; SaveGauge(g); };
        enabled.Unchecked += (_, _) => { g.Enabled = false; SaveGauge(g); };
        Set(enabled, 0, 0);

        var metric = new ComboBox { ItemsSource = MetricNames, SelectedItem = MetricNames.Contains(g.Metric) ? g.Metric : "CPU", Width = 70, Margin = new Thickness(0, 0, 4, 0) };
        metric.SelectionChanged += (_, _) => { if (metric.SelectedItem is string m) { g.Metric = m; SaveGauge(g); } };
        Set(metric, 0, 1);

        var style = new ComboBox { Width = 120, Margin = new Thickness(0, 0, 4, 0) };
        foreach (var s in DashboardRenderer.StyleNames) style.Items.Add(Loc.T(s));
        style.SelectedIndex = Math.Clamp(g.Style, 0, DashboardRenderer.StyleNames.Length - 1);
        style.SelectionChanged += (_, _) => { g.Style = Math.Max(0, style.SelectedIndex); SaveGauge(g); };
        Set(style, 0, 2);

        var noText = new CheckBox { IsChecked = g.HideText, Content = Loc.T("без текста"), ToolTip = Loc.T("Рисовать только форму шкалы, без цифр и подписи"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        noText.Checked += (_, _) => { g.HideText = true; SaveGauge(g); };
        noText.Unchecked += (_, _) => { g.HideText = false; SaveGauge(g); };
        Set(noText, 0, 3);

        var del = new Button { Content = "✕", ToolTip = Loc.T("Удалить элемент"), Padding = new Thickness(6, 2, 6, 2) };
        del.Click += (_, _) => { Config.Gauges.Remove(g); Config.Save(); BuildElementRows(); _controller.Refresh(); };
        Set(del, 0, 5);

        var color = new ComboBox { Width = 110, Margin = new Thickness(0, 2, 4, 0) };
        foreach (var (hex, name) in ColorPresets) color.Items.Add(new ComboBoxItem { Content = $"{Loc.T(name)} ({hex})" });
        SelectColor(color, g.Color);
        color.SelectionChanged += (_, _) =>
        {
            g.Color = GetColor(color);
            frame.Accent = DashboardRenderer.ParseColor(g.Color, Colors.Cyan);
            SaveGauge(g);
        };
        Set(color, 1, 0);

        var temp = new CheckBox { IsChecked = g.ShowTemp, Content = "t°", ToolTip = Loc.T("Температура"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        temp.Checked += (_, _) => { g.ShowTemp = true; SaveGauge(g); };
        temp.Unchecked += (_, _) => { g.ShowTemp = false; SaveGauge(g); };
        Set(temp, 1, 1);

        // Фиксированная ширина: Auto-колонка под требуемую ширину имени шрифта
        // («UNDERGROUND(FONT BY LYAJKA)' и т.п.) раскрывала сетку и выталкивала
        // ✕ удаления за рамку карточки. Раскрывающийся список — шире (MinWidth).
        var font = new ComboBox { Width = 120, Margin = new Thickness(0, 2, 0, 0), ItemTemplate = (DataTemplate)FindResource("FontPreviewTemplate"), ToolTip = g.Font };
        font.ItemsSource = FontFamilies;
        font.SelectedItem = FontFamilies.FirstOrDefault(f => string.Equals(f.Source, g.Font, StringComparison.OrdinalIgnoreCase)) ?? FontFamilies[0];
        font.SelectionChanged += (_, _) => { if (font.SelectedItem is FontFamily f) { g.Font = f.Source; font.ToolTip = f.Source; SaveGauge(g); } };
        font.DropDownOpened += (_, _) =>
        {
            if (font.Template.FindName("PART_Popup", font) is System.Windows.Controls.Primitives.Popup popup)
                popup.MinWidth = 280;
        };
        Set(font, 1, 2);

        // третья строка: интенсивность / яркость / размер
        var tune = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        Slider MkSlider(double min, double max, double val, string tip, Action<double> apply)
        {
            var s = new Slider
            {
                Minimum = min, Maximum = max, Value = val, Width = 90,
                Margin = new Thickness(0, 0, 10, 0), ToolTip = tip,
                VerticalAlignment = VerticalAlignment.Center,
            };
            s.ValueChanged += (_, e) => { if (e.OriginalSource is Slider) apply(Math.Round(e.NewValue)); };
            return s;
        }
        TextBlock MkLabel(string t) => new TextBlock
        {
            Text = t,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9E)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        tune.Children.Add(MkLabel(Loc.T("интенс.")));
        tune.Children.Add(MkSlider(0, 100, Math.Clamp(g.FillOpacity, 0, 100), Loc.T("Интенсивность заправки шкалы (прозрачность)"), v => { g.FillOpacity = (int)v; SaveGauge(g); }));
        tune.Children.Add(MkLabel(Loc.T("яркость")));
        tune.Children.Add(MkSlider(0, 200, Math.Clamp(g.Brightness, 0, 200), Loc.T("Яркость цвета шкалы"), v => { g.Brightness = (int)v; SaveGauge(g); }));
        tune.Children.Add(MkLabel(Loc.T("размер")));
        tune.Children.Add(MkSlider(50, 150, Math.Clamp(g.Scale, 50, 150), Loc.T("Размер шкалы, % от базового"), v => { g.Scale = (int)v; SaveGauge(g); }));
        Grid.SetRow(tune, 2); Grid.SetColumn(tune, 0); Grid.SetColumnSpan(tune, 6);
        grid.Children.Add(tune);

        frame.Child = grid;
        return frame;
    }

    private void SaveGauge(GaugeSettings g)
    {
        Config.Save();
        BuildChips();
        _controller.Refresh();
    }

    private void SelectColor(ComboBox box, string hex)
    {
        for (int i = 0; i < ColorPresets.Length; i++)
        {
            if (string.Equals(ColorPresets[i].Hex, hex, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedIndex = i;
                return;
            }
        }
        box.SelectedIndex = 0;
    }

    private string GetColor(ComboBox box)
    {
        int i = box.SelectedIndex;
        return i >= 0 && i < ColorPresets.Length ? ColorPresets[i].Hex : "#FFFFFF";
    }

    private void AddElement_Click(object sender, RoutedEventArgs e)
    {
        var g = new GaugeSettings
        {
            Enabled = true,
            Metric = "GPU",
            Style = 2,
            Color = "#35C6FF",
            ShowTemp = true,
            FreeX = 40 + (Config.Gauges.Count % 4) * 80,
            FreeY = 40 + (Config.Gauges.Count / 4) * 80,
        };
        Config.Gauges.Add(g);
        Config.Save();
        BuildElementRows();
        _controller.Refresh();
    }

    // ---------- Раскладка: свободное перетаскивание значков ----------

    // Холст — панель 320x240, уменьшенная в 0.7 раза (224x168): координаты
    // значков хранятся в пикселях панели, UI масштабирует их обратно.
    // Частично за краем панели значок выходить может — для точной подгонки.
    private const double LayoutScale = 0.7;
    private Canvas? _layoutCanvas;
    private readonly Dictionary<Border, GaugeSettings> _chipGauges = new();
    private Border? _dragChip;

    private void BuildChips()
    {
        _chipGauges.Clear();
        var canvas = new Canvas
        {
            Width = DashboardRenderer.PanelW * LayoutScale,
            Height = DashboardRenderer.PanelH * LayoutScale,
            Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0E, 0x12)),
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipToBounds = true,
        };
        _layoutCanvas = canvas;
        LayoutHost.Child = canvas;
        foreach (var g in Config.Gauges)
            MakeChip(g.Metric.Length > 0 ? g.Metric : "?", DashboardRenderer.ParseColor(g.Color, Colors.Orange), g);
    }

    private void MakeChip(string label, Color color, GaugeSettings g)
    {
        var chip = new Border
        {
            Background = new SolidColorBrush(color),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
            Cursor = Cursors.Hand,
            Child = new TextBlock { Text = label, Foreground = Brushes.Black, FontWeight = FontWeights.Bold },
        };
        _chipGauges[chip] = g;
        chip.MouseLeftButtonDown += (_, e) =>
        {
            _dragChip = chip;
            chip.Opacity = 0.6;
            chip.CaptureMouse();
            e.Handled = true;
        };
        chip.MouseMove += (_, e) =>
        {
            if (_dragChip != chip || _layoutCanvas == null) return;
            var p = e.GetPosition(_layoutCanvas);
            // мягкие границы: частично за краем панели можно
            g.FreeX = (int)Math.Round(Math.Clamp(p.X / LayoutScale, -40, DashboardRenderer.PanelW + 40));
            g.FreeY = (int)Math.Round(Math.Clamp(p.Y / LayoutScale, -30, DashboardRenderer.PanelH + 30));
            PlaceChip(chip);
        };
        chip.MouseLeftButtonUp += (_, _) =>
        {
            if (_dragChip != chip) return;
            _dragChip = null;
            chip.Opacity = 1;
            chip.ReleaseMouseCapture();
            Config.Save();
            _controller.Refresh();
        };
        chip.SizeChanged += (_, _) => PlaceChip(chip);
        if (_layoutCanvas != null) _layoutCanvas.Children.Add(chip);
        PlaceChip(chip);
    }

    /// <summary>Ставит чип на холст по FreeX/FreeY (центр в пикселях панели).</summary>
    private void PlaceChip(Border chip)
    {
        if (_layoutCanvas == null || !_chipGauges.TryGetValue(chip, out var g)) return;
        double w = chip.ActualWidth > 0 ? chip.ActualWidth : 56;
        double h = chip.ActualHeight > 0 ? chip.ActualHeight : 24;
        Canvas.SetLeft(chip, g.PX * LayoutScale - w / 2);
        Canvas.SetTop(chip, g.PY * LayoutScale - h / 2);
    }

    /// <summary>Кнопка «Сбросить позицию»: элементы раскладываются
    /// в исходную сетку по строкам (4 в ряд).</summary>
    private void ResetPositions_Click(object sender, RoutedEventArgs e)
    {
        for (int i = 0; i < Config.Gauges.Count; i++)
        {
            Config.Gauges[i].FreeX = 40 + (i % 4) * 80;
            Config.Gauges[i].FreeY = 40 + (i / 4) * 80;
        }
        Config.Save();
        foreach (var chip in _chipGauges.Keys) PlaceChip(chip);
        _controller.Refresh();
    }

    // ---------- Live-значения ----------

    private void UpdateLiveValues()
    {
        var cpu = _controller.LastCpu;
        var gpu = _controller.LastGpu;
        var ram = _controller.LastRam;
        CpuLiveValue.Text = cpu.UsagePercent >= 0
            ? $"{cpu.UsagePercent}%{(cpu.Temperature >= 0 ? $" · {cpu.Temperature}°C" : "")}"
            : "—";
        GpuLiveValue.Text = gpu.UsagePercent >= 0
            ? $"{gpu.UsagePercent}%{(gpu.Temperature >= 0 ? $" · {gpu.Temperature}°C" : "")}"
            : "—";
        RamLiveValue.Text = ram.UsagePercent >= 0 ? $"{ram.UsagePercent}%" : "—";
        CpuInfoText.Text = string.IsNullOrEmpty(cpu.Name) ? "" : $"CPU: {ShortName(cpu.Name)}";
        GpuInfoText.Text = string.IsNullOrEmpty(gpu.Name) ? "" : $"GPU: {ShortName(gpu.Name)}";
        RamInfoText.Text = ram.TotalMb > 0 ? $"RAM: {ram.UsedMb}/{ram.TotalMb} {Loc.T("МБ")}" : "";
    }

    private static string ShortName(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 2 ? string.Join(' ', parts.Take(2)) : name;
    }

    // ---------- Обработчики ----------

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Config.Mode = ModeStatic.IsChecked == true ? "static"
                    : ModeMedia.IsChecked == true ? "media" : "dashboard";
        Config.Save();
        _controller.ApplyMode();
    }

    private void Overlay_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Config.Overlay = OverlayCheck.IsChecked == true;
        Config.Save();
        _controller.Refresh();
    }

    private int _brightPending = -1;
    private DispatcherTimer? _brightTimer;

    private void Brightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        int v = (int)BrightnessSlider.Value;
        BrightnessValue.Text = v.ToString();
        Config.Brightness = v;
        Config.Save();
        _brightPending = v;
        _brightTimer?.Start();
    }

    private void Quality_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        int v = (int)QualitySlider.Value;
        QualityValue.Text = v.ToString();
        Config.JpegQuality = v;
        Config.Save();
        _controller.Refresh();
    }

    private void Rotation_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        Config.Rotation = Math.Max(0, RotationBox.SelectedIndex);
        Config.Save();
        _controller.ApplyRotation();
    }

    private void RefreshPortList()
    {
        var current = ComPortBox.SelectedIndex;
        ComPortBox.Items.Clear();
        ComPortBox.Items.Add("Авто");
        foreach (var p in System.IO.Ports.SerialPort.GetPortNames())
            ComPortBox.Items.Add(p);
        if (Config.ComPort != "auto")
        {
            int idx = -1;
            for (int i = 0; i < ComPortBox.Items.Count; i++)
                if ((string)ComPortBox.Items[i] == Config.ComPort) idx = i;
            ComPortBox.SelectedIndex = idx >= 0 ? idx : 0;
        }
        else ComPortBox.SelectedIndex = 0;
    }

    private void ComPort_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        string sel = ComPortBox.SelectedItem as string ?? "Авто";
        Config.ComPort = sel == "Авто" ? "auto" : sel;
        Config.Save();
        _ = _controller.ReconnectAsyncPublic();
    }

    private void FindPort_Click(object sender, RoutedEventArgs e)
    {
        RefreshPortList();
        Config.ComPort = "auto";
        _ = _controller.ReconnectAsyncPublic();
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog();
        if (Directory.Exists(Config.Media.Folder)) dlg.SelectedPath = Config.Media.Folder;
        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
        {
            MediaFolderBox.Text = dlg.SelectedPath;
            MediaFolder_Changed(MediaFolderBox, new RoutedEventArgs());
        }
    }

    private void MediaFolder_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var folder = MediaFolderBox.Text.Trim();
        if (string.Equals(folder, Config.Media.Folder, StringComparison.OrdinalIgnoreCase)) return;
        _controller.SetMediaFolder(folder);
    }

    private void BrowseStatic_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = Loc.T("Медиа и видео|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.mp4;*.mkv;*.webm;*.avi;*.mov|Все файлы|*.*")
        };
        var initFile = Config.ResolvePath(Config.Media.StaticFile);
        if (File.Exists(initFile)) dlg.FileName = initFile;
        if (dlg.ShowDialog(this) == true)
        {
            StaticFileBox.Text = dlg.FileName;
            StaticFile_Changed(StaticFileBox, new RoutedEventArgs());
        }
    }

    private void StaticFile_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var file = StaticFileBox.Text.Trim();
        if (string.Equals(file, Config.Media.StaticFile, StringComparison.OrdinalIgnoreCase)) return;
        _controller.SetStaticFile(file);
    }

    private void MediaInterval_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        int idx = MediaIntervalBox.SelectedIndex;
        Config.Media.IntervalSec = idx >= 0 ? IntervalValues[idx] : 10;
        Config.Save();
        _controller.ApplyMode();
    }

    private void MediaOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Config.Media.Shuffle = MediaShuffle.IsChecked == true;
        Config.Save();
        _controller.ApplyMode();
    }

    private void CropWindow_Click(object sender, RoutedEventArgs e)
    {
        var initialFile = Config.ResolvePath(Config.Media.StaticFile);
        string? initial = File.Exists(initialFile) ? initialFile : null;
        var win = new MediaCropWindow(Config, initial) { Owner = this };
        win.Saved += () =>
        {
            Config.Save();
            _controller.ApplyMode();
            _controller.Refresh();
        };
        win.ShowDialog();
    }

    private void UseOptimizedFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = Config.GetOptimizedDir();
        try { Directory.CreateDirectory(dir); } catch { }
        Config.Media.Folder = dir;
        Config.Save();
        MediaFolderBox.Text = dir;
        _controller.ApplyMode();
    }

    // ---------- Пресеты ----------

    private void InitPresetBox()
    {
        PresetBox.Items.Clear();
        foreach (var p in Config.Presets) PresetBox.Items.Add(p.Name);
        if (PresetBox.Items.Count > 0) PresetBox.SelectedIndex = 0;
    }

    private string? SelectedPresetName => PresetBox.SelectedItem as string;

    private void PresetSave_Click(object sender, RoutedEventArgs e)
    {
        string name = SelectedPresetName ?? "";
        if (string.IsNullOrWhiteSpace(name)) name = $"Пресет {Config.Presets.Count + 1}";
        var existing = Config.Presets.FirstOrDefault(p => p.Name == name);
        if (existing != null) existing.Data = Config.Snapshot();
        else Config.Presets.Add(new Preset { Name = name, Data = Config.Snapshot() });
        Config.Save();
        InitPresetBox();
        PresetBox.SelectedItem = name;
    }

    private void PresetUpdate_Click(object sender, RoutedEventArgs e)
    {
        var name = SelectedPresetName;
        if (name == null) return;
        var p = Config.Presets.FirstOrDefault(x => x.Name == name);
        if (p != null) { p.Data = Config.Snapshot(); Config.Save(); }
    }

    private void PresetLoad_Click(object sender, RoutedEventArgs e)
    {
        var name = SelectedPresetName;
        if (name == null) return;
        var p = Config.Presets.FirstOrDefault(x => x.Name == name);
        if (p == null) return;
        if (Config.ApplySnapshot(p.Data))
        {
            Config.Save();
            _initializing = true;
            InitControls();
            _initializing = false;
            _controller.ApplyMode();
            _controller.Refresh();
        }
    }

    private void PresetDelete_Click(object sender, RoutedEventArgs e)
    {
        var name = SelectedPresetName;
        if (name == null) return;
        Config.Presets.RemoveAll(p => p.Name == name);
        Config.Save();
        InitPresetBox();
    }

    private void PresetBox_Changed(object sender, SelectionChangedEventArgs e) { }

    // ---------- Автозапуск ----------

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "AstroBeeXScreen";

    private static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return key?.GetValue(RunValueName) != null;
        }
        catch { return false; }
    }

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (key == null) return;
            if (AutoStartCheck.IsChecked == true)
            {
                string exe = Environment.ProcessPath ?? "";
                key.SetValue(RunValueName, $"\"{exe}\" /tray");
                Config.StartWithWindows = true;
            }
            else
            {
                key.DeleteValue(RunValueName, false);
                Config.StartWithWindows = false;
            }
            Config.Save();
        }
        catch { }
    }

    // ---------- Кнопки ----------

    public void HideToTray() => Hide();

    public void OpenCropWindow()
    {
        Log.Info("UI: открытие окна конвертации");
        CropWindow_Click(this, new RoutedEventArgs());
        Log.Info("UI: окно конвертации закрыто");
    }

    private void MinimizeToTray_Click(object sender, RoutedEventArgs e) => Hide();

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        _allowClose = true;
        Close();
        ((App)Application.Current).ExitApp();
    }

    /// <summary>Гиперссылка, открывающая URL в браузере по умолчанию.</summary>
    private static Hyperlink MakeLink(string text, string url)
    {
        var h = new Hyperlink(new Run(text))
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA)),
            FontWeight = FontWeights.Bold,
        };
        h.RequestNavigate += (_, ev) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ev.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch { /* браузер недоступен — молча игнорируем */ }
        };
        return h;
    }

    private void InfoLink_Click(object sender, MouseButtonEventArgs e)
    {
        var about = new Window
        {
            Title = Loc.T("Информация"),
            Width = 430,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(0x12, 0x16, 0x1C)),
            ShowInTaskbar = false,
        };

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };

        void Add(string text, double size, Brush? color, bool bold = false, Thickness? margin = null)
        {
            panel.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = size,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Foreground = color ?? new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xDA)),
                TextWrapping = TextWrapping.Wrap,
                Margin = margin ?? new Thickness(0, 0, 0, 8),
            });
        }

        Add("AstroBeeX Screen", 17, new SolidColorBrush(Color.FromRgb(0x35, 0xC6, 0xFF)), true, new Thickness(0, 0, 0, 4));
        Add(Loc.T("экран кулера"), 12, new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9E)), false, new Thickness(0, 0, 0, 12));
        Add(Loc.T("Лёгкая программа для вывода картинок, GIF и видео, а также метрик ") +
            Loc.T("CPU / GPU / RAM / VRAM на экранчик кулера (Jungle Leopard Astroshel V2G, ") +
            Loc.T("подключение по USB). Альтернатива оригинальной JungleLeopard: свой конвертер ") +
            Loc.T("медиа, пресеты, киберпанк-интерфейс настроек."),
            12, new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xDA)));
        Add(Loc.T("Версия 1.0.0"), 11, new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9E)), false, new Thickness(0, 4, 0, 12));

        var authorLine = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        authorLine.Inlines.Add(new Run(Loc.T("Автор: ")) { Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xDA)) });
        authorLine.Inlines.Add(MakeLink("Stalkeork", "https://github.com/Stalkeork"));
        panel.Children.Add(authorLine);

        var modelLine = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
        modelLine.Inlines.Add(MakeLink("qwen4 35b a3b", "https://huggingface.co/Qwen/Qwen4-35B-A3B"));
        modelLine.Inlines.Add(new Run(Loc.T(" — локальная модель")) { Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9E)) });
        panel.Children.Add(modelLine);

        var closeBtn = new Button { Content = Loc.T("Закрыть"), Padding = new Thickness(16, 4, 16, 4), HorizontalAlignment = HorizontalAlignment.Right };
        closeBtn.Click += (_, _) => about.Close();
        panel.Children.Add(closeBtn);

        about.Content = panel;
        about.ShowDialog();
    }
}