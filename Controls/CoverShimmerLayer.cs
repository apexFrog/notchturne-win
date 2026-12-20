using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using NotchturneWin.Models;

namespace NotchturneWin.Controls;

/// <summary>
/// Audio-reactive animated album-cover shimmer background for the Notch.
/// Supports Aurora and SpotifyMesh styles, Live/Static mode, Blur softness,
/// and real-time bass/energy reactivity from WASAPI FFT.
/// </summary>
public class CoverShimmerLayer : FrameworkElement
{
    private const int MaxColors = 6;

    private readonly double[,] _cur = new double[MaxColors, 3];
    private readonly double[,] _tgt = new double[MaxColors, 3];
    private readonly double[] _avgCur = { 28, 32, 48 };
    private readonly double[] _avgTgt = { 28, 32, 48 };
    private int _colorCount = 3;

    private double _time = 1.6;
    private long _lastTicks;
    private long _lastRedrawTicks;
    private double _smoothBass;
    private double _smoothEnergy;
    private bool _paletteDirty = true;
    private double _blurAmount = 5.0;
    private bool _liveBackground = true;
    private double _reactivity = 0.65;

    public bool IsActive { get; set; }
    public CoverShimmerStyle StyleMode { get; set; } = CoverShimmerStyle.Aurora;
    public double Intensity { get; set; } = 1.0;

    public bool LiveBackground
    {
        get => _liveBackground;
        set
        {
            if (_liveBackground == value) return;
            _liveBackground = value;
            _paletteDirty = true;
            InvalidateVisual();
        }
    }

    public double Reactivity
    {
        get => _reactivity;
        set => _reactivity = Math.Clamp(value, 0.0, 1.0);
    }

    public double BlurAmount
    {
        get => _blurAmount;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 10.0);
            if (Math.Abs(_blurAmount - clamped) < 0.05) return;
            _blurAmount = clamped;
            ApplyBlurEffect();
            _paletteDirty = true;
            InvalidateVisual();
        }
    }

    public CoverShimmerLayer()
    {
        IsHitTestVisible = false;
        SetDefaultPalette();
        ApplyBlurEffect();
    }

    private void ApplyBlurEffect()
    {
        if (_blurAmount <= 0.15)
        {
            Effect = null;
        }
        else
        {
            Effect = new BlurEffect
            {
                Radius = _blurAmount * 3.2,
                RenderingBias = RenderingBias.Performance
            };
        }
    }

    private void SetDefaultPalette()
    {
        var defaults = new[]
        {
            Color.FromRgb(68, 86, 150),
            Color.FromRgb(120, 62, 138),
            Color.FromRgb(42, 118, 146)
        };
        _colorCount = defaults.Length;
        for (int i = 0; i < MaxColors; i++)
        {
            var c = defaults[i % defaults.Length];
            _cur[i, 0] = _tgt[i, 0] = c.R;
            _cur[i, 1] = _tgt[i, 1] = c.G;
            _cur[i, 2] = _tgt[i, 2] = c.B;
        }
        _paletteDirty = true;
    }

    public void SetPalette(IReadOnlyList<Color> colors, Color avgColor)
    {
        if (colors == null || colors.Count == 0)
        {
            SetDefaultPalette();
            return;
        }

        _colorCount = Math.Clamp(colors.Count, 1, MaxColors);
        for (int i = 0; i < MaxColors; i++)
        {
            var c = colors[i % _colorCount];
            _tgt[i, 0] = c.R;
            _tgt[i, 1] = c.G;
            _tgt[i, 2] = c.B;
        }

        _avgTgt[0] = avgColor.R;
        _avgTgt[1] = avgColor.G;
        _avgTgt[2] = avgColor.B;
        _paletteDirty = true;
    }

    public void StepFrame(long nowTicks, bool isPlaying, double bassEnergy = 0.0, double overallEnergy = 0.0)
    {
        if (!IsActive || Visibility != Visibility.Visible)
        {
            _lastTicks = nowTicks;
            return;
        }

        // ~33 FPS matches the video's fluid backdrop while keeping GPU/CPU ultra-low
        if (_lastRedrawTicks != 0 && nowTicks - _lastRedrawTicks < TimeSpan.TicksPerMillisecond * 28)
            return;

        double dt = _lastTicks == 0 ? 0.03 : Math.Min(0.1, (nowTicks - _lastTicks) / (double)TimeSpan.TicksPerSecond);
        _lastTicks = nowTicks;

        // Smooth color cross-fade between tracks
        double lerp = Math.Min(1.0, dt * 3.0);
        double colorDelta = 0;
        for (int i = 0; i < MaxColors; i++)
        {
            for (int c = 0; c < 3; c++)
            {
                double diff = _tgt[i, c] - _cur[i, c];
                colorDelta += Math.Abs(diff);
                _cur[i, c] += diff * lerp;
            }
        }
        for (int j = 0; j < 3; j++)
        {
            double diff = _avgTgt[j] - _avgCur[j];
            colorDelta += Math.Abs(diff);
            _avgCur[j] += diff * lerp;
        }

        double targetBass = (_liveBackground && isPlaying) ? Math.Clamp(bassEnergy, 0, 1) * _reactivity : 0.0;
        double targetEnergy = (_liveBackground && isPlaying) ? Math.Clamp(overallEnergy, 0, 1) * _reactivity : 0.0;

        double bassRate = targetBass > _smoothBass ? 14.0 : 5.5;
        _smoothBass += (targetBass - _smoothBass) * Math.Min(1.0, dt * bassRate);
        _smoothEnergy += (targetEnergy - _smoothEnergy) * Math.Min(1.0, dt * 8.0);
        if (_smoothBass < 0.002) _smoothBass = 0;
        if (_smoothEnergy < 0.002) _smoothEnergy = 0;

        bool shouldAnimate = _liveBackground && isPlaying;
        if (shouldAnimate)
        {
            // Audio energy subtly accelerates the flowing shader motion
            double speed = 1.0 + _smoothBass * 1.45 + _smoothEnergy * 0.65;
            _time += dt * speed;
        }

        bool needsRedraw = shouldAnimate || _paletteDirty || colorDelta > 1.2 || _smoothBass > 0.003 || _smoothEnergy > 0.003;
        if (!needsRedraw)
            return;

        _paletteDirty = false;
        _lastRedrawTicks = nowTicks;
        InvalidateVisual();
    }

    private Color GetCurColor(int idx, byte alpha)
    {
        int i = idx % Math.Max(1, _colorCount);
        return Color.FromArgb(
            alpha,
            (byte)Math.Clamp(_cur[i, 0], 0, 255),
            (byte)Math.Clamp(_cur[i, 1], 0, 255),
            (byte)Math.Clamp(_cur[i, 2], 0, 255));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!IsActive) return;

        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 1 || h <= 1) return;

        double pad = _blurAmount > 0.15 ? _blurAmount * 3.0 : 0.0;
        var rect = new Rect(-pad, -pad, w + pad * 2.0, h + pad * 2.0);
        double bassBoost = 1.0 + _smoothBass * 0.42;
        double intensity = Math.Clamp(Intensity * (1.0 + _smoothBass * 0.28 + _smoothEnergy * 0.12), 0.35, 1.38);

        if (StyleMode == CoverShimmerStyle.Aurora)
            RenderAurora(dc, rect, w + pad * 2.0, h + pad * 2.0, intensity, bassBoost);
        else
            RenderSpotifyMesh(dc, rect, w + pad * 2.0, h + pad * 2.0, intensity, bassBoost);
    }

    private void RenderAurora(DrawingContext dc, Rect rect, double w, double h, double intensity, double bassBoost)
    {
        double t = _time;

        double angle = t * 0.32;
        double dx = Math.Cos(angle) * 0.52;
        double dy = Math.Sin(angle) * 0.42;

        byte aBase1 = (byte)Math.Clamp(116 * intensity, 0, 232);
        byte aBase2 = (byte)Math.Clamp(96 * intensity, 0, 215);
        byte aBase3 = (byte)Math.Clamp(82 * intensity, 0, 195);

        var sweep = new LinearGradientBrush
        {
            StartPoint = new Point(0.5 - dx, 0.5 - dy),
            EndPoint = new Point(0.5 + dx, 0.5 + dy),
            GradientStops = new GradientStopCollection
            {
                new(GetCurColor(0, aBase1), 0.0),
                new(GetCurColor(1, aBase2), 0.48 + 0.14 * Math.Sin(t * 0.55)),
                new(GetCurColor(2, aBase3), 1.0)
            }
        };
        dc.DrawRectangle(sweep, null, rect);

        // Primary gliding radial highlight (breathes strongly with bass)
        double x1 = 0.25 + 0.50 * (0.5 + 0.5 * Math.Sin(t * 0.44));
        double y1 = 0.35 + 0.30 * Math.Cos(t * 0.31);
        byte aGlow1 = (byte)Math.Clamp((112 + 22 * Math.Sin(t * 0.7)) * intensity, 0, 235);
        var orb1 = new RadialGradientBrush
        {
            GradientOrigin = new Point(x1, y1),
            Center = new Point(x1, y1),
            RadiusX = (0.58 + 0.10 * Math.Sin(t * 0.48)) * bassBoost,
            RadiusY = 1.05 * (0.95 + 0.18 * _smoothBass),
            GradientStops = new GradientStopCollection
            {
                new(GetCurColor(0, aGlow1), 0.0),
                new(GetCurColor(1, (byte)(aGlow1 * 0.46)), 0.52),
                new(GetCurColor(1, 0), 1.0)
            }
        };
        dc.DrawRectangle(orb1, null, rect);

        // Counter-drifting secondary accent glow
        double x2 = 0.75 - 0.50 * (0.5 + 0.5 * Math.Cos(t * 0.38 + 1.2));
        double y2 = 0.65 + 0.25 * Math.Sin(t * 0.41 + 0.7);
        byte aGlow2 = (byte)Math.Clamp((96 + 18 * Math.Cos(t * 0.63)) * intensity, 0, 220);
        var orb2 = new RadialGradientBrush
        {
            GradientOrigin = new Point(x2, y2),
            Center = new Point(x2, y2),
            RadiusX = 0.52 * bassBoost,
            RadiusY = 0.95 * (0.95 + 0.18 * _smoothEnergy),
            GradientStops = new GradientStopCollection
            {
                new(GetCurColor(2, aGlow2), 0.0),
                new(GetCurColor(2, 0), 1.0)
            }
        };
        dc.DrawRectangle(orb2, null, rect);

        // Subtle readability scrim so text stays razor-sharp
        var scrim = new LinearGradientBrush(
            Color.FromArgb(44, 0, 0, 0),
            Color.FromArgb(84, 0, 0, 0),
            90);
        dc.DrawRectangle(scrim, null, rect);
    }

    private void RenderSpotifyMesh(DrawingContext dc, Rect rect, double w, double h, double intensity, double bassBoost)
    {
        double t = _time * 1.45;

        byte baseA = (byte)Math.Clamp(118 * intensity, 0, 220);
        var baseColor = Color.FromArgb(
            baseA,
            (byte)Math.Clamp(_avgCur[0] * 0.38, 0, 255),
            (byte)Math.Clamp(_avgCur[1] * 0.38, 0, 255),
            (byte)Math.Clamp(_avgCur[2] * 0.38, 0, 255));
        dc.DrawRectangle(new SolidColorBrush(baseColor), null, rect);

        double maxDim = Math.Max(w, h);
        double baseR = maxDim * 0.56 * bassBoost;
        byte spotAlpha = (byte)Math.Clamp(122 * intensity, 0, 232);

        for (int i = 0; i < 8; i++)
        {
            double px = 0.5 + 0.42 * Math.Sin(t * 0.13 * (1.0 + i * 0.21) + i * 2.1);
            double py = 0.5 + 0.42 * Math.Cos(t * 0.11 * (1.0 + i * 0.17) + i * 1.3);
            double rFactor = 0.65 + 0.25 * Math.Sin(t * 0.20 + i) + (i % 2 == 0 ? _smoothBass * 0.20 : _smoothEnergy * 0.15);
            double rx = (baseR * rFactor) / w;
            double ry = (baseR * rFactor) / h;

            var cCenter = GetCurColor(i, spotAlpha);
            var cEdge = GetCurColor(i, 0);

            var grad = new RadialGradientBrush
            {
                GradientOrigin = new Point(px, py),
                Center = new Point(px, py),
                RadiusX = rx,
                RadiusY = ry,
                GradientStops = new GradientStopCollection
                {
                    new(cCenter, 0.0),
                    new(Color.FromArgb((byte)(spotAlpha * 0.42), cCenter.R, cCenter.G, cCenter.B), 0.55),
                    new(cEdge, 1.0)
                }
            };
            dc.DrawRectangle(grad, null, rect);
        }

        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(80, 6, 6, 10)), null, rect);
    }
}
