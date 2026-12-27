using System;
using System.IO;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace ArcanumLib.Persistence;

/// <summary>
/// Result of loading or saving a mod config.
/// </summary>
public enum ConfigResultKind
{
    /// <summary>Operation succeeded.</summary>
    Success,
    /// <summary>Config file was missing; defaults were used.</summary>
    DefaultsUsed,
    /// <summary>Config file existed but could not be parsed; defaults were used on the first load, a reload keeps the previous config.</summary>
    ParseFailed,
    /// <summary>Validation failed; the invalid config was rejected (defaults on the first load, the previous config on a reload).</summary>
    ValidationFailed,
    /// <summary>An I/O error occurred.</summary>
    IOError,
    /// <summary>The consumer rejected the proposed config by throwing from onLoaded.</summary>
    CallbackFailed
}

/// <summary>
/// Outcome of a config load or save operation.
/// </summary>
public readonly struct ConfigResult
{
    /// <summary>
    /// Whether the operation succeeded (kind is Success or DefaultsUsed).
    /// </summary>
    public bool IsSuccess => Kind == ConfigResultKind.Success || Kind == ConfigResultKind.DefaultsUsed;

    /// <summary>
    /// The result kind.
    /// </summary>
    public ConfigResultKind Kind { get; }

    /// <summary>
    /// Human-readable message describing the outcome, including errors.
    /// </summary>
    public string? Message { get; }

    /// <summary>Creates a config result with the given kind and optional message.</summary>
    /// <param name="kind">The outcome kind.</param>
    /// <param name="message">Optional human-readable message describing the outcome.</param>
    public ConfigResult(ConfigResultKind kind, string? message = null)
    {
        Kind = kind;
        Message = message;
    }

    /// <summary>Returns a successful config result.</summary>
    /// <returns>A successful <see cref="ConfigResult" />.</returns>
    public static ConfigResult Success() => new(ConfigResultKind.Success);
    /// <summary>Returns a result indicating default values were used because no config file was found.</summary>
    /// <param name="msg">Optional human-readable message.</param>
    /// <returns>A <see cref="ConfigResult" /> with <see cref="ConfigResultKind.DefaultsUsed" />.</returns>
    public static ConfigResult DefaultsUsed(string? msg = null) => new(ConfigResultKind.DefaultsUsed, msg);
    /// <summary>Returns a result indicating the config file could not be parsed.</summary>
    /// <param name="msg">Optional human-readable message describing the parse error.</param>
    /// <returns>A <see cref="ConfigResult" /> with <see cref="ConfigResultKind.ParseFailed" />.</returns>
    public static ConfigResult ParseFailed(string? msg = null) => new(ConfigResultKind.ParseFailed, msg);
    /// <summary>Returns a result indicating the config failed validation.</summary>
    /// <param name="msg">Optional human-readable message describing the validation failure.</param>
    /// <returns>A <see cref="ConfigResult" /> with <see cref="ConfigResultKind.ValidationFailed" />.</returns>
    public static ConfigResult ValidationFailed(string? msg = null) => new(ConfigResultKind.ValidationFailed, msg);
    /// <summary>Returns a result indicating an I/O error occurred while reading or writing the config.</summary>
    /// <param name="msg">Optional human-readable message describing the I/O error.</param>
    /// <returns>A <see cref="ConfigResult" /> with <see cref="ConfigResultKind.IOError" />.</returns>
    public static ConfigResult IOError(string? msg = null) => new(ConfigResultKind.IOError, msg);
}

/// <summary>
/// Typed wrapper around the Vintage Story mod config system.
/// Loads and saves a JSON config of type <typeparamref name="T" /> with optional
/// validation, default fallback, and automatic migration hooks.
/// </summary>
/// <typeparam name="T">The config type. Must be JSON-serializable with Newtonsoft.Json.</typeparam>
public sealed class ModConfig<T> where T : class, new()
{
    private readonly ICoreAPI _api;
    private readonly string _filename;
    private readonly System.Func<T, bool>? _validate;
    private readonly System.Action<T>? _onLoaded;
    private readonly JsonSerializerSettings _serializerSettings;
    private bool _loaded;
    private bool _brokenFileOnDisk;

    /// <summary>
    /// The currently loaded config. Falls back to a new <c>T()</c> if the first load failed;
    /// a failed reload keeps the previous value.
    /// </summary>
    public T Current { get; internal set; }

    /// <summary>
    /// Creates a config wrapper.
    /// </summary>
    /// <param name="api">The core API.</param>
    /// <param name="filename">The config filename (e.g. <c>MyModConfig.json</c>).</param>
    /// <param name="validate">Optional validation predicate. If it returns false, defaults are used.</param>
    /// <param name="onLoaded">Optional callback invoked after a successful load (including defaults).</param>
    /// <param name="serializerSettings">Optional JSON serializer settings. Defaults to standard VS settings.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="api" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="filename" /> is invalid.</exception>
    public ModConfig(
        ICoreAPI api,
        string filename,
        System.Func<T, bool>? validate = null,
        System.Action<T>? onLoaded = null,
        JsonSerializerSettings? serializerSettings = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        if (string.IsNullOrWhiteSpace(filename))
            throw new ArgumentException("Filename cannot be empty.", nameof(filename));
        _filename = filename;
        _validate = validate;
        _onLoaded = onLoaded;
        _serializerSettings = serializerSettings ?? new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore
        };

        Current = new T();
    }

    /// <summary>
    /// The file name the broken config file is copied to before <see cref="Save" /> overwrites it.
    /// </summary>
    public string BrokenFilename => BrokenFilenameFor(_filename);

    private ConfigResult Apply(T candidate, ConfigResult success)
    {
        var previous = Current;
        Current = candidate;
        try
        {
            _onLoaded?.Invoke(candidate);
            _loaded = true;
            return success;
        }
        catch (Exception ex)
        {
            Current = previous;
            string message = $"Config callback for '{_filename}' failed: {ex.Message}";
            _api.Logger?.Error("[ArcanumLib] {0}", message);
            return new ConfigResult(ConfigResultKind.CallbackFailed, message);
        }
    }

    /// <summary>
    /// Loads the config from disk. If the file is missing, <c>new T()</c> is used. If it is invalid, the first load
    /// falls back to <c>new T()</c> and a later load keeps the previous <see cref="Current" />; the invalid file is
    /// copied to <see cref="BrokenFilename" /> before the next <see cref="Save" /> overwrites it. Returns the load result.
    /// </summary>
    /// <returns>The load.</returns>
    public ConfigResult Load()
    {
        try
        {
            T? loaded = _api.LoadModConfig<T>(_filename);
            if (loaded == null)
            {
                _brokenFileOnDisk = false;
                _api.Logger?.Notification("[ArcanumLib] Config '{0}' not found; using defaults.", _filename);
                return Apply(new T(), ConfigResult.DefaultsUsed($"Config '{_filename}' not found."));
            }

            if (_validate != null && !_validate(loaded))
            {
                _brokenFileOnDisk = true;
                string kept = ApplyFallback();
                _api.Logger?.Error("[ArcanumLib] Config '{0}' failed validation; {1}.", _filename, kept);
                return ConfigResult.ValidationFailed($"Config '{_filename}' failed validation; {kept}.");
            }

            _brokenFileOnDisk = false;
            return Apply(loaded, ConfigResult.Success());
        }
        catch (Exception ex)
        {
            _brokenFileOnDisk = true;
            string kept = ApplyFallback();
            _api.Logger?.Error("[ArcanumLib] Failed to load config '{0}': {1}; {2}.", _filename, ex.Message, kept);
            return ConfigResult.ParseFailed($"Failed to load config '{_filename}': {ex.Message}; {kept}.");
        }
    }

    /// <summary>Uses defaults on the first load, keeps the live config afterwards. Returns what happened.</summary>
    private string ApplyFallback()
    {
        if (_loaded) return "keeping the previous config";

        return Apply(new T(), ConfigResult.DefaultsUsed()).IsSuccess
            ? "using defaults" : "defaults rejected by the config callback";
    }

    /// <summary>
    /// Saves the current config to disk. When the file on disk failed to load, it is first copied to
    /// <see cref="BrokenFilename" />; if that copy fails, nothing is written and an IO error is returned.
    /// </summary>
    /// <returns>The save.</returns>
    public ConfigResult Save()
    {
        if (_brokenFileOnDisk)
        {
            string? backupError = BackUpBrokenFile();
            if (backupError != null)
            {
                _api.Logger?.Error("[ArcanumLib] Not saving config '{0}': the invalid file on disk could not be backed up ({1}).", _filename, backupError);
                return ConfigResult.IOError($"Not saving config '{_filename}': backup failed ({backupError}).");
            }
            _brokenFileOnDisk = false;
        }

        try
        {
            string json = JsonConvert.SerializeObject(Current, _serializerSettings);
            // (data, filename) — the arguments used to be swapped, which wrote nothing
            _api.StoreModConfig(new Vintagestory.API.Datastructures.JsonObject(Newtonsoft.Json.Linq.JToken.Parse(json)), _filename);
            return ConfigResult.Success();
        }
        catch (Exception ex)
        {
            _api.Logger?.Warning("[ArcanumLib] Failed to save config '{0}': {1}", _filename, ex.Message);
            return ConfigResult.IOError($"Failed to save config '{_filename}': {ex.Message}");
        }
    }

    /// <summary>
    /// Copies the config file that failed to load to <see cref="BrokenFilename" />. Valid JSON goes through the
    /// config API; a file that is not JSON at all is copied byte for byte. Returns an error message or null.
    /// </summary>
    private string? BackUpBrokenFile()
    {
        string target = BrokenFilename;
        try
        {
            var raw = _api.LoadModConfig(_filename);
            if (raw != null) _api.StoreModConfig(raw, target);
            _api.Logger?.Warning("[ArcanumLib] Config '{0}' failed to load; it was copied to '{1}' before saving.", _filename, target);
            return null;
        }
        catch (Exception)
        {
            // Not parsable as JSON: copy the file itself.
        }

        try
        {
            string source = Path.Combine(GamePaths.ModConfig, _filename);
            if (!File.Exists(source)) return null;
            string destination = Path.Combine(GamePaths.ModConfig, target);
            File.Copy(source, destination, overwrite: true);
            _api.Logger?.Warning("[ArcanumLib] Config '{0}' failed to load; it was copied to '{1}' before saving.", _filename, target);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>"name.json" → "name.broken.json"; a name without extension gets ".broken.json".</summary>
    internal static string BrokenFilenameFor(string filename)
    {
        string ext = Path.GetExtension(filename);
        if (string.IsNullOrEmpty(ext)) return filename + ".broken.json";
        return filename.Substring(0, filename.Length - ext.Length) + ".broken" + ext;
    }

    /// <summary>
    /// Reloads the config from disk, replacing <see cref="Current" /> on success. On failure the previous
    /// <see cref="Current" /> stays in place and the result reports the failure.
    /// </summary>
    /// <returns>The reload.</returns>
    public ConfigResult Reload() => Load();

    /// <summary>
    /// Serializes the current config to a JSON string.
    /// </summary>
    /// <returns>The to json string, or null if none is found.</returns>
    public string ToJson()
        => JsonConvert.SerializeObject(Current, _serializerSettings);

    /// <summary>
    /// Replaces the current config with a deserialized JSON string and runs validation.
    /// Returns false if validation fails; in that case <see cref="Current" /> is not changed.
    /// </summary>
    /// <param name="json">The json value.</param>
    /// <returns>true if the operation succeeded; otherwise, false.</returns>
    public bool TryApplyJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            T? parsed = JsonConvert.DeserializeObject<T>(json, _serializerSettings);
            if (parsed == null) return false;

            if (_validate != null && !_validate(parsed))
                return false;

            return Apply(parsed, ConfigResult.Success()).IsSuccess;
        }
        catch (Exception ex)
        {
            _api.Logger?.Warning("[ArcanumLib] Failed to apply JSON to config '{0}': {1}", _filename, ex.Message);
            return false;
        }
    }
}
