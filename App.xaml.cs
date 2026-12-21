using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinForms = System.Windows.Forms;

namespace AstroBeeXScreen;

public partial class App : Application
{
    private static Mutex? _mutex;
    private WinForms.NotifyIcon? _tray;
    private WinForms.ToolStripMenuItem? _trayOpenItem;
    private WinForms.ToolStripMenuItem? _trayQuitItem;
    private MainWindow? _main;
    public ScreenController Controller { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, "AstroBeeXScreen_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            // уже запущен — показать существующее окно невозможно из другого процесса, просто выходим
            Shutdown();
            return;
        }

        var config = AppConfig.Load();
        Loc.Lang = config.Language == "en" ? "en" : "ru";
        Controller = new ScreenController(config);

        if (e.Args.Contains("--test", StringComparer.OrdinalIgnoreCase))
        {
            RunTest(config);
            return;
        }

        if (e.Args.Contains("--render", StringComparer.OrdinalIgnoreCase))
        {
            RenderPreviewPng(config);
            return;
        }

        _main = new MainWindow(Controller);
        _main.Show();

        if (e.Args.Contains("/tray", StringComparer.OrdinalIgnoreCase))
            _main.HideToTray();

        if (e.Args.Contains("--crop", StringComparer.OrdinalIgnoreCase))
            _main.OpenCropWindow();

        InitTray();
    }

    private void RenderPreviewPng(AppConfig config)
    {
        try
        {
            var cpu = new CpuMetrics { UsagePercent = 42, Temperature = 63, Name = "AMD Ryzen 9 9900X3D" };
            var gpu = new GpuMetrics { UsagePercent = 77, Temperature = 54, Name = "NVIDIA GeForce RTX 5080" };
            var ram = new RamMetrics { UsagePercent = 58 };
            var bmp = DashboardRenderer.Render(cpu, gpu, ram, config);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(System.IO.Path.Combine(AppContext.BaseDirectory, "preview_test.png"));
            png.Save(fs);
            Console.WriteLine("saved preview_test.png");
        }
        catch (Exception ex) { Console.WriteLine("render error: " + ex); }
        Shutdown();
    }

    private void RunTest(AppConfig config)
    {
        try
        {
            Console.WriteLine("=== AstroBeeXScreen test ===");
            using var m = new MetricsCollector();
            for (int i = 0; i < 3; i++)
            {
                var cpu = m.ReadCpu();
                var gpu = m.ReadGpu();
                Console.WriteLine($"CPU: usage={cpu.UsagePercent}% temp={cpu.Temperature}°C name='{cpu.Name}'");
                Console.WriteLine($"GPU: usage={gpu.UsagePercent}% temp={gpu.Temperature}°C name='{gpu.Name}' mem={gpu.MemoryUsedMb}/{gpu.MemoryTotalMb}MB");
                Thread.Sleep(1200);
            }
            using var lcd = new Lcd();
            string? port = config.ComPort != "auto" ? (lcd.TryConnect(config.ComPort) ? config.ComPort : null) : lcd.AutoDetect();
            if (port == null && config.ComPort != "auto") port = lcd.AutoDetect();
            if (port != null)
            {
                Console.WriteLine($"LCD: подключено к {port}, brightness={lcd.DeviceBrightness}, angle={lcd.DeviceAngle}, fw='{lcd.Firmware}'");
            }
            else
            {
                Console.WriteLine("LCD: не найдено на доступных портах: " +
                    string.Join(", ", System.IO.Ports.SerialPort.GetPortNames()));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("Ошибка: " + ex);
        }
        Shutdown();
    }

    private void InitTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Icon = CreateTrayIcon(),
            Text = Loc.T("AstroBeeX Screen — экран кулера"),
            Visible = true,
        };
        var menu = new WinForms.ContextMenuStrip();
        var open = new WinForms.ToolStripMenuItem(Loc.T("Открыть"));
        open.Click += (_, _) => ShowWindow();
        var quit = new WinForms.ToolStripMenuItem(Loc.T("Выход"));
        quit.Click += (_, _) => ExitApp();
        menu.Items.Add(open);
        menu.Items.Add(quit);
        _trayOpenItem = open;
        _trayQuitItem = quit;
        Loc.Changed += UpdateTrayText;
        _tray.ContextMenuStrip = menu;
        _tray.MouseDoubleClick += (_, _) => ShowWindow();
    }

    /// <summary>Обновить текст трея после смены языка.</summary>
    private void UpdateTrayText()
    {
        if (_tray != null) _tray.Text = Loc.T("AstroBeeX Screen — экран кулера");
        if (_trayOpenItem != null) _trayOpenItem.Text = Loc.T("Открыть");
        if (_trayQuitItem != null) _trayQuitItem.Text = Loc.T("Выход");
    }

    private void ShowWindow()
    {
        if (_main == null) return;
        _main.Show();
        _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void ExitApp()
    {
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        Controller?.Dispose();
        Shutdown();
    }

    /// <summary>Иконка приложения (XaiBeese) из app.ico; фолбэк — системная.</summary>
    private static System.Drawing.Icon CreateTrayIcon()
    {
        try
        {
            return new System.Drawing.Icon(
                System.IO.Path.Combine(AppContext.BaseDirectory, "app.ico"),
                new System.Drawing.Size(32, 32));
        }
        catch
        {
            return System.Drawing.SystemIcons.Application;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        base.OnExit(e);
    }
}