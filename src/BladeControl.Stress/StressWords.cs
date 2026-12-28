namespace BladeControl.Stress;

// The app and the command line send and receive these names as they are written here. Changing one
// breaks a program of another version.

/// <summary>What the load is on.</summary>
public enum StressLoadKind
{
    Cpu,
    Gpu,
    Both
}

/// <summary>What the test is doing now.</summary>
public enum StressPhase
{
    /// <summary>Goes up as soon as the readings allow it.</summary>
    Climbing,

    /// <summary>At the wanted strength.</summary>
    Holding,

    /// <summary>Below it, because of heat or of slow readings. Ordinary, and not a fault.</summary>
    HeldBack,

    /// <summary>Told to end, and not yet confirmed gone.</summary>
    Stopping
}

/// <summary>What keeps the load below the wanted strength.</summary>
public enum StressHeldBackBy
{
    CpuHeat,
    GpuHeat,
    SlowReading
}

/// <summary>Why the owner wants the test to end.</summary>
public enum StressStopRequest
{
    User,
    Hidden,
    ModeChange,
    SignOut
}

/// <summary>Why a test ended.</summary>
public enum StressEndReason
{
    TimeOver,
    StoppedByUser,
    CpuHeat,
    GpuHeat,

    /// <summary>The laptop took the fans over because of an emergency.</summary>
    Emergency,

    /// <summary>The service reports a fault.</summary>
    Fault,

    /// <summary>Dynamic or Fixed ended.</summary>
    FanControlEnded,

    /// <summary>The mode, a level or the kind of cooling is not that of the start.</summary>
    ModeChanged,

    /// <summary>The service does not answer, or it was started anew.</summary>
    NoContact,

    /// <summary>A temperature is missing or impossible, or no new ones came.</summary>
    NoReadings,
    SlowReadings,
    OnBattery,
    Sleep,

    /// <summary>Windows was locked, or another user is at the screen.</summary>
    Locked,
    SignOut,

    /// <summary>The owner gave no sign of life any more.</summary>
    OwnerSilent,
    Hidden,

    /// <summary>The guard was too late to renew its permission, or failed itself.</summary>
    GuardLate,

    /// <summary>
    /// The load went on although its time or its permission was over, and nothing else ended the
    /// test. After every other reason that one stays, and only <see cref="StressEnded.LoadGone"/>
    /// tells.
    /// </summary>
    LoadStuck,

    /// <summary>The load reported an error or a wrong result, or does nothing.</summary>
    LoadFault,

    /// <summary>The owner sent something that is not understood.</summary>
    BadOrder,

    /// <summary>For the owner only: the process of the test is gone without a word.</summary>
    ProcessLost
}

/// <summary>Why a test does not start.</summary>
public enum StressRefusal
{
    ServiceMissing,
    ServiceTooOld,
    Emergency,
    Fault,

    /// <summary>Fan control is starting or stopping.</summary>
    Busy,

    /// <summary>Fixed may be on, and nobody watches its temperatures.</summary>
    FixedUnwatched,
    NoReadings,
    CpuTooWarm,
    GpuTooWarm,
    OnBattery,
    AlreadyRunning,
    NoSuitableProcessor,
    NoSuitableGraphicsCard,

    /// <summary>For the owner only.</summary>
    ProgramMissing,

    /// <summary>For the owner only.</summary>
    OtherVersion,

    /// <summary>Custom with CPU Boost, for load on the processor.</summary>
    CpuBoost,

    /// <summary>Windows would not free a graphics card that hangs.</summary>
    GraphicsRescueOff,
    Sleep,
    Locked,

    /// <summary>This version puts no load on any graphics card.</summary>
    GraphicsLoadOff
}
