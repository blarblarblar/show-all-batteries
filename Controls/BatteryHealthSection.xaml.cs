using System.Windows.Controls;

namespace ShowAllBatteries.Controls;

/// <summary>
/// Dormant Battery Health UI section (overall health, relative max capacity, charge cycles).
/// Kept uninstantiated out of DeviceDetailView until peripheral vendors expose battery health APIs.
/// </summary>
public partial class BatteryHealthSection : System.Windows.Controls.UserControl
{
    public BatteryHealthSection()
    {
        InitializeComponent();
    }
}
