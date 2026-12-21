using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AstroBeeXScreen;

/// <summary>
/// Киберпанк-обрамление карточки: неоновая рамка, угловые скобки и бегущие
/// по периметру анимированные точки/полосы цвета Accent. Один таймер на
/// рамку (~15 fps) — достаточно плавно и почти бесплатно.
/// </summary>
public sealed class CyberFrame : Border
{
    /// <summary>
    /// Группа рамиктов (секция). Точки анимируются только вокруг рамок
    /// активной группы: клик внутри рамки любой секции делает активной её,
    /// остальные секции остаются статичными.
    /// </summary>
    public static readonly DependencyProperty GroupProperty = DependencyProperty.RegisterAttached(
        "Group", typeof(string), typeof(CyberFrame), new PropertyMetadata(null));
    public static string? GetGroup(DependencyObject d) => (string?)d.GetValue(GroupProperty);
    public static void SetGroup(DependencyObject d, string? v) => d.SetValue(GroupProperty, v);

    public static string? ActiveGroup { get; private set; } = "Мониторинг";
    public static event Action? ActiveChanged;

    public static void Activate(string? group)
    {
        if (ActiveGroup == group) return;
        ActiveGroup = group;
        ActiveChanged?.Invoke();
    }

    public Color Accent { get; set; } = Color.FromRgb(0x35, 0xC6, 0xFF);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(66) };
    private double _phase;

    public CyberFrame()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0E, 0x12));
        Padding = new Thickness(10, 6, 8, 6);
        // анимация тикает только пока рамка видима И её секция активна:
        // свёрнутые секции, скрытое окно (трей) и неактивные секции не жгут CPU
        _timer.Tick += (_, _) => { _phase += 0.006; InvalidateVisual(); };
        IsVisibleChanged += (_, _) => UpdateTimer();
        // клик внутри рамки (в т.ч. по её контролам) активирует её секцию
        AddHandler(System.Windows.UIElement.PreviewMouseDownEvent,
            new System.Windows.Input.MouseButtonEventHandler((_, _) => Activate(GetGroup(this))), true);
        ActiveChanged += UpdateTimer;
        Unloaded += (_, _) => { ActiveChanged -= UpdateTimer; _timer.Stop(); };
        UpdateTimer();
    }

    private bool IsSectionActive()
    {
        var g = GetGroup(this);
        return string.IsNullOrEmpty(g) || g == ActiveGroup;
    }

    private void UpdateTimer()
    {
        _timer.IsEnabled = IsVisible && IsSectionActive();
        if (!_timer.IsEnabled) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;
        var a = Accent;
        var dim = new SolidColorBrush(Color.FromArgb(0x45, a.R, a.G, a.B));
        var mid = new SolidColorBrush(Color.FromArgb(0x90, a.R, a.G, a.B));
        var bright = new SolidColorBrush(Color.FromArgb(0xD0, a.R, a.G, a.B));
        var glow = new SolidColorBrush(Color.FromArgb(0x22, a.R, a.G, a.B));

        // базовая неоновая рамка
        dc.DrawRoundedRectangle(dim, null, new Rect(0.5, 0.5, w - 1, h - 1), 6, 6);

        // угловые скобки
        double L = 9;
        var penC = new Pen(bright, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        void Corner(double x, double y, double dx, double dy)
        {
            dc.DrawLine(penC, new Point(x, y), new Point(x + dx * L, y));
            dc.DrawLine(penC, new Point(x, y), new Point(x, y + dy * L));
        }
        Corner(1.5, 1.5, 1, 1);
        Corner(w - 1.5, 1.5, -1, 1);
        Corner(1.5, h - 1.5, 1, -1);
        Corner(w - 1.5, h - 1.5, -1, -1);

        // левая акцент-полоса
        var stripe = new LinearGradientBrush(Color.FromArgb(0x00, a.R, a.G, a.B), mid.Color, 90);
        dc.DrawRectangle(stripe, null, new Rect(4, 8, 2, h - 16));

        // бегущие точки и короткие полосы по периметру — только у активной
        // секции; неактивные рамки остаются «чистыми» (без точек)
        if (!IsSectionActive()) return;
        double per = 2 * (w + h);
        Point PointAt(double u)
        {
            double s = u * per;
            if (s < w) return new Point(s, 1);
            s -= w; if (s < h) return new Point(w - 1, s);
            s -= h; if (s < w) return new Point(w - s, h - 1);
            s -= w; return new Point(1, h - s);
        }
        const int N = 8;
        var penTrail = new Pen(mid, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        for (int i = 0; i < N; i++)
        {
            double u = (i / (double)N + _phase) % 1.0;
            var p = PointAt(u);
            var p2 = PointAt((u - 0.012 + 1.0) % 1.0);
            dc.DrawLine(penTrail, p2, p);                 // короткая полоса-хвост
            dc.DrawEllipse(glow, null, p, 4, 4);          // свечение
            dc.DrawEllipse(bright, null, p, 1.4, 1.4);   // точка
        }
    }
}