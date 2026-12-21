using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace AstroScreen;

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
        // Цвета
        foreach (var (hex, name) in ColorPresets)
        {
            CpuColor.Items.Add(new ComboBoxItem { Content = $"{name} ({hex})" });
            GpuColor.Items.Add(new ComboBoxItem { Content = $"{name} ({hex})" });
            RamColor.Items.Add(new ComboBoxItem { Content = $"{name} ({hex})" });
        }

        RefreshPortList();

        ModeDashboard.IsChecked = Config.Mode == "dashboard";
        ModeMedia.IsChecked = Config.Mode == "media";
        ModeStatic.IsChecked = Config.Mode == "static";

        InitGauge(CpuEnabled, CpuTemp, CpuStyle, CpuColor, Config.Cpu);
        InitGauge(GpuEnabled, GpuTemp, GpuStyle, GpuColor, Config.Gpu);
        InitGauge(RamEnabled, null, RamStyle, RamColor, Config.Ram);

        BuildLayoutGrid();

        OverlayCheck.IsChecked = Config.Overlay;

        BrightnessSlider.Value = Math.Clamp(Config.Brightness, 10, 100);
        BrightnessValue.Text = ((int)Config.Brightness).ToString();
        QualitySlider.Value = Math.Clamp(Config.JpegQuality, 50, 100);
        QualityValue.Text = ((int)Config.JpegQuality).ToString();
        RotationBox.SelectedIndex = Math.Clamp(Config.Rotation, 0, 3);

        MediaFolderBox.Text = Config.Media.Folder;
        StaticFileBox.Text = Config.Media.StaticFile;
        MediaIntervalBox.SelectedIndex = Array.FindIndex(IntervalValues, v => v == Config.Media.IntervalSec);
        if (MediaIntervalBox.SelectedIndex < 0) MediaIntervalBox.SelectedIndex = 1;
        MediaShuffle.IsChecked = Config.Media.Shuffle;

        InitPresetBox();
        AutoStartCheck.IsChecked = IsAutoStartEnabled();
    }

    private void InitGauge(CheckBox enabled, CheckBox? temp, ComboBox style,
        ComboBox color, GaugeSettings g)
    {
        enabled.IsChecked = g.Enabled;
        if (temp != null) temp.IsChecked = g.ShowTemp;
        style.SelectedIndex = Math.Clamp(g.Style, 0, 2);
        SelectColor(color, g.Color);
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

    // ---------- Раскладка: перетаскивание по сетке 4x3 ----------

    private readonly Dictionary<Border, GaugeSettings> _chipGauges = new();
    private Border? _dragChip;
    private bool _layoutWired;

    private void BuildLayoutGrid()
    {
        _chipGauges.Clear();

        var ug = new UniformGrid { Rows = DashboardRenderer.Rows, Columns = DashboardRenderer.Cols };
        for (int y = 0; y < DashboardRenderer.Rows; y++)
        for (int x = 0; x < DashboardRenderer.Cols; x++)
        {
            int cx = x, cy = y;
            var cell = new Border
            {
                Background = Brushes.Transparent, // хит-тест
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x2A, 0x33)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(4),
                Tag = (cx, cy),
            };
            cell.MouseEnter += Cell_MouseEnter;
            cell.MouseLeave += Cell_MouseLeave;
            cell.MouseUp += Cell_MouseUp;
            ug.Children.Add(cell);
        }
        LayoutHost.Child = ug;

        if (!_layoutWired)
        {
            _layoutWired = true;
            LayoutHost.MouseUp += (_, _) => { if (_dragChip != null) { _dragChip.Opacity = 1; _dragChip = null; } };
        }

        MakeChip("CPU", Color.FromRgb(0xFF, 0x6B, 0x35), Config.Cpu);
        MakeChip("GPU", Color.FromRgb(0x35, 0xC6, 0xFF), Config.Gpu);
        MakeChip("RAM", Color.FromRgb(0x4A, 0xDE, 0x80), Config.Ram);
    }

    private void MakeChip(string label, Color color, GaugeSettings g)
    {
        var chip = new Border
        {
            Background = new SolidColorBrush(color),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 3, 10, 3),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            Child = new TextBlock { Text = label, Foreground = Brushes.Black, FontWeight = FontWeights.Bold },
        };
        chip.MouseLeftButtonDown += (_, _) => { _dragChip = chip; chip.Opacity = 0.6; };
        _chipGauges[chip] = g;
        var (tx, ty) = FreeCellFor(g.GX, g.GY);
        if (tx != g.GridX || ty != g.GridY) { g.GridX = tx; g.GridY = ty; }
        PlaceChip(chip, tx, ty);
    }

    /// <summary>Ячейка для чипа; если занята — первая свободная.</summary>
    private (int X, int Y) FreeCellFor(int x, int y)
    {
        if (LayoutHost.Child is not UniformGrid ug) return (x, y);
        int idx = y * DashboardRenderer.Cols + x;
        if (idx >= 0 && idx < ug.Children.Count && ug.Children[idx] is Border free && free.Child == null)
            return (x, y);
        for (int i = 0; i < ug.Children.Count; i++)
            if (ug.Children[i] is Border b && b.Child == null)
                return (i % DashboardRenderer.Cols, i / DashboardRenderer.Cols);
        return (x, y);
    }

    private void PlaceChip(Border chip, int x, int y)
    {
        if (LayoutHost.Child is not UniformGrid ug) return;
        foreach (var ch in ug.Children.OfType<Border>())
            if (ch.Child == chip) ch.Child = null;
        if (x < 0 || y < 0 || x >= DashboardRenderer.Cols || y >= DashboardRenderer.Rows) return;
        int idx = y * DashboardRenderer.Cols + x;
        if (idx < ug.Children.Count && ug.Children[idx] is Border cell) cell.Child = chip;
    }

    private (int X, int Y) GetChipCell(Border chip)
    {
        if (LayoutHost.Child is not UniformGrid ug) return (-1, -1);
        foreach (var ch in ug.Children.OfType<Border>())
            if (ch.Child == chip && ch.Tag is (int x, int y)) return (x, y);
        return (-1, -1);
    }

    private void Cell_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_dragChip != null && sender is Border b)
            b.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x2A, 0x38));
    }

    private void Cell_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Border b) b.Background = Brushes.Transparent;
    }

    private void Cell_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var chip = _dragChip;
        if (chip == null) return;
        _dragChip = null;
        chip.Opacity = 1;
        if (sender is not Border target || target.Tag is not (int tx, int ty)) return;
        if (GetChipCell(chip) == (tx, ty)) return; // уже там

        var from = GetChipCell(chip);
        // занятая ячейка — меняем местами
        var other = _chipGauges.Keys.FirstOrDefault(c => c != chip && GetChipCell(c) == (tx, ty));
        if (other != null && from.X >= 0)
        {
            PlaceChip(other, from.X, from.Y);
            ApplyChipPos(other, from.X, from.Y);
        }
        PlaceChip(chip, tx, ty);
        ApplyChipPos(chip, tx, ty);
        Config.Save();
        _controller.Refresh();
    }

    private void ApplyChipPos(Border chip, int x, int y)
    {
        if (!_chipGauges.TryGetValue(chip, out var g)) return;
        g.GridX = x;
        g.GridY = y;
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
        RamInfoText.Text = ram.TotalMb > 0 ? $"RAM: {ram.UsedMb}/{ram.TotalMb} МБ" : "";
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

    private void Cpu_Gauge_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Config.Cpu.Enabled = CpuEnabled.IsChecked == true;
        Config.Cpu.ShowTemp = CpuTemp.IsChecked == true;
        Config.Cpu.Style = Math.Max(0, CpuStyle.SelectedIndex);
        Config.Cpu.Color = GetColor(CpuColor);
        Config.Save();
        _controller.Refresh();
    }

    private void Gpu_Gauge_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Config.Gpu.Enabled = GpuEnabled.IsChecked == true;
        Config.Gpu.ShowTemp = GpuTemp.IsChecked == true;
        Config.Gpu.Style = Math.Max(0, GpuStyle.SelectedIndex);
        Config.Gpu.Color = GetColor(GpuColor);
        Config.Save();
        _controller.Refresh();
    }

    private void Ram_Gauge_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Config.Ram.Enabled = RamEnabled.IsChecked == true;
        Config.Ram.Style = Math.Max(0, RamStyle.SelectedIndex);
        Config.Ram.Color = GetColor(RamColor);
        Config.Save();
        _controller.Refresh();
    }

    private void Overlay_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Config.Overlay = OverlayCheck.IsChecked == true;
        Config.Save();
        _controller.Refresh();
    }

    private void Brightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        int v = (int)BrightnessSlider.Value;
        BrightnessValue.Text = v.ToString();
        Config.Brightness = v;
        Config.Save();
        Task.Run(() => { if (_controller.IsConnected) _controller.ApplyBrightness(v); });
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
            Filter = "Медиа и видео|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.mp4;*.mkv;*.webm;*.avi;*.mov|Все файлы|*.*"
        };
        if (File.Exists(Config.Media.StaticFile)) dlg.FileName = Config.Media.StaticFile;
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
        string? initial = File.Exists(Config.Media.StaticFile) ? Config.Media.StaticFile : null;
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
    private const string RunValueName = "AstroScreen";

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
}