using System;
using ArcanumLib.Logging;
using Vintagestory.API.Common;

namespace ArcanumLib.Core;

/// <summary>
/// Instance-based runtime for ArcanumLib. Each world load creates a new runtime
/// that owns the <see cref="ArcanumServiceRegistry" /> and coordinates lifecycle disposal.
/// The static facades (<see cref="ArcanumServices" />, <see cref="ArcanumLifecycle" />)
/// delegate to <see cref="Current" /> for backward compatibility.
/// </summary>
public sealed class ArcanumRuntime : IDisposable
{
    private static ArcanumRuntime? _current;
    private static readonly object _currentLock = new();
    private static IArcanumRuntimeProvider? _provider;
    private bool _disposed;
    private int _registeredWorldRegistries;
    private readonly System.Collections.Generic.HashSet<EnumAppSide> _sides = new();

    /// <summary>
    /// The active runtime instance, or <c>null</c> if no world is loaded.
    /// Accessing this property does not auto-create a runtime; use <see cref="Activate" /> instead.
    /// When a provider has been registered via <see cref="SetProvider" />, the provider is
    /// consulted first; otherwise the static field is used.
    /// </summary>
    public static ArcanumRuntime? Current
    {
        get
        {
            var provider = _provider;
            if (provider != null)
            {
                return provider.Current;
            }

            lock (_currentLock)
            {
                return _current;
            }
        }
    }

    /// <summary>
    /// The service registry for this runtime.
    /// </summary>
    public ArcanumServiceRegistry Services { get; }

    /// <summary>
    /// The core API for the current side, or <c>null</c> if not yet initialized.
    /// </summary>
    public ICoreAPI? Api { get; internal set; }

    /// <summary>
    /// The application side this runtime is running on.
    /// </summary>
    public EnumAppSide Side { get; internal set; }

    /// <summary>
    /// True after the runtime has been fully initialized via <see cref="Initialize" />.
    /// </summary>
    public bool IsInitialized { get; private set; }

    /// <summary>
    /// Creates a new runtime instance without activating it.
    /// </summary>
    public ArcanumRuntime()
    {
        Services = new ArcanumServiceRegistry();
    }

    /// <summary>
    /// Creates a new runtime, sets it as <see cref="Current" />, and returns it.
    /// If a runtime is already active, it is disposed first.
    /// </summary>
    /// <returns>The newly activated runtime.</returns>
    public static ArcanumRuntime Activate()
    {
        lock (_currentLock)
        {
            _current?.Dispose();
            var runtime = new ArcanumRuntime();
            _current = runtime;
            return runtime;
        }
    }

    /// <summary>
    /// Returns the runtime for <paramref name="side" />. In singleplayer the client and the
    /// server run in one process: the side that starts second joins the runtime of the first
    /// (services are kept apart by scope) instead of disposing it. A side that is already
    /// part of the active runtime (a new world on the same side) gets a fresh runtime.
    /// </summary>
    /// <param name="side">The side that is starting.</param>
    /// <returns>The runtime this side should use.</returns>
    public static ArcanumRuntime Join(EnumAppSide side)
    {
        lock (_currentLock)
        {
            if (_current != null && !_current._disposed && _current._sides.Count > 0 && !_current._sides.Contains(side))
            {
                _current._sides.Add(side);
                return _current;
            }

            var runtime = Activate();
            runtime._sides.Add(side);
            return runtime;
        }
    }

    /// <summary>
    /// Releases <paramref name="side" /> from this runtime and disposes it once no side uses it.
    /// </summary>
    /// <param name="side">The side that is shutting down.</param>
    public void Leave(EnumAppSide side)
    {
        lock (_currentLock)
        {
            if (!_sides.Remove(side) || _disposed) return;
            if (_sides.Count > 0)
            {
                Side = _sides.First();
                Api = Services.Get<ICoreAPI>(Side == EnumAppSide.Client ? ArcanumServiceScope.Client : ArcanumServiceScope.Server);
                if (Api != null) Services.Register(Api, ArcanumServiceScope.Global);
                return;
            }
        }

        Dispose();
    }

    internal void RegisterWorldRegistriesOnce()
    {
        if (Interlocked.Exchange(ref _registeredWorldRegistries, 1) == 0)
            ArcanumLibModSystem.RegisterWorldRegistries();
    }

    /// <summary>
    /// Marks the runtime as initialized and runs all pending lifecycle init handlers.
    /// </summary>
    public void Initialize()
    {
        if (IsInitialized) return;
        IsInitialized = true;
        ArcanumLifecycle.InitializeAll();
    }

    /// <summary>
    /// Disposes the runtime: runs lifecycle disposal, shuts down all services,
    /// and clears <see cref="Current" /> if this instance is the active one.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            ArcanumLifecycle.DisposeAll();
        }
        catch (Exception ex)
        {
            StaticLogSink.Log($"[ArcanumLib] Lifecycle disposal failed: {ex.Message}");
        }

        Services.Dispose();

        lock (_currentLock)
        {
            if (_current == this)
            {
                _current = null;
            }
        }
    }

    /// <summary>
    /// Registers a custom runtime provider that overrides the default static
    /// <see cref="Current" /> resolution. Pass <c>null</c> to revert to the
    /// default static-field behavior. Intended for test isolation.
    /// </summary>
    /// <param name="provider">The provider to use, or <c>null</c> to clear.</param>
    public static void SetProvider(IArcanumRuntimeProvider? provider)
    {
        _provider = provider;
    }

    /// <summary>
    /// Disposes and clears the current runtime (including any provider-backed
    /// resolution) and clears the provider. Intended for test cleanup.
    /// </summary>
    public static void Reset()
    {
        _provider = null;
        lock (_currentLock)
        {
            _current?.Dispose();
            _current = null;
        }
    }
}

/// <summary>
/// Provides a custom resolution strategy for <see cref="ArcanumRuntime.Current" />,
/// allowing tests or multi-world hosts to inject their own runtime without
/// touching the static field.
/// </summary>
public interface IArcanumRuntimeProvider
{
    /// <summary>
    /// The runtime instance this provider resolves, or <c>null</c> if none is active.
    /// </summary>
    ArcanumRuntime? Current { get; }
}
