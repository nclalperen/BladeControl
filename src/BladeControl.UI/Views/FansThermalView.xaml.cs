using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace BladeControl.UI.Views;

public partial class FansThermalView : UserControl
{
    public FansThermalView() => InitializeComponent();

    /// <summary>The table opens below the picture, where it can be out of sight.</summary>
    private void OnCurvePointsClick(object sender, RoutedEventArgs args)
    {
        if (PointsCard.IsVisible)
        {
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(PointsCard.BringIntoView));
        }
    }
}
