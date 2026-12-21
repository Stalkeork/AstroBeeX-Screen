using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AstroBeeXScreen;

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

            int baseSlot = SlotSize(width, height);

            foreach (var g in cfg.Gauges)
            {
                if (!g.Enabled) continue;
                (int usage, int temp) = g.Metric switch
                {
                    "GPU" => (gpu.UsagePercent, gpu.Temperature),
                    "RAM" => (ram.UsagePercent, -1),
                    "VRAM" => (gpu.MemoryTotalMb > 0 && gpu.MemoryUsedMb >= 0
                                 ? gpu.MemoryUsedMb * 100 / gpu.MemoryTotalMb : -1, -1),
                    _ => (cpu.UsagePercent, cpu.Temperature),
                };
                int slot = (int)(baseSlot * Math.Clamp(g.Scale, 50, 150) / 100.0);
                DrawGauge(dc, g, string.IsNullOrEmpty(g.Metric) ? "CPU" : g.Metric, usage, temp, slot, width, height);
            }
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
    /// отмасштабирована под холст. Жёсткого «внутрь» нет: центр может уйти за
    /// край на треть размера шкалы — элемент ставится вплотную к краю и
    /// частично за ним.</summary>
    private static Point SlotCenter(GaugeSettings g, int slot, int w, int h)
    {
        double cx = g.PX * w / (double)PanelW;
        double cy = g.PY * h / (double)PanelH;
        double over = slot / 3.0;
        cx = Math.Clamp(cx, -over, w + over);
        cy = Math.Clamp(cy, -over, h + over);
        return new Point(cx, cy);
    }

    /// <summary>Названия стилей вывода (индекс = GaugeSettings.Style);
    /// селекторы в главном окне строятся по этому списку.</summary>
    public static readonly string[] StyleNames =
    {
        "Текст", "Шкала", "Кольцо", "Гориз. шкала", "Сегменты", "Сегменты (верт.)",
        "Бейдж", "Кольцо 360", "Термометр",
    };

    /// <summary>Установленный шрифт Windows по имени; фолбэк — Segoe UI.</summary>
    private static FontFamily GetFont(string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
            foreach (var f in Fonts.SystemFontFamilies)
                if (string.Equals(f.Source, name, StringComparison.OrdinalIgnoreCase)) return f;
        return new FontFamily("Segoe UI");
    }

    private static void DrawGauge(DrawingContext dc, GaugeSettings g, string label, int usage, int temp,
        int slot, int w, int h)
    {
        var center = SlotCenter(g, slot, w, h);
        var color = ParseColor(g.Color, Colors.White);
        // яркость пользователя (0..200)
        int b = Math.Clamp(g.Brightness, 0, 200);
        color = Color.FromRgb(
            (byte)Math.Min(255, color.R * b / 100),
            (byte)Math.Min(255, color.G * b / 100),
            (byte)Math.Min(255, color.B * b / 100));
        // интенсивность (прозрачность) заправки шкалы
        byte alpha = (byte)(Math.Clamp(g.FillOpacity, 0, 100) * 255 / 100);
        color = Color.FromArgb(alpha, color.R, color.G, color.B);
        int showTemp = g.ShowTemp ? temp : -2;
        var font = GetFont(g.Font);
        bool text = !g.HideText;
        switch (g.Style)
        {
            case 1: DrawBar(dc, center, slot, color, label, usage, showTemp, font, text); break;
            case 3: DrawHBar(dc, center, slot, color, label, usage, showTemp, font, text); break;
            case 4: DrawSeg(dc, center, slot, color, label, usage, showTemp, font, true, text); break;
            case 5: DrawSeg(dc, center, slot, color, label, usage, showTemp, font, false, text); break;
            case 6: DrawBadge(dc, center, slot, color, label, usage, showTemp, font, text); break;
            case 7: DrawRing360(dc, center, slot, color, label, usage, showTemp, font, text); break;
            case 8: DrawThermo(dc, center, slot, color, label, usage, showTemp, font, text); break;
            case 0: if (text) DrawTextOnly(dc, center, slot, color, label, usage, showTemp, font); break;
            default: DrawRing(dc, center, slot, color, label, usage, showTemp, font, text); break;
        }
    }

    // Кольцевая шкала (270°)
    private static void DrawRing(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp, FontFamily font, bool text)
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

        if (text)
        {
            string centerText = usage >= 0 ? $"{usage}%" : "--";
            DrawCentered(dc, centerText, cx, cy - 12 * k, 26 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush, font);
            DrawCentered(dc, LabelWithTemp(label, temp), cx, cy + 10 * k, 12 * k, FontWeights.SemiBold, DimBrush, font);
        }
    }

    // Вертикальная шкала
    private static void DrawBar(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp, FontFamily font, bool text)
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

        if (text)
        {
            string valueText = usage >= 0 ? $"{usage}%" : "--";
            DrawCentered(dc, valueText, center.X, y + barH + 8 * k, 16 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush, font);
            DrawCentered(dc, LabelWithTemp(label, temp), center.X, y + barH + 26 * k, 11 * k, FontWeights.SemiBold, DimBrush, font);
        }
    }

    // Горизонтальная шкала
    private static void DrawHBar(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp, FontFamily font, bool text)
    {
        double k = slot / 140.0;
        double barW = slot - 16 * k, barH = 22 * k;
        double x = center.X - barW / 2, y = center.Y - barH / 2;
        var track = new RectangleGeometry(new Rect(x, y, barW, barH), 6 * k, 6 * k);
        dc.DrawGeometry(TrackBrush, null, track);
        if (usage >= 0)
        {
            double w2 = barW * Math.Clamp(usage, 0, 100) / 100.0;
            if (w2 > 4 * k)
                dc.DrawGeometry(new SolidColorBrush(color), null, new RectangleGeometry(new Rect(x, y, w2, barH), 6 * k, 6 * k));
        }
        if (text)
        {
            string valueText = usage >= 0 ? $"{usage}%" : "--";
            DrawCentered(dc, valueText, center.X, y - 12 * k, 16 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush, font);
            DrawCentered(dc, LabelWithTemp(label, temp), center.X, y + barH + 12 * k, 11 * k, FontWeights.SemiBold, DimBrush, font);
        }
    }

    // Сегментная шкала (LED-полоска): horizontal — горизонтальная, иначе вертикальная (снизу вверх)
    private static void DrawSeg(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp, FontFamily font, bool horizontal, bool text)
    {
        const int N = 12;
        double k = slot / 140.0;
        int filled = usage >= 0 ? (int)Math.Round(N * Math.Clamp(usage, 0, 100) / 100.0) : 0;
        double gap = 3 * k;
        double span = (horizontal ? slot - 24 * k : slot - 56 * k);
        double cell = Math.Max(2 * k, span / N - gap);
        var brush = new SolidColorBrush(color);
        for (int i = 0; i < N; i++)
        {
            bool on = horizontal ? i < filled : i >= N - filled;
            double bx, by;
            if (horizontal) { bx = center.X - N * (cell + gap) / 2 + i * (cell + gap); by = center.Y - cell / 2; }
            else { bx = center.X - cell / 2; by = center.Y - N * (cell + gap) / 2 + i * (cell + gap) + 10 * k; }
            dc.DrawGeometry(on ? brush : TrackBrush, null, new RectangleGeometry(new Rect(bx, by, cell, cell), 2 * k, 2 * k));
        }
        if (text)
        {
            string valueText = usage >= 0 ? $"{usage}%" : "--";
            DrawCentered(dc, valueText, center.X, center.Y - (horizontal ? cell / 2 : N * (cell + gap) / 2) - 12 * k, 16 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush, font);
            DrawCentered(dc, LabelWithTemp(label, temp), center.X, center.Y + (horizontal ? cell / 2 : N * (cell + gap) / 2) + (horizontal ? 12 * k : 22 * k), 11 * k, FontWeights.SemiBold, DimBrush, font);
        }
    }

    // Бейдж: скруглённая плашка, закрашенная пропорционально загрузке
    private static void DrawBadge(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp, FontFamily font, bool text)
    {
        double k = slot / 140.0;
        double frac = usage >= 0 ? Math.Clamp(usage, 0, 100) / 100.0 : 0;
        double bw = slot - 8 * k, bh = 40 * k;
        var rect = new Rect(center.X - bw / 2, center.Y - bh / 2, bw, bh);
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x44, color.R, color.G, color.B)), null, new RectangleGeometry(rect, 8 * k, 8 * k));
        double fw = bw * frac;
        if (fw > 8 * k)
            dc.DrawGeometry(new SolidColorBrush(color), null, new RectangleGeometry(new Rect(rect.X, rect.Y, fw, bh), 8 * k, 8 * k));
        if (text)
        {
            string valueText = usage >= 0 ? $"{usage}%" : "--";
            DrawCentered(dc, valueText, center.X, center.Y - 5 * k, 18 * k, FontWeights.Bold, Brushes.White, font);
            DrawCentered(dc, LabelWithTemp(label, temp), center.X, center.Y + 13 * k, 10 * k, FontWeights.SemiBold, Brushes.White, font);
        }
    }

    // Кольцо 360° (полный круг, заполнение по часовой от верхней точки)
    private static void DrawRing360(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp, FontFamily font, bool text)
    {
        double k = slot / 140.0;
        double cx = center.X, cy = center.Y;
        double r = slot / 2 - 16 * k;
        double penW = Math.Max(4, 8 * k);
        var penTrack = new Pen(TrackBrush, penW);
        var penValue = new Pen(new SolidColorBrush(color), penW) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, penTrack, new EllipseGeometry(new Point(cx, cy), r, r));
        if (usage >= 0)
        {
            double sweep = 360.0 * Math.Clamp(usage, 0, 100) / 100.0;
            if (sweep > 1) DrawArc(dc, cx, cy, r, -90, sweep, penValue);
        }
        if (text)
        {
            string centerText = usage >= 0 ? $"{usage}%" : "--";
            DrawCentered(dc, centerText, cx, cy - 8 * k, 24 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush, font);
            DrawCentered(dc, LabelWithTemp(label, temp), cx, cy + 14 * k, 11 * k, FontWeights.SemiBold, DimBrush, font);
        }
    }

    // Термометр: трубка с заполнением по загрузке, подпись и температура снизу
    private static void DrawThermo(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp, FontFamily font, bool text)
    {
        double k = slot / 140.0;
        double tw = 20 * k, th = slot - 60 * k;
        double x = center.X - tw / 2, y = center.Y - th / 2;
        var tube = new RectangleGeometry(new Rect(x, y, tw, th), tw / 2, tw / 2);
        dc.DrawGeometry(TrackBrush, null, tube);
        if (usage >= 0)
        {
            double fh = th * Math.Clamp(usage, 0, 100) / 100.0;
            if (fh > tw)
                dc.DrawGeometry(new SolidColorBrush(color), null, new RectangleGeometry(new Rect(x, y + th - fh, tw, fh), tw / 2, tw / 2));
        }
        if (text)
        {
            string valueText = usage >= 0 ? $"{usage}%" : "--";
            DrawCentered(dc, valueText, center.X, y - 12 * k, 15 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush, font);
            DrawCentered(dc, LabelWithTemp(label, temp), center.X, y + th + 12 * k, 11 * k, FontWeights.SemiBold, DimBrush, font);
        }
    }

    // Только текст
    private static void DrawTextOnly(DrawingContext dc, Point center, int slot, Color color, string label, int usage, int temp, FontFamily font)
    {
        double k = slot / 140.0;
        string valueText = usage >= 0 ? $"{usage}%" : "--";
        DrawCentered(dc, valueText, center.X, center.Y - 16 * k, 34 * k, FontWeights.Bold, usage >= 0 ? new SolidColorBrush(color) : DimBrush, font);
        DrawCentered(dc, LabelWithTemp(label, temp), center.X, center.Y + 12 * k, 13 * k, FontWeights.SemiBold, DimBrush, font);
    }

    private static string LabelWithTemp(string label, int temp) =>
        temp >= 0 ? $"{label} · {temp}°C" : label;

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

    private static void DrawCentered(DrawingContext dc, string text, double cx, double cy, double size, FontWeight weight, Brush brush, FontFamily font)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(font, FontStyles.Normal, weight, FontStretches.Normal),
            size, brush, 1.0);
        dc.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));
    }
}