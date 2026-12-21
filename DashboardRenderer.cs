using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AstroScreen;

/// <summary>
/// Рисует кадр монитора CPU/GPU/RAM в пропорциях панели (320x240, горизонтальная).
/// Позиционирование шкал — по сетке 4x3. При overlay фоном служит медиа-кадр.
/// </summary>
public static class DashboardRenderer
{
    public const int PanelW = 320;
    public const int PanelH = 240;
    public const int Cols = 4;
    public const int Rows = 3;

    private static readonly Brush BackgroundBrush = new SolidColorBrush(Color.FromRgb(0x0B, 0x0E, 0x12));
    private static readonly Brush TrackBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x2A, 0x33));
    private static readonly Brush DimBrush = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9E));

    public static Color ParseColor(string hex, Color fallback)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            hex = hex.Trim();
            if (hex.StartsWith('#')) hex = hex[1..];
            if (hex.Length == 6)
            {
                byte r = Convert.ToByte(hex[..2], 16);
                byte g = Convert.ToByte(hex[2..4], 16);
                byte b = Convert.ToByte(hex[4..6], 16);
                return Color.FromRgb(r, g, b);
            }
            if (hex.Length == 8)
            {
                byte a = Convert.ToByte(hex[..2], 16);
                byte r = Convert.ToByte(hex[2..4], 16);
                byte g = Convert.ToByte(hex[4..6], 16);
                byte b = Convert.ToByte(hex[6..8], 16);
                return Color.FromArgb(a, r, g, b);
            }
        }
        catch { }
        return fallback;
    }

    public static BitmapSource Render(CpuMetrics cpu, GpuMetrics gpu, RamMetrics ram, AppConfig cfg,
        BitmapSource? background = null, int width = PanelW, int height = PanelH)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (background != null)
                dc.DrawImage(background, new Rect(0, 0, width, height));
            else
                dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));

            int slot = SlotSize(width, height);

            if (cfg.Cpu.Enabled) DrawGauge(dc, cfg.Cpu, "CPU", cpu.UsagePercent, cpu.Temperature, slot, width, height);
            if (cfg.Gpu.Enabled) DrawGauge(dc, cfg.Gpu, "GPU", gpu.UsagePercent, gpu.Temperature, slot, width, height);
            if (cfg.Ram.Enabled) DrawGauge(dc, cfg.Ram, "RAM", ram.UsagePercent, -1, slot, width, height);
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static int SlotSize(int w, int h)
    {
        return Math.Max(60, Math.Min(w, h) * 100 / 240);
    }

    /// <summary>Центр значка: свободная позиция в пикселях панели (320x240),
    /// отмасштабирована под холст и прижата к краям.</summary>
    private static Point SlotCenter(GaugeSettings g, int slot, int w, int h)
    {
        double cx = g.PX * w / (double)PanelW;
        double cy = g.PY * h / (double)PanelH;
        double half = slot / 2.0 + 4;
        cx = Math.Clamp(cx, half, w - half);
        cy = Math.Clamp(cy, half, h - half);
        return new Point(cx, cy);
    }

    private static void DrawGauge(DrawingContext dc, GaugeSettings g, string label, int usage, int temp,
        int slot, int w, int h)
    {
        var center = SlotCenter(g, slot, w, h);
        var color = ParseColor(g.Color, Colors.White);
        int showTemp = g.ShowTemp ? temp : -2; // -2 = скрыть температуру

        switch (g.Style)
        {
            case 1: DrawBar(dc, center, slot, color, label, usage, showTemp); break;
            case 0: DrawTextOnly(dc, center, slot, color, label, usage, showTemp); break;
            default: DrawRing(dc, center, slot, color, label, usage, showTemp); break;
        }
    }

    // Кольцевая шкала (270°)
    private static void DrawRing(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp)
    {
        double k = slot / 140.0;
        double cx = center.X, cy = center.Y;
        double r = slot / 2 - 14 * k;
        double penW = Math.Max(4, 9 * k);
        var penTrack = new Pen(TrackBrush, penW)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var penValue = new Pen(new SolidColorBrush(color), penW)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        // Дуга от 135° на 270° по часовой
        DrawArc(dc, cx, cy, r, 135, 270, penTrack);
        if (usage >= 0)
        {
            double sweep = 270.0 * Math.Clamp(usage, 0, 100) / 100.0;
            if (sweep > 1) DrawArc(dc, cx, cy, r, 135, sweep, penValue);
        }

        string centerText = usage >= 0 ? $"{usage}%" : "--";
        DrawCentered(dc, centerText, cx, cy - 12 * k, 26 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush);
        DrawCentered(dc, label, cx, cy + 10 * k, 12 * k, FontWeights.SemiBold, DimBrush);
        if (temp >= -1) DrawCentered(dc, temp >= 0 ? $"{temp}°C" : "--°C", cx, cy + 26 * k, 11 * k, FontWeights.Normal, DimBrush);
    }

    // Вертикальная шкала
    private static void DrawBar(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp)
    {
        double k = slot / 140.0;
        double barW = 30 * k, barH = slot - 44 * k;
        double x = center.X - barW / 2;
        double y = center.Y - slot / 2 + 6 * k;

        var track = new RectangleGeometry(new Rect(x, y, barW, barH), 8 * k, 8 * k);
        dc.DrawGeometry(TrackBrush, null, track);

        if (usage >= 0)
        {
            double h = barH * Math.Clamp(usage, 0, 100) / 100.0;
            var fill = new RectangleGeometry(new Rect(x, y + barH - h, barW, h), 8 * k, 8 * k);
            dc.DrawGeometry(new SolidColorBrush(color), null, fill);
        }

        string valueText = usage >= 0 ? $"{usage}%" : "--";
        DrawCentered(dc, valueText, center.X, y + barH + 8 * k, 16 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush);
        DrawCentered(dc, label, center.X, y + barH + 26 * k, 11 * k, FontWeights.SemiBold, DimBrush);
    }

    // Только текст
    private static void DrawTextOnly(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp)
    {
        double k = slot / 140.0;
        string valueText = usage >= 0 ? $"{usage}%" : "--";
        DrawCentered(dc, valueText, center.X, center.Y - 16 * k, 34 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush);
        DrawCentered(dc, label, center.X, center.Y + 12 * k, 13 * k, FontWeights.SemiBold, DimBrush);
        if (temp >= 0)
            DrawCentered(dc, $"{temp}°C", center.X, center.Y + 30 * k, 12 * k, FontWeights.Normal, DimBrush);
    }

    private static void DrawArc(DrawingContext dc, double cx, double cy, double r, double startDeg, double sweepDeg, Pen pen)
    {
        var geo = new StreamGeometry();
        using (var c = geo.Open())
        {
            Point StartPoint(double deg)
            {
                double rad = deg * Math.PI / 180.0;
                return new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
            }
            c.BeginFigure(StartPoint(startDeg), false, false);
            c.ArcTo(StartPoint(startDeg + sweepDeg), new Size(r, r), 0,
                sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private static void DrawCentered(DrawingContext dc, string text, double cx, double cy, double size, FontWeight weight, Brush brush)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size, brush, 1.0);
        dc.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));
    }
}