using System;

namespace ArcanumLib.Logging;

/// <summary>
/// Centralized logging configuration. Simple: pick a mode and toggle file logging.
/// </summary>
public class LogConfig
{
    /// <summary>Logging verbosity mode.</summary>
    public LogMode Mode { get; set; } = LogMode.Production;

    /// <summary>If false, all file logging is disabled. Errors still go to console.</summary>
    public bool EnableFileLog { get; set; } = true;

    /// <summary>Milliseconds between automatic flushes on write. Zero flushes every write.</summary>
    public int FlushIntervalMs
    {
        get;
        set { ArgumentOutOfRangeException.ThrowIfNegative(value); field = value; }
    } = 5000;

    /// <summary>Quiet period for an identical category and debug message. Zero disables suppression.</summary>
    public int DebugThrottleMs
    {
        get;
        set { ArgumentOutOfRangeException.ThrowIfNegative(value); field = value; }
    } = 1000;

    /// <summary>Maximum distinct debug messages retained for throttling. Oldest entries leave first.</summary>
    public int MaxDebugKeys
    {
        get;
        set { ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); field = value; }
    } = 4096;
}
