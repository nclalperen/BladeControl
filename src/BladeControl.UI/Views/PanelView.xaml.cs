using System.Windows;
using System.Windows.Controls;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Views;

/// <summary>
/// The readings, performance, cooling and the bottom line: the part that both windows have.
/// </summary>
public partial class PanelView : UserControl
{
    public PanelView() => InitializeComponent();

    /// <summary>Asks for this page of the full window.</summary>
    public event Action<PageViewModel>? PageRequested;

    /// <summary>Asks for the full window from the small one, and the other way round.</summary>
    public event Action? OtherWindowRequested;

    private CompactControlViewModel Model => (CompactControlViewModel)DataContext;

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        PageRequested?.Invoke(Model.SettingsPage);

    private void OnDiagnosticsClick(object sender, RoutedEventArgs e) =>
        PageRequested?.Invoke(Model.DiagnosticsPage);

    /// <summary>Also for "Why?": the full window has the whole message above every page.</summary>
    private void OnOtherWindowClick(object sender, RoutedEventArgs e) =>
        OtherWindowRequested?.Invoke();
}
