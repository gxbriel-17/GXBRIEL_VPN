using System.Windows.Media;

namespace GXBRIEL.VPN.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool _trafficPollInProgress;

    private void PresentTrafficGraph(PointCollection down, PointCollection up, PointCollection area)
    {
        // Publish the measured curve as-is. Re-interpolating historic vertices on every
        // poll changes elapsed samples and creates visible jumps in old peaks.
        TrafficDownLinePoints = down;
        TrafficUpLinePoints = up;
        TrafficDownGraphPoints = area;
    }
}
