using System.Windows;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Controls;

/// <summary>What a button or a list item in a row of choices says about itself.</summary>
public static class Choice
{
    /// <summary>In use, only chosen, or neither. The styles draw it.</summary>
    public static readonly DependencyProperty MarkProperty = DependencyProperty.RegisterAttached(
        "Mark",
        typeof(ChoiceMark),
        typeof(Choice),
        new PropertyMetadata(ChoiceMark.Plain));

    /// <summary>
    /// Set around the choices when none of them can be applied, after an emergency or a fault. They
    /// can still be opened to look at.
    /// </summary>
    public static readonly DependencyProperty IsLockedProperty = DependencyProperty.RegisterAttached(
        "IsLocked",
        typeof(bool),
        typeof(Choice),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>Why a choice is locked, for a screen reader. Null when there is nothing to say.</summary>
    public static readonly DependencyProperty LockedHelpProperty = DependencyProperty.RegisterAttached(
        "LockedHelp",
        typeof(string),
        typeof(Choice),
        new PropertyMetadata(null));

    public static string? GetLockedHelp(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(LockedHelpProperty);
    }

    public static void SetLockedHelp(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(LockedHelpProperty, value);
    }

    public static ChoiceMark GetMark(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (ChoiceMark)element.GetValue(MarkProperty);
    }

    public static void SetMark(DependencyObject element, ChoiceMark value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(MarkProperty, value);
    }

    public static bool GetIsLocked(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsLockedProperty);
    }

    public static void SetIsLocked(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsLockedProperty, value);
    }
}
