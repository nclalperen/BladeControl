namespace BladeControl.UI.Services;

/// <summary>What a command does with something that must not go on while the laptop is changed.</summary>
public enum AtChange
{
    /// <summary>It ends first, and only then the command is sent.</summary>
    EndsFirst,

    /// <summary>It is told to end, and the command is sent at once: a way out never waits.</summary>
    EndsBeside,

    /// <summary>It goes on.</summary>
    GoesOn
}

/// <summary>Something that ends when the mode, the levels or the cooling is changed.</summary>
public interface IEndsBeforeAChange
{
    bool IsRunning { get; }

    /// <summary>
    /// Tells it to end. The task is done when it has, and after a few seconds in any case.
    /// </summary>
    Task EndForChangeAsync();
}
