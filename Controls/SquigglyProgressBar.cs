using System.Windows;
using System.Windows.Media;

namespace NotchturneWin.Controls;

/// <summary>
/// Animated squiggly progress bar:
/// draws an animated traveling sine wave for the played segment while playing,
/// smoothly flattens to a crisp straight line when paused, and features a vertical pill thumb.
/// Reverts cleanly to the classic flat bar when WavyEnabled is false.
/// </summary>
public class SquigglyProgressBar : FrameworkElement
{
    private double _progress;
    private bool _isPlaying;
    private bool _wavyEnabled = true;
    private Color _accent = Colors.White;
    private double _phase;
    private double _waveAmp; // smoothly eases between 0 (paused) and 1 (playing)
    private long _lastTick;
    private long _lastRedrawTick;

    private static readonly SolidColorBrush TrackBrush = Freeze(new SolidColorBrush(Color.FromRgb(58, 58, 60)));
    private static readonly SolidColorBrush WhiteBrush = Freeze(new SolidColorBrush(Colors.White));
    private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    public SquigglyProgressBar()
    {
        IsHitTestVisible = false;
    }

    public double Progress
    {
        get => _progress;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_progress - clamped) < 0.0005) return;
            _progress = clamped;
            InvalidateVisual();
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            InvalidateVisual();
        }
    }

    public bool WavyEnabled
    {
        get => _wavyEnabled;
        set
        {
            if (_wavyEnabled == value) return;
            _wavyEnabled = value;
            InvalidateVisual();
        }
    }

    public Color AccentColor
    {
        get => _accent;
        set
        {
            if (_accent == value) return;
            _accent = value;
            InvalidateVisual();
        }
    }

    public void StepFrame(long nowTicks)
    {
        if (Visibility != Visibility.Visible || !_wavyEnabled)
        {
            _lastTick = nowTicks;
            return;
        }

        if (_lastRedrawTick != 0 && nowTicks - _lastRedrawTick < TimeSpan.TicksPerMillisecond * 22)
            return;

        double dt = _lastTick == 0 ? 0.025 : Math.Clamp((nowTicks - _lastTick) / (double)TimeSpan.TicksPerSecond, 0.004, 0.08);
        _lastTick = nowTicks;

        double targetAmp = (_isPlaying && _progress > 0.002) ? 1.0 : 0.0;
        double nextAmp = _waveAmp + (targetAmp - _waveAmp) * Math.Min(1.0, dt * 7.5);
        if (Math.Abs(nextAmp - targetAmp) < 0.004) nextAmp = targetAmp;

        bool changed = Math.Abs(nextAmp - _waveAmp) > 0.001;
        _waveAmp = nextAmp;

        if (_waveAmp > 0.005)
        {
            _phase += dt * 4.4;
            if (_phase > Math.PI * 200.0) _phase -= Math.PI * 200.0;
            changed = true;
        }

        if (changed)
        {
            _lastRedrawTick = nowTicks;
            InvalidateVisual();
        }
    }

    private Brush GetPlayedBrush()
    {
        if (!_wavyEnabled)
            return WhiteBrush;

        // Crisp luminous tint blending 35% cover accent with 65% white (always readable on dark backgrounds)
        byte r = (byte)Math.Clamp(_accent.R * 0.35 + 255 * 0.65, 0, 255);
        byte g = (byte)Math.Clamp(_accent.G * 0.35 + 255 * 0.65, 0, 255);
        byte b = (byte)Math.Clamp(_accent.B * 0.35 + 255 * 0.65, 0, 255);
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        double cy = h * 0.5;
        double fillW = w * _progress;

        if (!_wavyEnabled)
        {
            // Classic clean flat bar
            double barH = 3.5;
            dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, cy - barH * 0.5, w, barH), 2.0, 2.0);
            if (fillW > 0.5)
                dc.DrawRoundedRectangle(WhiteBrush, null, new Rect(0, cy - barH * 0.5, fillW, barH), 2.0, 2.0);
            return;
        }

        // Unplayed straight track starting cleanly after the vertical thumb gap
        double gap = 3.5;
        double rightStart = Math.Min(w, fillW + gap);
        if (w - rightStart > 1.5)
        {
            dc.DrawRoundedRectangle(TrackBrush, null, new Rect(rightStart, cy - 1.5, w - rightStart, 3.0), 1.5, 1.5);
        }

        var playedBrush = GetPlayedBrush();

        // Played squiggly sine wave
        double waveEnd = Math.Max(0, fillW - 1.5);
        if (waveEnd > 1.5)
        {
            double maxAmp = Math.Min(2.7, h * 0.24) * _waveAmp;
            if (maxAmp < 0.08)
            {
                dc.DrawRoundedRectangle(playedBrush, null, new Rect(0, cy - 1.5, waveEnd, 3.0), 1.5, 1.5);
            }
            else
            {
                const double wavelength = 14.5;
                double k = (Math.PI * 2.0) / wavelength;
                double step = 2.0;

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    bool started = false;
                    for (double x = 0; x <= waveEnd; x += step)
                    {
                        double clampedX = Math.Min(x, waveEnd);
                        // Softly taper amplitude near start/thumb so joints look super smooth
                        double edgeFade = Math.Min(1.0, Math.Min(clampedX / 5.0, (waveEnd - clampedX) / 5.0));
                        double y = cy + Math.Sin(clampedX * k - _phase) * maxAmp * edgeFade;
                        var pt = new Point(clampedX, y);
                        if (!started)
                        {
                            ctx.BeginFigure(pt, isFilled: false, isClosed: false);
                            started = true;
                        }
                        else
                        {
                            ctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                        }
                        if (clampedX >= waveEnd) break;
                    }
                }
                geo.Freeze();

                var pen = new Pen(playedBrush, 2.6)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round
                };
                pen.Freeze();
                dc.DrawGeometry(null, pen, geo);
            }
        }

        // Vertical pill thumb
        double thumbW = 3.0;
        double thumbH = Math.Min(10.5, h - 2.0);
        double thumbX = Math.Clamp(fillW - thumbW * 0.5, 0, Math.Max(0, w - thumbW));
        dc.DrawRoundedRectangle(WhiteBrush, null, new Rect(thumbX, cy - thumbH * 0.5, thumbW, thumbH), 1.5, 1.5);
    }
}
