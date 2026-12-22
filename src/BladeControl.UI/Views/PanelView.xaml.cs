using System.Windows;
using System.Windows.Controls;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Views;

/// <summary>
/// The readings, performance, cooling and the bottom line. It is a part of its own so that the full
/// window can hold it too.
/// </summary>
public partial class PanelView : UserControl
{
    public PanelView() => InitializeComponent();

    /// <summary>Asks for the full window, on this page or on the one it showed last.</summary>
    public event Action<PageViewModel?>? FullWindowRequested;

    private CompactControlViewModel Model => (CompactControlViewModel)DataContext;

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        FullWindowRequested?.Invoke(Model.SettingsPage);

    private void OnDiagnosticsClick(object sender, RoutedEventArgs e) =>
        FullWindowRequested?.Invoke(Model.DiagnosticsPage);

    private void OnFullWindowClick(object sender, RoutedEventArgs e) =>
        FullWindowRequested?.Invoke(null);

    private void OnReasonClick(object sender, RoutedEventArgs e) =>
        FullWindowRequested?.Invoke(Model.OperationPage);
}
