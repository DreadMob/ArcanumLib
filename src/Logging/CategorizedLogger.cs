using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ArcanumLib.Caching;
using ArcanumLib.Core;
using Vintagestory.API.Common;

namespace ArcanumLib.Logging;

/// <summary>
/// Interface for a categorized file logger.
/// </summary>
public interface ICategorizedLogger : IDisposable
{
    /// <summary>Current logging configuration.</summary>
    LogConfig Config { get; }

    /// <summary>
    /// Write an explicitly important event. Goes to both the category file and the consolidated important.log.
    /// </summary>
    void Important(string category, string message, Exception? ex = null);

    /// <summary>
    /// Write an error. Errors go to the category file, important.log and the console.
    /// </summary>
    void Error(string category, string message, Exception? ex = null);

    /// <summary>
    /// Write a warning. Warnings go to the category file and the consolidated important.log.
    /// </summary>
    void Warning(string category, string message, Exception? ex = null);

    /// <summary>
    /// Write an informational log entry to the category file only.
    /// </summary>
    void Info(string category, string message);

    /// <summary>
    /// Write a debug log entry (throttled to avoid per-tick bloat).
    /// </summary>
    void Debug(string category, string message);

    /// <summary>
    /// Write a structured log entry with key-value pairs.
    /// </summary>
    void Structured(string category, string eventType, params (string key, string value)[] fields);

    /// <summary>
    /// Flush all log writers immediately.
    /// </summary>
    void FlushAll();

    /// <summary>
    /// Applies a new config to the logger, updating the log path if needed.
    /// </summary>
    /// <param name="config">The config value.</param>
    void ApplyConfig(LogConfig config);
}

/// <summary>
/// Categorized file logger for Vintage Story mods. Writes structured logs to
/// categorized files in a configurable subfolder of the game's Logs directory.
/// All warnings/errors and explicitly important events are also copied to
/// <c>important.log</c>. Thread-safe, with periodic auto-flush and debug throttling.
/// </summary>
/// <remarks>
/// Consumers should call <see cref="Init" /> during mod startup and
/// <see cref="Dispose" /> (or let the singleton dispose itself) on shutdown.
/// Categories are arbitrary strings supplied by the consumer — for example
/// <c>"combat"</c>, <c>"economy/trades"</c>, <c>"system/errors"</c>.
/// Subcategories are created automatically using the forward slash separator.
/// </remarks>
public sealed class CategorizedLogger : ICategorizedLogger, IDisposable
{
    /// <summary>
    /// Singleton instance. Backed by <see cref="ArcanumServices" />.
    /// Published by <see cref="Init" /> and cleared by <see cref="Dispose" />.
    /// </summary>
    public static ICategorizedLogger? Instance
        => ArcanumServices.Get<ICategorizedLogger>();

    /// <summary>
    /// Initializes the singleton with the given API, config, and log subfolder name.
    /// Disposes any previous instance and creates fresh log files.
    /// </summary>
    /// <param name="api">The core API used to resolve the log directory and mirror to console.</param>
    /// <param name="config">Optional config. Defaults to <see cref="LogMode.Production" /> with file logging enabled.</param>
    /// <param name="logFolderName">Name of the subfolder inside the game's Logs directory.</param>
    /// <param name="consolePrefix">Prefix used in console mirror messages, e.g. <c>[ModName]</c>.</param>
    public static void Init(ICoreAPI api, LogConfig? config = null, string logFolderName = "mod", string consolePrefix = "CategorizedLogger")
    {
        Instance?.Dispose();
        var logger = new CategorizedLogger(api, config, logFolderName, consolePrefix);
        ArcanumServices.Register(logger);
        ArcanumServices.Register<ICategorizedLogger>(logger);
        api?.Logger?.Notification("[{0}] Singleton initialized (mode: {1}, folder: {2}).",
            consolePrefix, logger.Config.Mode, logFolderName);
    }

    /// <summary>
    /// Applies a new config to the current instance, updating the log path if needed.
    /// </summary>
    /// <param name="config">The config value.</param>
    public static void ApplyConfig(LogConfig config)
    {
        if (config == null) return;
        Instance?.ApplyConfig(config);
    }

    /// <summary>
    /// Applies a new config to this logger, updating the log path if needed.
    /// </summary>
    /// <param name="config">The config value.</param>
    void ICategorizedLogger.ApplyConfig(LogConfig config)
    {
        if (config == null) return;
        lock (gate)
        {
            if (disposed) return;
            Config = config;
            debugWindows.Clear();
            UpdateBaseLogPath();
            if (baseLogPath == null) CloseWriters();
        }
        api?.Logger?.Notification("[{0}] Config applied (mode: {1}).", _consolePrefix, config.Mode);
    }

    private readonly ICoreAPI api;
    private readonly string _logFolderName;
    private readonly string _consolePrefix;
    private string? baseLogPath;
    // A flush, config change or disposal must never race a write to the same StreamWriter.
    private readonly object gate = new();
    private readonly Dictionary<string, StreamWriter> writers = new();
    private readonly CooldownCache<(string Category, string Message)> debugWindows = new();
    private long lastFlushMs;
    private bool disposed;

    /// <summary>
    /// Current logging configuration.
    /// </summary>
    public LogConfig Config { get; private set; } = new();

    /// <summary>
    /// Creates a categorized logger.
    /// </summary>
    /// <param name="api">The core API used to resolve the log directory and mirror to console.</param>
    /// <param name="config">Optional config. Defaults to <see cref="LogMode.Production" /> with file logging enabled.</param>
    /// <param name="logFolderName">Name of the subfolder inside the game's Logs directory.</param>
    /// <param name="consolePrefix">Prefix used in console mirror messages, e.g. <c>[ModName]</c>.</param>
    public CategorizedLogger(ICoreAPI api, LogConfig? config = null, string logFolderName = "mod", string consolePrefix = "CategorizedLogger")
    {
        this.api = api;
        this._logFolderName = logFolderName ?? "mod";
        this._consolePrefix = consolePrefix ?? "CategorizedLogger";
        if (config != null) Config = config;
        UpdateBaseLogPath();
        api?.Logger?.Notification($"[{_consolePrefix}] Initialized. File logging: {(Config.EnableFileLog ? "enabled" : "disabled")}.");
    }

    private void UpdateBaseLogPath()
    {
        if (!Config.EnableFileLog)
        {
            baseLogPath = null;
            return;
        }

        string dataPath = api.GetOrCreateDataPath("Logs");
        if (string.IsNullOrWhiteSpace(dataPath))
        {
            api?.Logger?.Warning("[{0}] GetOrCreateDataPath('Logs') returned null; file logging disabled.", _consolePrefix);
            baseLogPath = null;
            return;
        }
        baseLogPath = Path.Combine(dataPath, _logFolderName);

        try
        {
            if (!string.IsNullOrWhiteSpace(baseLogPath))
                Directory.CreateDirectory(baseLogPath);
            api?.Logger?.Notification($"[{_consolePrefix}] Logs directory: {baseLogPath}");
        }
        catch (Exception ex)
        {
            api?.Logger?.Error("[{0}] Failed to create logs directory {1}: {2}", _consolePrefix, baseLogPath, ex);
            baseLogPath = null;
        }
    }

    /// <summary>
    /// Write an explicitly important event. Goes to both the category file and the consolidated important.log.
    /// </summary>
    /// <param name="category">The category value.</param>
    /// <param name="message">The message.</param>
    /// <param name="ex">The ex value.</param>
    public void Important(string category, string message, Exception? ex = null)
    {
        var fullMessage = BuildMessage(message, ex);
        if (Config.EnableFileLog)
        {
            WriteImportant(category, "IMPORTANT", fullMessage);
            if (!string.Equals(category, "important", StringComparison.OrdinalIgnoreCase))
                WriteLog(category, "INFO", fullMessage);
        }
        if (ShouldMirrorToConsoleImportant())
            api?.Logger?.Notification($"[{_consolePrefix}/{category}] {fullMessage}");
    }

    /// <summary>
    /// Write an error. Errors go to the category file, important.log and the console.
    /// </summary>
    /// <param name="category">The category value.</param>
    /// <param name="message">The message.</param>
    /// <param name="ex">The ex value.</param>
    public void Error(string category, string message, Exception? ex = null)
    {
        var fullMessage = BuildMessage(message, ex);
        if (Config.EnableFileLog)
        {
            WriteLog(category, "ERROR", fullMessage);
            WriteImportant(category, "ERROR", fullMessage);
        }
        api?.Logger?.Error($"[{_consolePrefix}/{category}] {fullMessage}");
    }

    /// <summary>
    /// Write a warning. Warnings go to the category file and the consolidated important.log.
    /// </summary>
    /// <param name="category">The category value.</param>
    /// <param name="message">The message.</param>
    /// <param name="ex">The ex value.</param>
    public void Warning(string category, string message, Exception? ex = null)
    {
        var fullMessage = BuildMessage(message, ex);
        if (Config.EnableFileLog)
        {
            WriteLog(category, "WARN", fullMessage);
            WriteImportant(category, "WARN", fullMessage);
        }
        if (ShouldMirrorToConsoleWarning())
            api?.Logger?.Warning($"[{_consolePrefix}/{category}] {fullMessage}");
    }

    /// <summary>
    /// Write an informational log entry to the category file only.
    /// </summary>
    /// <param name="category">The category value.</param>
    /// <param name="message">The message.</param>
    public void Info(string category, string message)
    {
        if (Config.EnableFileLog)
            WriteLog(category, "INFO", message);
        if (ShouldMirrorToConsoleInfo())
            api?.Logger?.Notification($"[{_consolePrefix}/{category}] {message}");
    }

    /// <summary>
    /// Write a debug log entry (throttled by <see cref="LogConfig.DebugThrottleMs" /> to avoid per-tick bloat).
    /// </summary>
    /// <param name="category">The category value.</param>
    /// <param name="message">The message.</param>
    public void Debug(string category, string message)
    {
        if (Config.Mode != LogMode.Debug && Config.Mode != LogMode.Verbose)
            return;
        if (ShouldThrottle(category, message))
            return;
        if (Config.EnableFileLog)
            WriteLog(category, "DEBUG", message);
        if (ShouldMirrorToConsoleDebug())
            api?.Logger?.Debug($"[{_consolePrefix}/{category}] {message}");
    }

    /// <summary>
    /// Write a structured log entry with key-value pairs.
    /// </summary>
    /// <param name="category">The category value.</param>
    /// <param name="eventType">The event type value.</param>
    /// <param name="fields">The collection of fields values.</param>
    public void Structured(string category, string eventType, params (string key, string value)[] fields)
    {
        var sb = new StringBuilder();
        sb.Append($"[{eventType}]");

        foreach (var (key, value) in fields)
        {
            sb.Append($" {key}={value}");
        }

        var line = sb.ToString();
        if (Config.EnableFileLog)
        {
            WriteLog(category, "STRUCTURED", line);
            WriteImportant(category, "STRUCTURED", line);
        }
        if (ShouldMirrorToConsoleInfo())
            api?.Logger?.Notification($"[{_consolePrefix}/{category}] {line}");
    }

    private static string BuildMessage(string message, Exception? ex)
    {
        return ex != null
            ? $"{message} | Exception: {ex}"
            : message;
    }

    private void WriteImportant(string category, string level, string message)
    {
        WriteLog("important", level, $"[{category}] {message}");
    }

    private bool ShouldMirrorToConsoleImportant()
    {
        return Config.Mode == LogMode.Debug || Config.Mode == LogMode.Verbose;
    }

    private bool ShouldMirrorToConsoleWarning()
    {
        return Config.Mode == LogMode.Debug || Config.Mode == LogMode.Verbose;
    }

    private bool ShouldMirrorToConsoleInfo()
    {
        return Config.Mode == LogMode.Verbose;
    }

    private bool ShouldMirrorToConsoleDebug()
    {
        return Config.Mode == LogMode.Verbose;
    }

    private long NowMs()
    {
        try { return api?.World?.ElapsedMilliseconds ?? Environment.TickCount64; }
        catch { return Environment.TickCount64; } // The world may already have unloaded.
    }

    private bool ShouldThrottle(string category, string message)
    {
        lock (gate)
        {
            if (disposed) return true;
            var key = (category, message);
            long now = NowMs();
            int interval = Config.DebugThrottleMs;
            int capacity = Config.MaxDebugKeys;
            if (debugWindows.IsSuppressed(key, now, interval, capacity)) return true;
            if (interval > 0) debugWindows.Record(key, now, capacity);
            return false;
        }
    }

    private void WriteLog(string category, string level, string message)
    {
        try
        {
            lock (gate)
            {
                if (disposed || !Config.EnableFileLog || string.IsNullOrWhiteSpace(baseLogPath)) return;

                var relative = category.Replace("..", "").Replace("\\", "/").Trim('/');
                if (Path.IsPathRooted(relative)) throw new ArgumentException("Expected a relative log category.", nameof(category));
                var logFile = Path.GetFullPath(Path.Combine(baseLogPath, relative + ".log"));
                if (!writers.TryGetValue(logFile, out var writer))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
                    writer = new StreamWriter(logFile, append: true);
                    writers.Add(logFile, writer);
                    api?.Logger?.Debug($"[{_consolePrefix}] Created log file: {logFile}");
                }

                writer.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}");
                long now = NowMs();
                if (now < lastFlushMs || now - lastFlushMs >= Config.FlushIntervalMs) FlushWriters(now);
            }
        }
        catch (Exception ex)
        {
            api?.Logger?.Error("[{0}] Failed to write log for category '{1}': {2}", _consolePrefix, category, ex);
        }
    }

    private void FlushWriters(long now)
    {
        foreach (var writer in writers.Values)
        {
            try { writer.Flush(); }
            catch (Exception ex) { api?.Logger?.Warning("[{0}] Failed to flush writer: {1}", _consolePrefix, ex); }
        }
        lastFlushMs = now;
    }

    /// <summary>Flush all log writers immediately.</summary>
    public void FlushAll()
    {
        lock (gate)
        {
            if (!disposed) FlushWriters(NowMs());
        }
    }

    private void CloseWriters()
    {
        foreach (var writer in writers.Values)
        {
            try { writer.Dispose(); }
            catch (Exception ex) { api?.Logger?.Warning("[{0}] Failed to dispose writer: {1}", _consolePrefix, ex); }
        }
        writers.Clear();
    }

    /// <summary>Releases all resources used by the current object.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            CloseWriters();
            debugWindows.Clear();
        }
        try
        {
            api?.Logger?.Notification("[{0}] Disposed and all logs flushed.", _consolePrefix);
        }
        finally
        {
            // Only this instance's own registrations: a private logger (or an older one) must not remove the registered one.
            var registry = ArcanumRuntime.Current?.Services;
            registry?.UnregisterInstance<CategorizedLogger>(this);
            registry?.UnregisterInstance<ICategorizedLogger>(this);
        }
    }
}
