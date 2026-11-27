using System.Windows.Controls;

namespace ShowAllBatteries.Controls;

public partial class DeviceDetailView : System.Windows.Controls.UserControl
{
    private readonly ChargingPulseController _pulseController;

    public bool IsChargingAnimationActive => _pulseController.IsAnimating;
    public bool HeroSurfaceHasEffect => HeroCardSurface.Effect != null;

    public DeviceDetailView()
    {
        InitializeComponent();
        _pulseController = new ChargingPulseController(this, DetailChargingGlowHalo);
    }
}
