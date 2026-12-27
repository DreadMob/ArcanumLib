using System;
using System.Collections.Generic;
using ArcanumLib.Logging;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace ArcanumLib.Core;

/// <summary>
/// Instance-based service registry for ArcanumLib. Each <see cref="ArcanumRuntime" />
/// owns one registry instance. ModSystems register their services during <c>Start*</c>
/// and the registry is cleared when the runtime is disposed.
/// </summary>
public sealed class ArcanumServiceRegistry : IDisposable
{
    private static readonly ArcanumServiceScope[] AllScopes = [ArcanumServiceScope.Global, ArcanumServiceScope.Server, ArcanumServiceScope.Client, ArcanumServiceScope.World];
    private static readonly ArcanumServiceScope[] ServerScopes = [ArcanumServiceScope.Server, ArcanumServiceScope.Global, ArcanumServiceScope.World];
    private static readonly ArcanumServiceScope[] ClientScopes = [ArcanumServiceScope.Client, ArcanumServiceScope.Global, ArcanumServiceScope.World];
    private static readonly ArcanumServiceScope[] SharedScopes = [ArcanumServiceScope.Global, ArcanumServiceScope.World];

    private readonly Dictionary<(Type, ArcanumServiceScope), object> _services = new();
    private readonly object _syncLock = new();
    private readonly HashSet<object> _disposing = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    /// <summary>
    /// Registers or replaces a service of type <typeparamref name="T" /> in the given <paramref name="scope" />.
    /// A replaced instance is disposed unless it is still registered under another type or scope.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="service">The service instance to register.</param>
    /// <param name="scope">The scope the service belongs to.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service" /> is <see langword="null" />.</exception>
    public void Register<T>(T service, ArcanumServiceScope scope = ArcanumServiceScope.Global) where T : class
    {
        if (service == null) throw new ArgumentNullException(nameof(service));

        object? previous;
        lock (_syncLock)
        {
            ObjectDisposedException.ThrowIf(_disposed || _disposing.Contains(service), this);
            var key = (typeof(T), scope);
            _services.TryGetValue(key, out previous);
            if (ReferenceEquals(previous, service)) return;
            _services[key] = service;
        }

        if (previous == null) return;
        // Do not acquire the runtime lock or call external logging code under the registry lock.
        TryDispose(previous);
        ArcanumRuntime.Current?.Api?.Logger?.Warning(
            "[ArcanumLib] Service {0} in scope {1} was replaced.", typeof(T).FullName, scope);
    }

    /// <summary>
    /// Removes the registered service of type <typeparamref name="T" /> from the given <paramref name="scope" /> and disposes it if it is disposable.
    /// An instance that is still registered under another type or scope (for example as both its concrete type and
    /// its interface) is disposed once, when its last registration is removed. An instance whose own
    /// <see cref="IDisposable.Dispose" /> unregisters itself is not disposed again.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="scope">The scope to remove the service from.</param>
    public void Unregister<T>(ArcanumServiceScope scope = ArcanumServiceScope.Global) where T : class
    {
        object? removed;
        lock (_syncLock)
        {
            _services.TryGetValue((typeof(T), scope), out removed);
            _services.Remove((typeof(T), scope));
            if (removed != null && IsRegisteredLocked(removed)) removed = null;
        }
        TryDispose(removed);
    }

    /// <summary>
    /// Removes the registration of type <typeparamref name="T" /> in <paramref name="scope" /> only when it is
    /// <paramref name="instance" />, without disposing it. Used by services that unregister themselves from their own
    /// <see cref="IDisposable.Dispose" />, so a newer instance registered in their place is left alone.
    /// </summary>
    internal bool UnregisterInstance<T>(T instance, ArcanumServiceScope scope = ArcanumServiceScope.Global) where T : class
    {
        lock (_syncLock)
        {
            var key = (typeof(T), scope);
            if (!_services.TryGetValue(key, out var current) || !ReferenceEquals(current, instance)) return false;
            _services.Remove(key);
            return true;
        }
    }

    private bool IsRegisteredLocked(object service)
    {
        foreach (var value in _services.Values)
        {
            if (ReferenceEquals(value, service)) return true;
        }
        return false;
    }

    /// <summary>
    /// Returns the registered service of type <typeparamref name="T" /> from the requested <paramref name="scope" />, or null.
    /// If <paramref name="scope" /> is <c>null</c>, any scope is accepted and the first match is returned,
    /// searching <see cref="ArcanumServiceScope.Global" />, <see cref="ArcanumServiceScope.Server" />,
    /// <see cref="ArcanumServiceScope.Client" />, then <see cref="ArcanumServiceScope.World" />.
    /// </summary>
    /// <remarks>
    /// In singleplayer the client and the server share one runtime, so an unscoped lookup from client code can
    /// return the server's instance of a service that both sides register. Use <see cref="GetForSide{T}" /> when
    /// the calling side matters.
    /// </remarks>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="scope">The scope to search, or <c>null</c> to search all scopes.</param>
    /// <returns>The registered service instance, or <c>null</c> if no service is registered.</returns>
    public T? Get<T>(ArcanumServiceScope? scope = null) where T : class
        => (T?)Get(typeof(T), scope);

    /// <summary>
    /// Returns the registered service of type <typeparamref name="T" /> visible to <paramref name="side" />:
    /// the side's own scope (<see cref="ArcanumServiceScope.Client" /> or <see cref="ArcanumServiceScope.Server" />)
    /// first, then <see cref="ArcanumServiceScope.Global" />, then <see cref="ArcanumServiceScope.World" />.
    /// The other side's scope is never searched; for <see cref="EnumAppSide.Universal" /> only Global and World are.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="side">The side the caller runs on.</param>
    /// <returns>The registered service instance, or <c>null</c> if none is visible to the side.</returns>
    public T? GetForSide<T>(EnumAppSide side) where T : class
        => (T?)GetForSide(typeof(T), side);

    /// <summary>
    /// Returns the registered service of the given <paramref name="type" /> visible to <paramref name="side" />.
    /// See <see cref="GetForSide{T}" /> for the search order.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <param name="side">The side the caller runs on.</param>
    /// <returns>The registered service instance, or <c>null</c> if none is visible to the side.</returns>
    public object? GetForSide(Type type, EnumAppSide side)
    {
        if (type == null) throw new ArgumentNullException(nameof(type));
        var scopes = side switch
        {
            EnumAppSide.Server => ServerScopes,
            EnumAppSide.Client => ClientScopes,
            _ => SharedScopes
        };
        lock (_syncLock)
        {
            foreach (var s in scopes)
            {
                if (_services.TryGetValue((type, s), out var service))
                {
                    return service;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Tries to return the registered service of type <typeparamref name="T" />.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="service">When this method returns, contains the registered service, or <c>null</c> if no service is registered.</param>
    /// <param name="scope">The scope to search, or <c>null</c> to search all scopes.</param>
    /// <returns><c>true</c> if a service of the specified type is registered; otherwise <c>false</c>.</returns>
    public bool TryGet<T>(out T? service, ArcanumServiceScope? scope = null) where T : class
    {
        service = Get<T>(scope);
        return service != null;
    }

    /// <summary>
    /// Returns the existing service of type <typeparamref name="T" /> or creates and registers a new one.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="factory">Factory used to create the service if it is not already registered.</param>
    /// <param name="scope">The scope to register the service in.</param>
    /// <returns>The existing or newly created service instance.</returns>
    public T EnsureInitialized<T>(Func<T> factory, ArcanumServiceScope scope = ArcanumServiceScope.Global) where T : class
    {
        if (factory == null) throw new ArgumentNullException(nameof(factory));

        lock (_syncLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_services.TryGetValue((typeof(T), scope), out var existing) && existing is T t)
            {
                return t;
            }

            var created = factory();
            if (created == null) throw new InvalidOperationException($"Factory for {typeof(T).Name} returned null.");
            ObjectDisposedException.ThrowIf(_disposed || _disposing.Contains(created), this);
            _services[(typeof(T), scope)] = created;
            return created;
        }
    }

    /// <summary>
    /// Returns the registered service of the given <paramref name="type" />, or null.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <param name="scope">The scope to search, or <c>null</c> to search all scopes.</param>
    /// <returns>The registered service instance, or <c>null</c> if no service is registered.</returns>
    public object? Get(Type type, ArcanumServiceScope? scope = null)
    {
        if (type == null) throw new ArgumentNullException(nameof(type));
        lock (_syncLock)
        {
            if (scope.HasValue)
            {
                return _services.TryGetValue((type, scope.Value), out var service) ? service : null;
            }

            foreach (var s in AllScopes)
            {
                if (_services.TryGetValue((type, s), out var service))
                {
                    return service;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Clears all registered services in the given <paramref name="scope" /> and disposes them if possible.
    /// If <paramref name="scope" /> is <c>null</c>, all scopes are cleared. Intended for world shutdown.
    /// </summary>
    /// <param name="scope">The scope to clear, or <c>null</c> to clear all.</param>
    public void Shutdown(ArcanumServiceScope? scope = null)
    {
        List<object> toDispose = new();
        lock (_syncLock)
        {
            if (scope.HasValue)
            {
                var keysToRemove = new List<(Type, ArcanumServiceScope)>();
                foreach (var kvp in _services)
                {
                    if (kvp.Key.Item2 == scope.Value)
                    {
                        toDispose.Add(kvp.Value);
                        keysToRemove.Add(kvp.Key);
                    }
                }
                foreach (var key in keysToRemove)
                {
                    _services.Remove(key);
                }
            }
            else
            {
                toDispose = new List<object>(_services.Values);
                _services.Clear();
            }
        }

        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var service in toDispose)
        {
            if (seen.Add(service))
            {
                TryDispose(service);
            }
        }
    }

    /// <summary>
    /// Returns the scope that should be used for a service owned by the given <paramref name="api" />.
    /// </summary>
    /// <param name="api">The API whose side is being tested.</param>
    /// <returns><see cref="ArcanumServiceScope.Client" /> for client APIs, <see cref="ArcanumServiceScope.Server" /> for server APIs, or <see cref="ArcanumServiceScope.Global" /> if unknown.</returns>
    public static ArcanumServiceScope ScopeFor(ICoreAPI? api)
    {
        if (api is ICoreServerAPI) return ArcanumServiceScope.Server;
        if (api is ICoreClientAPI) return ArcanumServiceScope.Client;
        return ArcanumServiceScope.Global;
    }

    /// <summary>
    /// Disposes all registered services and clears the registry.
    /// </summary>
    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Shutdown();
    }

    private void TryDispose(object? service)
    {
        if (service is not IDisposable disposable) return;

        // A service whose Dispose unregisters itself re-enters here: dispose it once.
        lock (_syncLock)
        {
            // A scoped shutdown may leave a second alias alive on the other side.
            if (IsRegisteredLocked(service) || !_disposing.Add(service)) return;
        }

        try { disposable.Dispose(); }
        catch (Exception ex)
        {
            StaticLogSink.Log($"[ArcanumLib] Service disposal failed: {ex.Message}");
        }
        finally
        {
            lock (_syncLock) _disposing.Remove(service);
        }
    }
}
