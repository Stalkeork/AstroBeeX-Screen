using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AstroBeeXScreen;

/// <summary>
/// Оркестратор: подключение к экрану, рендер кадров, отправка, таймеры.
/// Дисков не касается: метрики через WMI/NVML/LHM/GlobalMemoryStatusEx, кадры в памяти.
/// </summary>
public sealed class ScreenController : IDisposable
{
    public AppConfig Config { get; }
    private readonly Lcd _lcd = new();
    private readonly MetricsCollector _metrics = new();
    private readonly MediaSource _media = new();

    private DispatcherTimer? _dashboardTimer;   // опрос метрик + рендер
    private CancellationTokenSource? _animCts;  // цикл покадровой анимации
    private Task? _animLoop;
    private DispatcherTimer? _slideshowTimer;   // смена картинок (режим media)
    private System.Threading.Timer? _reconnectTimer;
    private System.Threading.Timer? _keepAliveTimer;

    // Состояние
    private CpuMetrics _lastCpu = new();
    private GpuMetrics _lastGpu = new();
    private RamMetrics _lastRam = new();
    private string _lastSignature = "";
    private byte[]? _lastJpeg;
    private DateTime _lastSendTime = DateTime.MinValue;
    private CancellationTokenSource? _cts;

    public event Action<string>? StatusChanged;      // текст статуса
    public event Action<BitmapSource>? FrameShown;  // для превью
    public event Action<bool>? ConnectionChanged;

    public bool IsConnected => _lcd.IsOpen;
    public MetricsCollector Metrics => _metrics;
    public CpuMetrics LastCpu => _lastCpu;
    public GpuMetrics LastGpu => _lastGpu;
    public RamMetrics LastRam => _lastRam;

    public ScreenController(AppConfig config)
    {
        Config = config;
        _ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        // повышаем разрешение системного таймера до ~1 мс: DispatcherTimer с
        // интервалом 16–17 fps-кадров иначе квантуется до 15,6 мс
        timeBeginPeriod(1);
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint ms);

    private readonly System.Windows.Threading.Dispatcher _ui;

    public void Start()
    {
        _cts = new CancellationTokenSource();

        _dashboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _dashboardTimer.Tick += async (_, _) => await DashboardTickAsync();

        _slideshowTimer = new DispatcherTimer();
        _slideshowTimer.Tick += (_, _) => AdvanceSlideshow();

        _reconnectTimer = new System.Threading.Timer(async _ => await ReconnectAsync(), null,
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5));

        _keepAliveTimer = new System.Threading.Timer(_ => KeepAlive(), null,
            TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(45));

        ApplyMode();
        ConnectAsync();
    }

    // ---------- подключение ----------

    private volatile bool _screenReady;
    private int _connecting;

    private async Task ConnectAsync()
    {
        if (Interlocked.Exchange(ref _connecting, 1) == 1) return;
        try
        {
            StatusChanged?.Invoke(Loc.T("Подключение к экрану…"));
            string? port = null;
            await Task.Run(() =>
            {
                if (Config.ComPort != "auto")
                {
                    if (_lcd.TryConnect(Config.ComPort)) port = Config.ComPort;
                }
                else
                {
                    // Поиск на временном экземпляре, чтобы основной не держал лишний порт
                    string? found;
                    using (var detector = new Lcd())
                    {
                        found = detector.AutoDetect();
                    }
                    if (found != null && _lcd.TryConnect(found)) port = found;
                }
            });
            _screenReady = port != null && _lcd.IsOpen;
            await OnConnectionResult();
        }
        finally
        {
            Interlocked.Exchange(ref _connecting, 0);
        }
    }

    private async Task ReconnectAsync()
    {
        if (_lcd.IsOpen || Volatile.Read(ref _connecting) == 1) return;
        // таймер живёт в пуле потоков; рендер WPF требует UI-поток
        if (!_ui.CheckAccess())
        {
            _ui.BeginInvoke(async () => await ReconnectAsync());
            return;
        }
        await ConnectAsync();
    }

    private async Task OnConnectionResult()
    {
        if (_screenReady)
        {
            Log.Info($"LCD: статус — подключено {_lcd.PortName}, яркость={_lcd.DeviceBrightness}, угол={_lcd.DeviceAngle}");
            StatusChanged?.Invoke((Loc.IsEn ? $"Connected: {_lcd.PortName} @115200" : $"Подключено: {_lcd.PortName} @115200") +
                (_lcd.Firmware.Length > 0 ? $" · { _lcd.Firmware}" : ""));
            ConnectionChanged?.Invoke(true);
            // Яркость — на устройство. Угол устройства нормализуем в 0:
            // поворот панели компенсируется на стороне ПК.
            if (Config.Brightness != _lcd.DeviceBrightness)
                await Task.Run(() => _lcd.SetBrightness(Config.Brightness));
            if (_lcd.DeviceAngle != 0)
                await Task.Run(() => _lcd.SetAngle(0));
            _lastSignature = "";
            await RenderAndSendAsync(force: true);
        }
        else
        {
            Log.Info("LCD: экран не найден, повторное подключение через 5 с");
            StatusChanged?.Invoke(Loc.T("Экран не найден. Повтор через 5 секунд…"));
            ConnectionChanged?.Invoke(false);
        }
    }

    // ---------- мониторинг ----------

    private async Task DashboardTickAsync()
    {
        // чтение LHM/WMI может занимать десятки миллисекунд — держим его вне UI-потока,
        // иначе раз в секунду UI-поток «подвисает» и это видно как статтер на экранчике
        var (cpu, gpu, ram) = await Task.Run(() =>
            (_metrics.ReadCpu(), _metrics.ReadGpu(), _metrics.ReadRam()));
        _lastCpu = cpu;
        _lastGpu = gpu;
        _lastRam = ram;
        await RenderAndSendAsync(force: false);
    }

    private async Task RenderAndSendAsync(bool force)
    {
        if (!_screenReady) return;
        var media = _media.Current;
        if (Config.Mode != "dashboard" && media == null) return;
        int wireQuality = Config.Mode == "dashboard"
            ? Config.JpegQuality
            : Math.Min(Config.JpegQuality, 80);

        // сигнатура кадра: всё, от чего зависит картинка на экранчике
        string sig;
        if (Config.Mode == "dashboard")
            sig = $"d{_lastCpu.UsagePercent}/{_lastCpu.Temperature}/{_lastGpu.UsagePercent}/{_lastGpu.Temperature}/{_lastRam.UsagePercent}/{Config.Rotation}/{wireQuality}";
        else if (Config.Overlay)
            sig = $"o{_lastCpu.UsagePercent}/{_lastCpu.Temperature}/{_lastGpu.UsagePercent}/{_lastGpu.Temperature}/{_lastRam.UsagePercent}/{media.Source}/{_media.CurrentIndex}/{Config.Rotation}/{wireQuality}";
        else
            sig = $"m{media.Source}/{_media.CurrentIndex}/{Config.Rotation}/{wireQuality}";

        if (!force && sig == _lastSignature)
        {
            if (_lastView != null) ShowPreview(_lastView);
            return;
        }
        _lastSignature = sig;

        // не копим очереди отправки: если кадр ещё уходит — пропускаем этот
        if (Interlocked.Exchange(ref _sending, 1) == 1) return;
        try
        {
            if (_jpegCache.TryGetValue(sig, out var ent))
            {
                // зацикленная анимация: кадр уже кодировался — шлём готовые байты
                // без повторного encode и RTB (экономия CPU на каждом тике)
                ShowPreview(ent.View);
                _lastView = ent.View;
                await SendJpegAsync(ent.Jpeg);
                return;
            }
            BitmapSource frame;
            if (Config.Mode == "dashboard")
                frame = DashboardRenderer.Render(_lastCpu, _lastGpu, _lastRam, Config, null);
            else if (Config.Overlay)
            {
                // совместный режим: метрики поверх медиа-фона
                var bg = FitToCanvas(media!.Bitmap, DashboardRenderer.PanelW, DashboardRenderer.PanelH);
                frame = DashboardRenderer.Render(_lastCpu, _lastGpu, _lastRam, Config, bg);
            }
            else
                frame = media!.Bitmap;

            var rotated = ApplyRotation(frame);
            var jpeg = EncodeJpeg(rotated.Wire, wireQuality);
            if (jpeg == null) return;
            ShowPreview(rotated.View);
            _lastView = rotated.View;
            CachePutJpeg(sig, rotated.View, jpeg);
            await SendJpegAsync(jpeg);
        }
        finally
        {
            Interlocked.Exchange(ref _sending, 0);
        }
    }

    // кодированные кадры для wire (LRU): ключ — сигнатура кадра.
    // Хранит и view (для превью), и jpeg (для отправки) — повторный цикл
    // анимации не кодирует кадры заново.
    private readonly Dictionary<string, (BitmapSource View, byte[] Jpeg)> _jpegCache = new();
    private readonly LinkedList<string> _jpegLru = new();
    private const int JpegCacheMax = 96;
    private BitmapSource? _lastView;

    private void CachePutJpeg(string sig, BitmapSource view, byte[] jpeg)
    {
        if (_jpegCache.ContainsKey(sig)) _jpegLru.Remove(sig);
        _jpegCache[sig] = (view, jpeg);
        _jpegLru.AddFirst(sig);
        while (_jpegLru.Count > JpegCacheMax)
        {
            var old = _jpegLru.Last!.Value;
            _jpegLru.RemoveLast();
            _jpegCache.Remove(old);
        }
    }

    private int _sending;

    private async Task SendJpegAsync(byte[] jpeg)
    {
        _lastJpeg = jpeg;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.Run(() =>
        {
            bool ok = _lcd.SendJpeg(jpeg);
            if (ok) _lastSendTime = DateTime.Now;
            else
            {
                Log.Info($"LCD: кадр не подтверждён (порт открыт: {_lcd.IsOpen})");
                if (!_lcd.IsOpen) ConnectionChanged?.Invoke(false);
            }
        });
        sw.Stop();
        var nowStart = System.DateTime.Now;
        lock (_sendMs)
        {
            if (_prevSendStart != DateTime.MinValue)
                _sendGaps.Add((nowStart - _prevSendStart).TotalMilliseconds);
            _prevSendStart = nowStart;
            _sendMs.Add(sw.Elapsed.TotalMilliseconds);
            _sendKb.Add(jpeg.Length / 1024);
            if (_sendMs.Count >= 40)
            {
                double avg = _sendMs.Average();
                int kb = (int)_sendKb.Average();
                double gAvg = _sendGaps.Count > 0 ? _sendGaps.Average() : 0;
                double gMax = _sendGaps.Count > 0 ? _sendGaps.Max() : 0;
                Log.Info($"LCD: темп ~{(int)(1000 / Math.Max(avg, 1))} fps ({avg:0} мс/кадр, {kb} КБ, разрывы {gAvg:0}/{gMax:0} мс, n=40)");
                _sendMs.Clear(); _sendKb.Clear(); _sendGaps.Clear();
            }
        }
        if (sw.ElapsedMilliseconds > 400)
            Log.Info($"LCD: отправка кадра {sw.ElapsedMilliseconds} мс (порт), {jpeg.Length / 1024} КБ");
    }

    private readonly System.Collections.Generic.List<double> _sendMs = new();
    private readonly System.Collections.Generic.List<int> _sendKb = new();
    private readonly System.Collections.Generic.List<double> _sendGaps = new();
    private DateTime _prevSendStart = DateTime.MinValue;

    private DateTime _lastPreview = DateTime.MinValue;

    private void ShowPreview(BitmapSource frame)
    {
        // превью должно показывать те же distinct-кадры, что и экранчик:
        // троттл чуть ниже самого быстрого темпа (60 fps = 16 мс на кадр)
        if ((DateTime.Now - _lastPreview).TotalMilliseconds < 14) return;
        _lastPreview = DateTime.Now;
        FrameShown?.Invoke(frame);
    }

    /// <summary>
    /// Подготовка кадра: вписка в пропорции панели (320x240), поворот пользователя
    /// и компенсация поворота устройства (при показе оно доворачивает кадр на 90°).
    /// View — состояние до компенсации (для превью), Wire — то, что уходит на экран.
    /// </summary>
    private (BitmapSource View, BitmapSource Wire) ApplyRotation(BitmapSource src)
    {
        var fitted = FitToCanvas(src, DashboardRenderer.PanelW, DashboardRenderer.PanelH);
        int userAngle = Config.Rotation * 90;
        BitmapSource view = userAngle == 0 ? fitted : Rotate(fitted, userAngle);
        BitmapSource wire = Rotate(view, 90); // устройство компенсирует против часовой
        return (view, wire);
    }

    private static BitmapSource Rotate(BitmapSource src, double angle)
    {
        if (angle == 0) return src;
        var t = new TransformedBitmap(src, new RotateTransform(angle));
        t.Freeze();
        return t;
    }

    /// <summary>Вписывает в холст на чёрном фоне (как BoxPad в оригинале).</summary>
    private static BitmapSource FitToCanvas(BitmapSource src, int w, int h)
    {
        int pw = src.PixelWidth, ph = src.PixelHeight;
        if (pw == w && ph == h) return src;
        double scale = Math.Min((double)w / pw, (double)h / ph);
        int nw = Math.Max(1, (int)Math.Round(pw * scale));
        int nh = Math.Max(1, (int)Math.Round(ph * scale));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
            dc.DrawImage(src, new Rect((w - nw) / 2.0, (h - nh) / 2.0, nw, nh));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private byte[]? EncodeJpeg(BitmapSource source, int? quality = null)
    {
        try
        {
            var encoder = new JpegBitmapEncoder
            {
                QualityLevel = Math.Clamp(quality ?? Config.JpegQuality, 50, 100),
            };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    // ---------- режимы ----------

    public void ApplyMode()
    {
        StopTimers();
        _lastSignature = "";

        // таймер метрик нужен всегда: при overlay он обновляет шкалы поверх медиа
        _dashboardTimer!.Start();

        if (Config.Mode == "dashboard") return;

        if (Config.Mode == "static")
            _media.LoadFile(Config, OnMediaReady);
        else
            _media.LoadFolder(Config, Config.Media.Shuffle, OnMediaReady);
    }

    private void OnMediaReady()
    {
        StartMediaTimers();
        _ = RenderAndSendAsync(force: true);
    }

    private void StartMediaTimers()
    {
        if (_media.IsAnimated)
        {
            StartAnimLoop();
            _animTime = 0;
            _animSource = _media.Source;
            _lastTickTime = DateTime.Now;
        }
        // смена каждые IntervalSec работает и для анимаций: видео/гиф
        // показываются столько же, сколько картинка, потом AdvanceToNext
        // (иначе папка из одного looping-видео никогда не переключалась)
        if (Config.Mode == "media")
        {
            _slideshowTimer!.Stop();
            _slideshowTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(Config.Media.IntervalSec, 2, 3600));
            _slideshowTimer.Start();
        }
    }

    private void StopTimers()
    {
        _animCts?.Cancel();
        _slideshowTimer?.Stop();
    }

    // Анимации (GIF/видео): таймлайн по задержкам кадров. Тик-цикл — отдельная
    // задача с Task.Delay по минимальной задержке кадров (16–17 мс при 60 fps):
    // DispatcherTimer на 16 мс не тянет (квант ~15,6 мс → реальные 31 мс),
    // а канал отправляет кадр за ~2 мс, так что ограничение — только темп тика.
    // Кадры медленнее таймера дублируются по времени — анимация не спешит.
    private double _animTime;
    private string _animSource = "";
    private DateTime _lastTickTime = DateTime.MinValue;

    /// <summary>Запускает цикл тиков с интервалом = минимальная задержка кадров
    /// текущей анимации (пересчитывается на каждом тике — при смене источника
    /// темп подхватывается сам).</summary>
    private void StartAnimLoop()
    {
        _animCts?.Cancel();
        var ct = _animCts = new CancellationTokenSource();
        _animLoop = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                int ms = Math.Clamp(_media.MinFrameDelayMs, 12, 33);
                try { await Task.Delay(ms, ct.Token); }
                catch (OperationCanceledException) { break; }
                try { _ui.BeginInvoke(new Action(GifTick)); }
                catch { break; }
            }
        });
    }

    private void GifTick()
    {
        if (Config.Mode == "dashboard") return;
        if (!_media.IsAnimated) return;
        var now = DateTime.Now;
        if (_animSource != _media.Source)
        {
            _animSource = _media.Source;
            _animTime = 0;
            _lastTickTime = now;
        }
        double dt = Math.Clamp((now - _lastTickTime).TotalSeconds, 0, 0.5);
        _lastTickTime = now;
        _animTime += dt;
        int idx = _media.FrameIndexAt(_animTime);
        if (idx >= 0 && idx != _media.CurrentIndex) _media.SetIndex(idx);
        _ = RenderAndSendAsync(force: true);
    }

    // Слайдшоу
    private void AdvanceSlideshow()
    {
        if (Config.Mode != "media") return;
        _media.AdvanceToNext(Config.Media.Shuffle, OnMediaReady);
    }

    // Keep-alive: устройство гасит экран, если хост молчит
    private void KeepAlive()
    {
        try
        {
            if (_screenReady && _lastJpeg != null &&
                (DateTime.Now - _lastSendTime).TotalSeconds > 40)
            {
                _lcd.SendJpeg(_lastJpeg);
                _lastSendTime = DateTime.Now;
            }
        }
        catch { }
    }

    // ---------- публичные действия ----------

    public Task ReconnectAsyncPublic() => ReconnectAsync();

    private DateTime _brightLogAt = DateTime.MinValue;
    public void ApplyBrightness(int value)
    {
        if (!_lcd.IsOpen) return;
        bool ok = _lcd.SetBrightness(value);
        // при перетаскивании ползунка ValueChanged летит пачками — логируем
        // результат не чаще раза в секунду, иначе лог захлебывается
        if ((DateTime.Now - _brightLogAt).TotalSeconds >= 1)
        {
            _brightLogAt = DateTime.Now;
            Log.Info(ok ? $"LCD: яркость -> {value} (подтверждено)"
                        : $"LCD: яркость -> {value} (нет подтверждения)");
        }
    }

    public void ApplyRotation()
    {
        Config.Save();
        // Угол устройства не трогаем (всегда 0), поворот выполняется на стороне ПК
        _lastSignature = "";
        _ = RenderAndSendAsync(force: true);
    }

    public void SetMediaFolder(string folder)
    {
        Config.Media.Folder = folder;
        Config.Save();
        ApplyMode();
    }

    public void SetStaticFile(string file)
    {
        Config.Media.StaticFile = file;
        Config.Save();
        ApplyMode();
    }

    public void Refresh()
    {
        _lastSignature = "";
        _ = RenderAndSendAsync(force: true);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _dashboardTimer?.Stop();
        _animCts?.Cancel();
        _slideshowTimer?.Stop();
        _reconnectTimer?.Dispose();
        _keepAliveTimer?.Dispose();
        _lcd.Dispose();
        _metrics.Dispose();
        timeEndPeriod(1);
    }
}