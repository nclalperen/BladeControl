namespace BladeControl.UI.ViewModels;

/// <summary>What a mode, a level or a cooling shows about itself.</summary>
public enum ChoiceMark
{
    /// <summary>An ordinary choice, such as which curve to edit, that is simply chosen or not.</summary>
    Plain,

    NotInUse,

    /// <summary>In use, and the service says so. Has a tick.</summary>
    InUse,

    /// <summary>Chosen and not applied yet. Has a dashed edge.</summary>
    Chosen
}
