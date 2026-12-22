using System.Windows;
using System.Windows.Controls;

namespace BladeControl.UI.Views;

/// <summary>Who controls the fans, and Stop. Both windows have one that never scrolls away.</summary>
public partial class FirstLineView : UserControl
{
    public static readonly DependencyProperty IsNarrowProperty = DependencyProperty.Register(
        nameof(IsNarrow),
        typeof(bool),
        typeof(FirstLineView),
        new PropertyMetadata(false));

    public FirstLineView()
    {
        InitializeComponent();
    }

    /// <summary>Set in the small panel, where the button goes below the words of a filled line.</summary>
    public bool IsNarrow
    {
        get => (bool)GetValue(IsNarrowProperty);
        set => SetValue(IsNarrowProperty, value);
    }
}
