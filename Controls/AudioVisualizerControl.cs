using System.Windows;
using System.Windows.Media;
using NotchturneWin.Models;
using NotchturneWin.Services;

namespace NotchturneWin.Controls;

/// <summary>
/// Real-time audio-reactive bottom visualizer for the expanded notch:
/// - Bars: symmetrical rounded bars along the bottom edge, shrinking into crisp dots on silence.
/// - Wave: smooth gradient-filled mountain wave tinted by the album cover accent color.
/// </summary>
public class AudioVisualizerControl : FrameworkElement
{
    private const int SpectrumSize = AudioSpectrumService.BandCount;

    private readonly double[] _bands = new double[SpectrumSize];
    private double _phase;
    private long _lastTick;
    private long _lastRedrawTick;

    private BottomVisualizerMode _mode = BottomVisualizerMode.Bars;
    private Color _accent = Color.FromRgb(110, 195, 235);
    private bool _isPlaying;
    private bool _hasLiveSignal;

    public AudioVisualizerControl()
    {
        IsHitTestVisible = false;
    }

    public BottomVisualizerMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            InvalidateVisual();
        }
    }

    public Color AccentColor
    {
        get => _accent;
        set => _accent = value;
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set => _isPlaying = value;
    }

    public void StepFrame(long nowTicks, float[]? spectrum, bool hasLiveSignal)
    {
        if (Visibility != Visibility.Visible || _mode == BottomVisualizerMode.Off)
        {
            _lastTick = nowTicks;
            return;
        }

        // ~35 FPS for smooth, crisp, battery-friendly audio visuals
        if (_lastRedrawTick != 0 && nowTicks - _lastRedrawTick < TimeSpan.TicksPerMillisecond * 26)
            return;

        double dt = _lastTick == 0 ? 0.028 : Math.Clamp((nowTicks - _lastTick) / (double)TimeSpan.TicksPerSecond, 0.004, 0.08);
        _lastTick = nowTicks;

        _hasLiveSignal = hasLiveSignal && spectrum != null && spectrum.Length >= SpectrumSize;
        if (_isPlaying)
            _phase += dt * 1.15;

        bool anyEnergy = _isPlaying;
        for (int i = 0; i < SpectrumSize; i++)
        {
            double tgt;
            if (_isPlaying && _hasLiveSignal && spectrum != null)
            {
                tgt = Math.Clamp(spectrum[i], 0.0, 1.0);
            }
            else if (_isPlaying)
            {
                double norm = i / (double)(SpectrumSize - 1);
                double env = Math.Sin(norm * Math.PI);
                double wave = 0.24 + 0.16 * Math.Sin(_phase * 4.2 + i * 0.45) + 0.10 * Math.Cos(_phase * 6.5 - i * 0.72);
                tgt = Math.Clamp(wave * (0.45 + 0.55 * env), 0.04, 0.65);
            }
            else
            {
                tgt = 0.0;
            }

            double rate = tgt > _bands[i] ? 24.0 : 9.0;
            double next = _bands[i] + (tgt - _bands[i]) * Math.Min(1.0, dt * rate);
            if (next < 0.002) next = 0.0;
            if (Math.Abs(next - _bands[i]) > 0.0015 || next > 0.002)
                anyEnergy = true;
            _bands[i] = next;
        }

        if (!anyEnergy) return;
        _lastRedrawTick = nowTicks;
        InvalidateVisual();
    }

    private static Color BlendWithWhite(Color c, double whiteMix)
    {
        double m = Math.Clamp(whiteMix, 0, 1);
        return Color.FromRgb(
            (byte)Math.Clamp(c.R * (1 - m) + 255 * m, 0, 255),
            (byte)Math.Clamp(c.G * (1 - m) + 255 * m, 0, 255),
            (byte)Math.Clamp(c.B * (1 - m) + 255 * m, 0, 255));
    }

    private static Color VibrantAccent(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B));
        if (max < 110)
        {
            double boost = 145.0 / Math.Max(max, 25.0);
            return Color.FromRgb(
                (byte)Math.Clamp(c.R * boost + 35, 0, 255),
                (byte)Math.Clamp(c.G * boost + 35, 0, 255),
                (byte)Math.Clamp(c.B * boost + 35, 0, 255));
        }
        return c;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_mode == BottomVisualizerMode.Off) return;
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        var accent = VibrantAccent(_accent);
        var light = BlendWithWhite(accent, 0.56);

        if (_mode == BottomVisualizerMode.Bars)
            RenderBottomBars(dc, w, h, accent, light);
        else
            RenderBottomWave(dc, w, h, accent, light);
    }

    private void RenderBottomBars(DrawingContext dc, double w, double h, Color accent, Color light)
    {
        const int barCount = 44;
        double padX = 12.0;
        double availW = Math.Max(20.0, w - padX * 2.0);
        double step = availW / barCount;
        double bw = Math.Clamp(step * 0.58, 2.6, 5.5);
        double maxH = Math.Max(6.0, h - 6.0);
        double bottomY = h - 3.0;

        var fill = new LinearGradientBrush(
            Color.FromArgb(195, light.R, light.G, light.B),
            Color.FromArgb(150, accent.R, accent.G, accent.B),
            90);
        fill.Freeze();

        int half = barCount / 2;
        for (int i = 0; i < barCount; i++)
        {
            int distFromCenter = Math.Abs(i - half);
            double norm = distFromCenter / (double)half;
            double bandPos = norm * (SpectrumSize * 0.72);
            int b0 = Math.Clamp((int)bandPos, 0, SpectrumSize - 1);
            int b1 = Math.Clamp(b0 + 1, 0, SpectrumSize - 1);
            double frac = bandPos - b0;
            double e = _bands[b0] * (1.0 - frac) + _bands[b1] * frac;

            double bh = Math.Max(bw, Math.Pow(e, 0.95) * maxH);
            double x = padX + i * step + (step - bw) * 0.5;
            double y = bottomY - bh;
            dc.DrawRoundedRectangle(fill, null, new Rect(x, y, bw, bh), bw * 0.5, bw * 0.5);
        }
    }

    private void RenderBottomWave(DrawingContext dc, double w, double h, Color accent, Color light)
    {
        const int segments = 36;
        double maxH = Math.Max(8.0, h - 4.0);
        var pts = new Point[segments + 1];

        for (int i = 0; i <= segments; i++)
        {
            double t = i / (double)segments;
            double sym = Math.Abs(t - 0.5) * 2.0;
            double bandPos = (1.0 - sym) * (SpectrumSize * 0.62) + sym * (SpectrumSize * 0.25);
            int b0 = Math.Clamp((int)bandPos, 0, SpectrumSize - 1);
            int b1 = Math.Clamp(b0 + 1, 0, SpectrumSize - 1);
            double frac = bandPos - b0;
            double e = _bands[b0] * (1.0 - frac) + _bands[b1] * frac;

            double edgeEnv = Math.Sin(Math.Clamp(t, 0.0, 1.0) * Math.PI);
            double lift = (0.08 + Math.Pow(e, 0.92) * 0.92) * (0.35 + 0.65 * Math.Pow(edgeEnv, 0.45));
            double y = h - Math.Max(2.5, lift * maxH);
            pts[i] = new Point(t * w, y);
        }

        var fillGeo = new StreamGeometry();
        using (var ctx = fillGeo.Open())
        {
            ctx.BeginFigure(new Point(0, h), isFilled: true, isClosed: true);
            ctx.LineTo(pts[0], isStroked: false, isSmoothJoin: false);
            for (int i = 0; i < segments; i++)
            {
                var cur = pts[i];
                var next = pts[i + 1];
                ctx.QuadraticBezierTo(cur, Mid(cur, next), isStroked: false, isSmoothJoin: true);
            }
            ctx.LineTo(pts[segments], isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(w, h), isStroked: false, isSmoothJoin: false);
        }
        fillGeo.Freeze();

        var fill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(165, light.R, light.G, light.B), 0.0),
                new(Color.FromArgb(130, accent.R, accent.G, accent.B), 0.55),
                new(Color.FromArgb(40, accent.R, accent.G, accent.B), 1.0)
            }
        };
        fill.Freeze();

        dc.DrawGeometry(fill, null, fillGeo);

        var strokeGeo = new StreamGeometry();
        using (var ctx = strokeGeo.Open())
        {
            ctx.BeginFigure(pts[0], isFilled: false, isClosed: false);
            for (int i = 0; i < segments; i++)
            {
                var cur = pts[i];
                var next = pts[i + 1];
                ctx.QuadraticBezierTo(cur, Mid(cur, next), isStroked: true, isSmoothJoin: true);
            }
            ctx.LineTo(pts[segments], isStroked: true, isSmoothJoin: true);
        }
        strokeGeo.Freeze();

        var pen = new Pen(new SolidColorBrush(Color.FromArgb(140, light.R, light.G, light.B)), 1.4);
        pen.Freeze();
        dc.DrawGeometry(null, pen, strokeGeo);
    }

    private static Point Mid(Point a, Point b) => new((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
}
