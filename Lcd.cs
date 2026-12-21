using System.IO.Ports;

namespace AstroBeeXScreen;

/// <summary>
/// Протокол LCD Jungle Leopard Astroshel (VID_264A PID_233D, "LCD_V1").
/// Кадр: "dg" + заголовок, JPEG-данные, контрольная сумма (сумма байтов от 0xFFFF).
/// Ответ устройства: 63-байтный кадр "dg" с эхом команды.
/// </summary>
public sealed class Lcd : IDisposable
{
    public const int FrameSize = 320;

    private SerialPort? _port;
    private readonly object _ioLock = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly List<byte> _rx = new();
    private ManualResetEventSlim? _frameWait;
    private byte[]? _lastFrame;

    public string? PortName { get; private set; }
    public int DeviceBrightness { get; private set; } = -1;
    public int DeviceAngle { get; private set; } = -1;
    public string Firmware { get; private set; } = "";
    public bool IsOpen => _port is { IsOpen: true };

    public event Action? Disconnected;

    private ManualResetEventSlim EnsureWait() => _frameWait ??= new ManualResetEventSlim(false);

    private const string ProbeJpegBase64 = "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAFAAUADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD8qqKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP/2Q==";
    private static readonly byte[] ProbeJpeg = Convert.FromBase64String(ProbeJpegBase64);

    public bool TryConnect(string portName, int attempts = 3)
    {
        try
        {
            ClosePort();
            var p = new SerialPort(portName, 115200)
            {
                ReadTimeout = 5000,
                WriteTimeout = 2000,
                ReceivedBytesThreshold = 1,
            };
            p.DataReceived += OnDataReceived;
            p.Open();
            _port = p;
            PortName = portName;
            Thread.Sleep(150);
            try { p.DiscardInBuffer(); } catch { }

            // Устройство засыпает и может проигнорировать первую команду.
            // Схема: хендшейк (будит) -> пробный кадр -> ждём подтверждение; повторы.
            for (int i = 0; i < attempts; i++)
            {
                var hs = new byte[64];
                hs[0] = 0x64; hs[1] = 0x67; hs[3] = 0x40; hs[62] = 0x01; hs[63] = 0x0A;
                try { WriteRaw(hs, 64); } catch { }
                Thread.Sleep(350);
                ClearRx();
                try { _port!.DiscardInBuffer(); } catch { }
                EnsureWait().Reset();

                if (SendJpeg(ProbeJpeg, 1800))
                {
                    Log.Info($"LCD: подключено к {portName} (попытка {i + 1})");
                    return true;
                }
                Log.Info($"LCD: {portName} — нет подтверждения (попытка {i + 1}/{attempts})");
                Thread.Sleep(250);
            }
            Log.Info($"LCD: {portName} — не отвечает");
            ClosePort();
            return false;
        }
        catch (Exception ex)
        {
            Log.Info($"LCD: {portName} — ошибка: {ex.GetType().Name}: {ex.Message}");
            ClosePort();
            return false;
        }
    }

    private void ClearRx()
    {
        lock (_ioLock) _rx.Clear();
    }

    /// <summary>Пробует все доступные COM-порты, находит экран.</summary>
    public string? AutoDetect(IEnumerable<string>? preferred = null)
    {
        var ports = (preferred ?? SerialPort.GetPortNames()).ToArray();
        foreach (var name in ports)
        {
            if (TryConnect(name)) return name;
        }
        return null;
    }

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        try
        {
            var p = _port;
            if (p == null || !p.IsOpen) return;
            int n = p.BytesToRead;
            if (n <= 0) return;
            var buf = new byte[n];
            int read = p.Read(buf, 0, n);
            lock (_ioLock)
            {
                _rx.AddRange(buf.AsSpan(0, read).ToArray());
                PumpFrames();
            }
        }
        catch { /* порт мог закрыться */ }
    }

    private void PumpFrames()
    {
        while (true)
        {
            int idx = -1;
            for (int i = 0; i + 1 < _rx.Count; i++)
            {
                if (_rx[i] == 0x64 && _rx[i + 1] == 0x67) { idx = i; break; }
            }
            if (idx < 0)
            {
                if (_rx.Count > 200) _rx.RemoveRange(0, _rx.Count - 128);
                return;
            }
            if (idx > 0) _rx.RemoveRange(0, idx);
            if (_rx.Count < 63) return;

            var frame = _rx.GetRange(0, 63);
            _rx.RemoveRange(0, 63);
            HandleFrame(frame.ToArray());
        }
    }

    private void HandleFrame(byte[] f)
    {
        int cmd = f[4];
        int result = f[19];
        DeviceBrightness = f[11];
        DeviceAngle = f[12];

        // Версия — самая длинная печатаемая ASCII-строка в кадре
        try
        {
            string best = "";
            string cur = "";
            for (int i = 0; i < f.Length; i++)
            {
                byte b = f[i];
                if (b >= 0x20 && b < 0x7F) cur += (char)b;
                else { if (cur.Length > best.Length) best = cur; cur = ""; }
            }
            if (cur.Length > best.Length) best = cur;
            if (best.Length >= 4 && best.All(c => char.IsLetterOrDigit(c) || c == ' ' || c == '.' || c == '-' || c == '_'))
                Firmware = best;
        }
        catch { }

        _lastFrame = f;
        _frameWait?.Set();
    }

    /// <summary>Отправляет JPEG-кадр и ждёт подтверждение. Возвращает true при успехе.</summary>
    public bool SendJpeg(byte[] jpeg, int ackTimeoutMs = 3000)
    {
        var p = _port;
        if (p == null || !p.IsOpen || jpeg.Length == 0) return false;
        _sendGate.Wait();
        try
        {
            int total = 66 + jpeg.Length;
            var frame = new byte[total];
            frame[0] = 0x64;
            frame[1] = 0x67;
            frame[2] = (byte)((total >> 24) & 0xFF);
            frame[3] = (byte)((total >> 16) & 0xFF);
            frame[4] = 6; // WriteImage
            frame[5] = (byte)((jpeg.Length >> 24) & 0xFF);
            frame[6] = (byte)((jpeg.Length >> 16) & 0xFF);
            frame[7] = (byte)((jpeg.Length >> 8) & 0xFF);
            frame[8] = (byte)(jpeg.Length & 0xFF);
            frame[18] = (byte)((total >> 8) & 0xFF);
            frame[19] = (byte)(total & 0xFF);
            Buffer.BlockCopy(jpeg, 0, frame, 64, jpeg.Length);
            ushort cs = CheckSum(frame, total - 2);
            frame[total - 2] = (byte)((cs >> 8) & 0xFF);
            frame[total - 1] = (byte)(cs & 0xFF);

            EnsureWait().Reset();
            lock (_ioLock)
            {
                try
                {
                    _port!.Write(frame, 0, total);
                }
                catch
                {
                    return false;
                }
            }
            if (!_frameWait!.Wait(ackTimeoutMs)) return false;
            // Подтверждение пришло — считаем успехом факт получения кадра с эхом команды.
            return true;
        }
        finally
        {
            _sendGate.Release();
        }
    }

    public bool SetBrightness(int brightness)
    {
        return SendControl(36, 11, Math.Clamp(brightness, 0, 100));
    }

    public bool SetAngle(int angleIndex) // 0..3 -> 0/90/180/270
    {
        return SendControl(35, 12, Math.Clamp(angleIndex, 0, 3));
    }

    private bool SendControl(int cmd, int valueOffset, int value)
    {
        var p = _port;
        if (p == null || !p.IsOpen) return false;
        _sendGate.Wait();
        try
        {
            var arr = new byte[64];
            arr[0] = 0x64;
            arr[1] = 0x67;
            arr[3] = 0x40;
            arr[4] = (byte)cmd;
            arr[valueOffset] = (byte)value;
            ushort cs = CheckSum(arr, 62);
            arr[62] = (byte)((cs >> 8) & 0xFF);
            arr[63] = (byte)(cs & 0xFF);
            EnsureWait().Reset();
            lock (_ioLock)
            {
                try { _port!.Write(arr, 0, 64); }
                catch { return false; }
            }
            return _frameWait!.Wait(2000);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private void WriteRaw(byte[] data, int len)
    {
        lock (_ioLock)
        {
            _port!.Write(data, 0, len);
        }
    }

    public static ushort CheckSum(byte[] src, int len)
    {
        ushort sum = ushort.MaxValue;
        for (int i = 0; i < len && i < src.Length; i++) sum += src[i];
        return sum;
    }

    public void ClosePort()
    {
        var p = _port;
        if (p != null) Log.Info("LCD: ClosePort вызван");
        _port = null;
        PortName = null;
        if (p != null)
        {
            try
            {
                p.DataReceived -= OnDataReceived;
                p.Close();
                p.Dispose();
            }
            catch { }
        }
    }

    public void Dispose()
    {
        ClosePort();
        _frameWait?.Dispose();
    }
}