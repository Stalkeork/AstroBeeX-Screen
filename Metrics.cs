using System.Runtime.InteropServices;
using System.Management;

namespace AstroBeeXScreen;

public class CpuMetrics
{
    public int UsagePercent = -1;   // -1 = нет данных
    public int Temperature = -1;    // -1 = нет данных
    public string Name = "";
}

public class GpuMetrics
{
    public int UsagePercent = -1;
    public int Temperature = -1;
    public int MemoryUsedMb = -1;
    public int MemoryTotalMb = -1;
    public string Name = "";
}

public class RamMetrics
{
    public int UsagePercent = -1;
    public long TotalMb = -1;
    public long UsedMb = -1;
}

/// <summary>
/// Сбор метрик CPU/GPU. Не трогает диски: PDH/WMI/NVML/LHM.
/// GPU — через NVML (NVIDIA). CPU/GPU температура — LibreHardwareMonitor,
/// при недоступности — WMI/ACPI-фолбэк.
/// </summary>
public sealed class MetricsCollector : IDisposable
{
    private readonly object _lock = new();

    // --- CPU usage: WMI Win32_Processor.LoadPercentage (локанезависимо) ---
    private ManagementEventWatcher? _cpuWatcher;

    // --- LibreHardwareMonitor ---
    private LibreHardwareMonitor.Hardware.Computer? _computer;
    private bool _lhmReady;
    private readonly List<LibreHardwareMonitor.Hardware.IHardware> _cpus = new();
    private readonly List<LibreHardwareMonitor.Hardware.IHardware> _gpus = new();

    // --- NVML ---
    private bool _nvmlOk;
    private IntPtr _nvmlDev;

    private int _wmiCpuLoad = -1;
    private DateTime _lastWmiPoll = DateTime.MinValue;

    public MetricsCollector()
    {
        TryInitNvml();
        TryInitLhm();
        TryInitWmiCpu();
    }

    private void TryInitNvml()
    {
        try
        {
            if (Nvml.nvmlInit_v2() != 0) return;
            if (Nvml.nvmlDeviceGetHandleByIndex_v2(0, out IntPtr dev) != 0) return;
            _nvmlDev = dev;
            _nvmlOk = true;
            var name = Nvml.nvmlDeviceGetName(_nvmlDev);
            GpuName = string.IsNullOrWhiteSpace(name) ? "NVIDIA GPU" : name.Trim();
        }
        catch { _nvmlOk = false; }
    }

    public string? GpuName { get; private set; }

    private void TryInitLhm()
    {
        try
        {
            var c = new LibreHardwareMonitor.Hardware.Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = false,
                IsStorageEnabled = false, // хранилище не опрашиваем — HDD не будим
                IsMotherboardEnabled = false,
                IsControllerEnabled = false,
                IsNetworkEnabled = false,
                IsBatteryEnabled = false,
            };
            c.Open();
            _computer = c;
            lock (_lock)
            {
                foreach (var h in c.Hardware)
                {
                    if (h.HardwareType == LibreHardwareMonitor.Hardware.HardwareType.Cpu) _cpus.Add(h);
                    else if (h.HardwareType == LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia ||
                             h.HardwareType == LibreHardwareMonitor.Hardware.HardwareType.GpuAmd ||
                             h.HardwareType == LibreHardwareMonitor.Hardware.HardwareType.GpuIntel) _gpus.Add(h);
                }
                _lhmReady = _cpus.Count > 0 || _gpus.Count > 0;
            }
        }
        catch { _lhmReady = false; }
    }

    private void TryInitWmiCpu()
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\cimv2");
            scope.Connect();
            var query = new ObjectQuery("SELECT LoadPercentage, Name FROM Win32_Processor");
            using var searcher = new ManagementObjectSearcher(scope, query);
            using var col = searcher.Get();
            foreach (ManagementObject mo in col)
            using (mo)
            {
                if (mo["LoadPercentage"] != null)
                {
                    _wmiCpuLoad = Convert.ToInt32(mo["LoadPercentage"]);
                    CpuName = mo["Name"]?.ToString() ?? "";
                    break;
                }
            }
        }
        catch { }
    }

    public string CpuName { get; private set; } = "";

    /// <summary>Опрос всех sensors LHM (дёшево, без диска).</summary>
    private void PollLhm()
    {
        if (!_lhmReady || _computer == null) return;
        try
        {
            lock (_lock)
            {
                foreach (var h in _cpus.Concat(_gpus)) h.Update();
            }
        }
        catch { }
    }

    public CpuMetrics ReadCpu()
    {
        var m = new CpuMetrics { Name = CpuName };
        PollLhm();

        // Загрузка: LHM CPU Total, иначе WMI
        lock (_lock)
        {
            if (_cpus.Count > 0)
            {
                var total = _cpus.SelectMany(h => h.Sensors)
                    .FirstOrDefault(s => s.SensorType == LibreHardwareMonitor.Hardware.SensorType.Load && s.Name.Equals("CPU Total", StringComparison.OrdinalIgnoreCase) ||
                               (s.SensorType == LibreHardwareMonitor.Hardware.SensorType.Load && s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase)));
                if (total?.Value is float v && v >= 0) m.UsagePercent = (int)Math.Round(v);
            }
        }
        if (m.UsagePercent < 0 && _wmiCpuLoad >= 0) m.UsagePercent = _wmiCpuLoad;
        if (m.UsagePercent < 0) RefreshWmiCpu();
        if (m.UsagePercent < 0 && _wmiCpuLoad >= 0) m.UsagePercent = _wmiCpuLoad;

        // Температура: LHM (Tctl/Tdie/Core), иначе ACPI thermal zone
        lock (_lock)
        {
            if (_cpus.Count > 0)
            {
                int? t = null;
                foreach (var h in _cpus)
                {
                    var s = h.Sensors
                        .Where(s => s.SensorType == LibreHardwareMonitor.Hardware.SensorType.Temperature)
                        .OrderByDescending(s => s.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ? 2 :
                                          s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                        .FirstOrDefault();
                    if (s?.Value is float v && v > 5) { t = (int)Math.Round(v); break; }
                }
                if (t.HasValue) m.Temperature = t.Value;
            }
        }
        if (m.Temperature < 0) m.Temperature = ReadAcpiTemp();
        return m;
    }

    private void RefreshWmiCpu()
    {
        if ((DateTime.Now - _lastWmiPoll).TotalMilliseconds < 1500) return;
        _lastWmiPoll = DateTime.Now;
        try
        {
            var scope = new ManagementScope(@"\\.\root\cimv2");
            scope.Connect();
            var query = new ObjectQuery("SELECT LoadPercentage FROM Win32_Processor");
            using var searcher = new ManagementObjectSearcher(scope, query);
            using var col = searcher.Get();
            foreach (ManagementObject mo in col)
            using (mo)
            {
                if (mo["LoadPercentage"] != null)
                {
                    _wmiCpuLoad = Convert.ToInt32(mo["LoadPercentage"]);
                    break;
                }
            }
        }
        catch { }
    }

    private int ReadAcpiTemp()
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Connect();
            var query = new ObjectQuery("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var searcher = new ManagementObjectSearcher(scope, query);
            using var col = searcher.Get();
            int best = -1;
            foreach (ManagementObject mo in col)
            using (mo)
            {
                if (mo["CurrentTemperature"] != null)
                {
                    // десятки Кельвина
                    int c = (int)Math.Round(Convert.ToUInt32(mo["CurrentTemperature"]) / 10.0 - 273.15);
                    if (c > 20 && c < 110 && (best < 0 || c > best)) best = c;
                }
            }
            return best;
        }
        catch { return -1; }
    }

    /// <summary>ОЗУ: GlobalMemoryStatusEx — дёшево, без WMI и без диска.</summary>
    public RamMetrics ReadRam()
    {
        var m = new RamMetrics();
        try
        {
            var ms = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref ms))
            {
                m.TotalMb = (long)(ms.ullTotalPhys / (1024 * 1024));
                m.UsedMb = (long)((ms.ullTotalPhys - ms.ullAvailPhys) / (1024 * 1024));
                if (m.TotalMb > 0)
                    m.UsagePercent = (int)Math.Round(100.0 * m.UsedMb / m.TotalMb);
            }
        }
        catch { }
        return m;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    public GpuMetrics ReadGpu()
    {
        var m = new GpuMetrics { Name = GpuName ?? "" };
        PollLhm();

        if (_nvmlOk && _nvmlDev != IntPtr.Zero)
        {
            try
            {
                if (Nvml.nvmlDeviceGetUtilizationRates(_nvmlDev, out var u) == 0)
                    m.UsagePercent = (int)u.Gpu;
                if (Nvml.nvmlDeviceGetTemperature(_nvmlDev, 0, out uint t) == 0)
                    m.Temperature = (int)t;
                if (Nvml.nvmlDeviceGetMemoryInfo(_nvmlDev, out var mem) == 0)
                {
                    m.MemoryUsedMb = (int)(mem.Used / (1024 * 1024));
                    m.MemoryTotalMb = (int)(mem.Total / (1024 * 1024));
                }
            }
            catch { }
        }

        if (m.UsagePercent < 0 || m.Temperature < 0)
        {
            lock (_lock)
            {
                if (_gpus.Count > 0)
                {
                    foreach (var h in _gpus)
                    {
                        if (m.UsagePercent < 0)
                        {
                            var load = h.Sensors.FirstOrDefault(s =>
                                s.SensorType == LibreHardwareMonitor.Hardware.SensorType.Load &&
                                (s.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase)));
                            if (load?.Value is float v) m.UsagePercent = (int)Math.Round(v);
                        }
                        if (m.Temperature < 0)
                        {
                            var temp = h.Sensors.FirstOrDefault(s =>
                                s.SensorType == LibreHardwareMonitor.Hardware.SensorType.Temperature &&
                                (s.Name.Contains("GPU Temperature", StringComparison.OrdinalIgnoreCase) ||
                                 s.Name.Equals("Temperature", StringComparison.OrdinalIgnoreCase)));
                            if (temp?.Value is float tv && tv > 5) m.Temperature = (int)Math.Round(tv);
                        }
                        if (m.UsagePercent >= 0 && m.Temperature >= 0) break;
                    }
                }
            }
        }
        return m;
    }

    public void Dispose()
    {
        try { _computer?.Close(); } catch { }
        try { _cpuWatcher?.Stop(); } catch { }
        if (_nvmlOk) { try { Nvml.nvmlShutdown(); } catch { } }
    }

    private static class Nvml
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Utilization { public uint Gpu; public uint Memory; }

        [StructLayout(LayoutKind.Sequential)]
        public struct Memory
        {
            public ulong Total;
            public ulong Free;
            public ulong Used;
        }

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlInit_v2();

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlShutdown();

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temperature);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory memory);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetName(IntPtr device, System.Text.StringBuilder name, int length);

        public static string nvmlDeviceGetName(IntPtr device)
        {
            var sb = new System.Text.StringBuilder(64);
            nvmlDeviceGetName(device, sb, 64);
            return sb.ToString().TrimEnd('\0');
        }
    }
}