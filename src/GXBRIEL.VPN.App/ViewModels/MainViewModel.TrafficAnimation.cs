using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Point = System.Windows.Point;

namespace GXBRIEL.VPN.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool _trafficPollInProgress;
    private DispatcherTimer? _trafficAnimationTimer;
    private long _trafficAnimationStarted;
    private PointCollection? _trafficAnimationFromDown;
    private PointCollection? _trafficAnimationFromUp;
    private PointCollection? _trafficAnimationToDown;
    private PointCollection? _trafficAnimationToUp;

    private bool CanAnimateTraffic => SystemParameters.ClientAreaAnimation && !IsWindowSuspended
        && IsTrafficGraphVisible && CurrentScreen == "Home";

    private void PresentTrafficGraph(PointCollection down, PointCollection up, PointCollection area)
    {
        if (!CanAnimateTraffic || TrafficDownLinePoints is not { Count: > 1 }
            || TrafficUpLinePoints is not { Count: > 1 })
        {
            StopTrafficGraphAnimation();
            TrafficDownLinePoints = down;
            TrafficUpLinePoints = up;
            TrafficDownGraphPoints = area;
            return;
        }

        // Only the visual geometry is interpolated. Rates, totals and history remain measured values.
        _trafficAnimationFromDown = TrafficDownLinePoints;
        _trafficAnimationFromUp = TrafficUpLinePoints;
        _trafficAnimationToDown = down;
        _trafficAnimationToUp = up;
        _trafficAnimationStarted = Stopwatch.GetTimestamp();
        if (_trafficAnimationTimer == null)
        {
            _trafficAnimationTimer = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };
            _trafficAnimationTimer.Tick += (_, _) => AdvanceTrafficGraphAnimation();
        }
        _trafficAnimationTimer.Start();
    }

    private void AdvanceTrafficGraphAnimation()
    {
        try
        {
            if (!CanAnimateTraffic || _trafficAnimationToDown == null || _trafficAnimationToUp == null
                || _trafficAnimationFromDown == null || _trafficAnimationFromUp == null)
            {
                StopTrafficGraphAnimation();
                return;
            }
            if (_trafficAnimationFromDown.Count == 0 || _trafficAnimationToDown.Count == 0
                || _trafficAnimationFromUp.Count == 0 || _trafficAnimationToUp.Count == 0)
            {
                StopTrafficGraphAnimation();
                return;
            }

            var progress = Math.Clamp(Stopwatch.GetElapsedTime(_trafficAnimationStarted).TotalMilliseconds
                / TrafficPollInterval.TotalMilliseconds, 0, 1);
            var down = InterpolateTrafficLine(_trafficAnimationFromDown, _trafficAnimationToDown, progress);
            var up = InterpolateTrafficLine(_trafficAnimationFromUp, _trafficAnimationToUp, progress);
            var area = new PointCollection(down.Count + 2) { new Point(0, 118) };
            foreach (var point in down) area.Add(point);
            area.Add(new Point(900, 118));
            area.Freeze();
            TrafficDownLinePoints = down;
            TrafficUpLinePoints = up;
            TrafficDownGraphPoints = area;
            if (progress >= 1) StopTrafficGraphAnimation();
        }
        catch
        {
            StopTrafficGraphAnimation();
        }
    }

    private static PointCollection InterpolateTrafficLine(PointCollection? from, PointCollection? to, double progress)
    {
        if (to == null || to.Count == 0) return from ?? new PointCollection();
        if (progress >= 1 || from == null || from.Count == 0) return to;
        var result = new PointCollection(to.Count);
        // Growing history can have different vertex counts; sample the previous line at the target X.
        var index = 0;
        foreach (var target in to)
        {
            while (index + 1 < from.Count && from[index + 1].X < target.X) index++;
            var left = from[Math.Min(index, from.Count - 1)];
            var right = from[Math.Min(index + 1, from.Count - 1)];
            var fraction = right.X > left.X ? Math.Clamp((target.X - left.X) / (right.X - left.X), 0, 1) : 0;
            var previousY = left.Y + (right.Y - left.Y) * fraction;
            result.Add(new Point(target.X, previousY + (target.Y - previousY) * progress));
        }
        result.Freeze();
        return result;
    }

    private void StopTrafficGraphAnimation()
    {
        _trafficAnimationTimer?.Stop();
        _trafficAnimationFromDown = _trafficAnimationFromUp = null;
        _trafficAnimationToDown = _trafficAnimationToUp = null;
    }
}
