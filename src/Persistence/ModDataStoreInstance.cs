using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Server;

namespace ArcanumLib.Persistence
{
    /// <summary>
    /// A store that knows which savegame it was loaded from.
    /// </summary>
    internal interface ISaveGameBoundStore
    {
        /// <summary>
        /// Loads the store unless it is already loaded from the current savegame.
        /// </summary>
        void EnsureLoadedForCurrentSaveGame();
    }

    /// <summary>
    /// Generic implementation of a versioned per-savegame data store.
    /// </summary>
    /// <typeparam name="T">The data type stored by the consumer.</typeparam>
    internal sealed class ModDataStoreInstance<T> : IModDataStore<T>, ISaveGameBoundStore
    {
        private readonly ICoreServerAPI? _sapi;
        private readonly Func<T> _factory;
        private readonly List<(int fromVersion, Func<JToken, JToken> migration)> _migrations = new();
        private readonly ReaderWriterLockSlim _dataLock = new(LockRecursionPolicy.SupportsRecursion);
        private T? _data;
        private bool _isLoaded;
        private bool _isDirty;
        private bool _loadFailed;
        private bool _saveBlockedLogged;
        private object? _loadedSaveGame;

        /// <summary>
        /// The mod that owns this store.
        /// </summary>
        public string ModId { get; }

        /// <summary>
        /// The unique store identifier within the mod.
        /// </summary>
        public string StoreId { get; }

        /// <summary>
        /// The savegame key used for persistence.
        /// </summary>
        public string StoreKey { get; }

        /// <summary>
        /// The current schema version of the stored data.
        /// </summary>
        public int DataVersion { get; }

        /// <summary>
        /// Whether the store has been loaded at least once.
        /// </summary>
        public bool IsLoaded
        {
            get
            {
                _dataLock.EnterReadLock();
                try { return _isLoaded; }
                finally { _dataLock.ExitReadLock(); }
            }
        }

        /// <summary>
        /// The savegame key that receives a copy of the stored bytes when loading them fails.
        /// </summary>
        public string BackupKey => StoreKey + ".loadfailed";

        /// <summary>
        /// Whether the last load failed. While true, <see cref="Data" /> holds factory defaults
        /// and <see cref="Save" /> does not write, so the stored data stays intact.
        /// </summary>
        public bool LoadFailed
        {
            get
            {
                _dataLock.EnterReadLock();
                try { return _loadFailed; }
                finally { _dataLock.ExitReadLock(); }
            }
        }

        /// <summary>
        /// Whether the live data has changed since the last save.
        /// </summary>
        public bool IsDirty
        {
            get
            {
                _dataLock.EnterReadLock();
                try { return _isDirty; }
                finally { _dataLock.ExitReadLock(); }
            }
        }

        /// <summary>
        /// Marks the store as dirty so the next <see cref="Save" /> will persist the data.
        /// </summary>
        public void MarkDirty()
        {
            _dataLock.EnterWriteLock();
            try { _isDirty = true; }
            finally { _dataLock.ExitWriteLock(); }
        }

        /// <summary>
        /// The live data object.
        /// </summary>
        public T Data
        {
            get
            {
                _dataLock.EnterUpgradeableReadLock();
                try
                {
                    if (!_isLoaded)
                    {
                        _dataLock.EnterWriteLock();
                        try { LoadCore(); }
                        finally { _dataLock.ExitWriteLock(); }
                    }
                    return _data!;
                }
                finally { _dataLock.ExitUpgradeableReadLock(); }
            }
        }

        /// <summary>
        /// Creates a new store instance.
        /// </summary>
        /// <param name="sapi">The server API. May be null in unit tests, in which case Load/Save are no-ops.</param>
        /// <param name="modId">The owner mod id.</param>
        /// <param name="storeId">The store id.</param>
        /// <param name="dataVersion">The current schema version.</param>
        /// <param name="factory">Factory for creating a fresh data instance.</param>
        public ModDataStoreInstance(ICoreServerAPI? sapi, string modId, string storeId, int dataVersion, Func<T> factory)
        {
            if (string.IsNullOrWhiteSpace(modId))
                throw new ArgumentException("Mod id cannot be empty.", nameof(modId));
            if (string.IsNullOrWhiteSpace(storeId))
                throw new ArgumentException("Store id cannot be empty.", nameof(storeId));
            if (dataVersion < 1)
                throw new ArgumentOutOfRangeException(nameof(dataVersion), "Data version must be at least 1.");
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            _sapi = sapi;
            _factory = factory;
            ModId = modId;
            StoreId = storeId;
            DataVersion = dataVersion;
            StoreKey = $"arcanumlib:md:{modId}:{storeId}";
        }

        /// <summary>
        /// Registers a migration from one schema version to the next.
        /// </summary>
        /// <param name="fromVersion">The source schema version.</param>
        /// <param name="migration">A function that transforms the previous JSON payload into the next version.</param>
        public void RegisterMigration(int fromVersion, Func<JToken, JToken> migration)
        {
            if (migration == null) throw new ArgumentNullException(nameof(migration));

            _dataLock.EnterWriteLock();
            try { _migrations.Add((fromVersion, migration)); }
            finally { _dataLock.ExitWriteLock(); }
        }

        /// <summary>
        /// Loads the data from the current savegame, applying migrations if needed.
        /// </summary>
        public void Load()
        {
            _dataLock.EnterWriteLock();
            try { LoadCore(); }
            finally { _dataLock.ExitWriteLock(); }
        }

        /// <summary>
        /// Loads the data only when it has not been loaded from the current savegame yet.
        /// Keeps unsaved in-memory changes when the store is already bound to that savegame.
        /// </summary>
        public void EnsureLoadedForCurrentSaveGame()
        {
            _dataLock.EnterWriteLock();
            try
            {
                var saveGame = _sapi?.WorldManager?.SaveGame;
                if (_isLoaded && saveGame != null && ReferenceEquals(saveGame, _loadedSaveGame)) return;
                LoadCore();
            }
            finally { _dataLock.ExitWriteLock(); }
        }

        private void LoadCore()
        {
            _data = _factory();
            _isDirty = false;
            _loadFailed = false;
            _saveBlockedLogged = false;

            var saveGame = _sapi?.WorldManager?.SaveGame;
            _loadedSaveGame = saveGame;
            if (saveGame == null)
            {
                _isLoaded = true;
                return;
            }

            byte[]? bytes = null;
            try
            {
                bytes = saveGame.GetData(StoreKey);
                if (bytes == null || bytes.Length == 0)
                {
                    _isLoaded = true;
                    return;
                }

                var json = Encoding.UTF8.GetString(bytes);
                var envelope = JsonConvert.DeserializeObject<ModDataStoreEnvelope>(json);
                if (envelope == null)
                {
                    MarkLoadFailed(saveGame, bytes, "stored envelope could not be parsed");
                    return;
                }

                if (envelope.Version > DataVersion)
                {
                    MarkLoadFailed(saveGame, bytes,
                        $"stored version {envelope.Version} is newer than supported version {DataVersion}");
                    return;
                }

                var token = JToken.Parse(envelope.Payload);

                for (int version = envelope.Version; version < DataVersion; version++)
                {
                    var migrator = _migrations.FirstOrDefault(m => m.fromVersion == version).migration;
                    if (migrator == null)
                    {
                        MarkLoadFailed(saveGame, bytes, $"no migration is registered from version {version}");
                        return;
                    }

                    token = migrator(token);
                    if (token == null)
                    {
                        MarkLoadFailed(saveGame, bytes, $"migration from version {version} returned null");
                        return;
                    }
                }

                _data = token.ToObject<T>();
                if (_data == null)
                {
                    _data = _factory();
                }
            }
            catch (Exception ex)
            {
                if (bytes != null && bytes.Length > 0)
                {
                    MarkLoadFailed(saveGame, bytes, ex.Message);
                    return;
                }

                _sapi?.Logger?.Error("[ArcanumLib] [ModDataStore] Failed to read {0} from the savegame: {1}", StoreKey, ex.Message);
                _data = _factory();
                _loadFailed = true;
                _isLoaded = true;
                return;
            }

            _isLoaded = true;
            _isDirty = false;
        }

        /// <summary>
        /// Switches the store into the load-failed state: in-memory data stays at factory defaults,
        /// saves are blocked so the stored bytes remain untouched, and a copy of the stored bytes
        /// is written to <see cref="BackupKey" />.
        /// </summary>
        private void MarkLoadFailed(ISaveGame saveGame, byte[] storedBytes, string reason)
        {
            _data = _factory();
            _loadFailed = true;
            _isLoaded = true;
            _isDirty = false;

            _sapi?.Logger?.Error("[ArcanumLib] [ModDataStore] Failed to load {0}: {1}. The store runs on defaults and will not save; the stored data is kept and copied to {2}.",
                StoreKey, reason, BackupKey);

            try
            {
                saveGame.StoreData(BackupKey, storedBytes);
            }
            catch (Exception ex)
            {
                _sapi?.Logger?.Error("[ArcanumLib] [ModDataStore] Failed to write backup {0}: {1}", BackupKey, ex.Message);
            }
        }

        /// <summary>
        /// Saves the current data into the current savegame if <see cref="IsDirty" /> is true.
        /// Resets the dirty flag on success.
        /// </summary>
        public void Save()
        {
            _dataLock.EnterWriteLock();
            try
            {
                if (!_isDirty) return;

                if (!_isLoaded)
                {
                    LoadCore();
                }

                if (_loadFailed)
                {
                    if (!_saveBlockedLogged)
                    {
                        _saveBlockedLogged = true;
                        _sapi?.Logger?.Error("[ArcanumLib] [ModDataStore] Not saving {0}: the stored data failed to load and is kept unchanged (backup at {1}).",
                            StoreKey, BackupKey);
                    }
                    return;
                }

                var saveGame = _sapi?.WorldManager?.SaveGame;
                if (saveGame == null)
                {
                    return;
                }

                try
                {
                    var payload = JsonConvert.SerializeObject(_data);
                    var envelope = new ModDataStoreEnvelope { Version = DataVersion, Payload = payload };
                    var json = JsonConvert.SerializeObject(envelope);
                    var bytes = Encoding.UTF8.GetBytes(json);
                    saveGame.StoreData(StoreKey, bytes);
                    _isDirty = false;
                }
                catch (Exception ex)
                {
                    _sapi?.Logger?.Error("[ArcanumLib] [ModDataStore] Failed to save {0}: {1}", StoreKey, ex.Message);
                }
            }
            finally { _dataLock.ExitWriteLock(); }
        }

    }
}
