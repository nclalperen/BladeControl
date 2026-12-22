using System.Windows;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Controls;

/// <summary>Only the shape, so that the tests can be built. Nothing works yet.</summary>
public sealed class CurveChart : FrameworkElement
{
    public CurvePicture? Picture { get; set; }
}
