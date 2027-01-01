using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ADOFAI;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Objects;
using PEV.Core;
using PEV.Loading;
using PEV.Storage;
using UnityModManagerNet;

namespace PEV.Objects
{
    internal static class ObjectHost
    {
        private static readonly List<Registration> Providers = new List<Registration>();
        private static int _thread;
        private static LevelData _level;
        private static scnEditor _editor;
        private static string _directory;
        private static bool _busy;

        internal static void Install()
        {
            _thread = Thread.CurrentThread.ManagedThreadId;
            ObjectModules.RegisterWithHost = Register;
        }

        private static bool MainThread => Thread.CurrentThread.ManagedThreadId == _thread;

        private static IDisposable Register(string typeKey, Func<IObjectSession, IDisposable> open)
        {
            if (!MainThread || _busy) throw new InvalidOperationException("Register from the UMM main thread outside a session callback");
            if (!ObjectRecords.ValidType(typeKey)) throw new ArgumentException("Expected UMM-mod-id/local-type", nameof(typeKey));
            var provider = typeKey.Split('/')[0];
            if (open.GetInvocationList().Length != 1 || !UnityModManager.modEntries.Any(entry =>
                entry.Info.Id == provider && entry.Assembly == open.Method.Module.Assembly))
                throw new InvalidOperationException("Only the installed UMM mod can register " + typeKey);
            var registration = new Registration(typeKey, open);
            Providers.Add(registration);
            Refresh(typeKey);
            return registration;
        }

        internal static void Open(LevelData level, string directory, scnEditor editor)
        {
            Close();
            _level = level;
            _editor = editor;
            _directory = directory;
            foreach (var key in Providers.Select(p => p.Key).Distinct().ToArray()) Refresh(key);
        }

        internal static void Close()
        {
            _level = null;
            _editor = null;
            _directory = null;
            _busy = true;
            try { foreach (var p in Providers) p.Detach(); }
            finally { _busy = false; }
        }

        private static void Refresh(string key)
        {
            var matches = Providers.Where(p => p.Key == key).ToList();
            _busy = true;
            try
            {
                foreach (var p in matches) p.Detach();
                if (matches.Count > 1) Plugin.Log("Duplicate object module registration suspended: " + key);
                if (matches.Count == 1 && _level != null) matches[0].Attach();
            }
            finally { _busy = false; }
        }

        private sealed class Registration : IDisposable
        {
            internal readonly string Key;
            private readonly Func<IObjectSession, IDisposable> _open;
            private Session _session;
            private IDisposable _handle;

            internal Registration(string key, Func<IObjectSession, IDisposable> open)
            {
                Key = key;
                _open = open;
            }

            internal void Attach()
            {
                try
                {
                    _session = new Session(Key);
                    _handle = _open(_session);
                }
                catch (Exception e)
                {
                    Plugin.Log($"Object module '{Key}' unavailable: {e.Message}");
                    Detach();
                }
            }

            internal void Detach()
            {
                if (_session == null) return;
                _session.Live = false;
                try { _handle?.Dispose(); }
                catch (Exception e) { Plugin.Log($"Object module '{Key}' disposal failed: {e.Message}"); }
                _handle = null;
                ResourceScopeRegistry.CleanupOwner(_session.ResourceOwnerId);
                _session = null;
            }

            public void Dispose()
            {
                if (!MainThread || _busy) throw new InvalidOperationException("Unregister outside a session callback on the main thread");
                if (!Providers.Remove(this)) return;
                _busy = true;
                try { Detach(); }
                finally { _busy = false; }
                Refresh(Key);
            }
        }

        private sealed class Session : IObjectSession
        {
            internal bool Live = true;
            public string TypeKey { get; }
            public string ResourceOwnerId { get; }
            public string ChartDirectory { get; } = _directory;
            public long Revision { get; private set; }
            public IReadOnlyList<ChartObject> Records { get; private set; }
            private readonly ICoreServices _services;
            private bool Active => Live && MainThread && ResourceScopeRegistry.IsActive(ResourceOwnerId);
            public ICoreServices Services => Active ? _services : throw new ObjectDisposedException(TypeKey);
            private bool Editable => Active && ChartPackages.CanSave(_level) &&
                _editor != null && _editor.initialized && !_editor.isLoading && !_editor.playMode &&
                _editor.changingState == 0 && ReferenceEquals(_editor.levelData, _level);
            public bool CanEdit => !_busy && Editable;

            internal Session(string key)
            {
                TypeKey = key;
                Records = Array.AsReadOnly(ObjectRecords.Read(ChartDependencies.Get(_level))
                    .Where(x => x.Type == key).Select(x => x.Record).ToArray());
                ObjectRecords.VerifyAssets(Records, ChartDirectory);
                ResourceOwnerId = FaultGuardedModule.NextScopedOwner(key, "obj");
                _services = ResourceScopeRegistry.ServicesFor(ResourceOwnerId, CoreServices.Instance);
            }

            public bool TryCommit(long expectedRevision, IReadOnlyList<ChartObject> records, out string error)
            {
                error = null;
                if (!CanEdit || expectedRevision != Revision || records == null)
                {
                    error = "Inactive, busy or stale object session";
                    return false;
                }
                _busy = true;
                try
                {
                    var snapshot = Array.AsReadOnly(records.ToArray());
                    // The caller's enumerable can synchronously re-enter the editor.
                    if (!Editable || expectedRevision != Revision) throw new InvalidOperationException("Document changed during commit");
                    var state = ChartDependencies.Get(_level);
                    var next = ObjectRecords.Replace(state, TypeKey, snapshot);
                    ObjectRecords.VerifyAssets(snapshot, ChartDirectory);
                    state.ExtraRootFields.TryGetValue(ObjectRecords.Key, out var previous);
                    if (JToken.DeepEquals(previous, next)) return true;
                    _editor.SaveState(clearRedo: true, dataHasChanged: true);
                    if (!Editable || !ReferenceEquals(state, ChartDependencies.Get(_level)))
                        throw new InvalidOperationException("Document changed during undo capture");
                    if (next == null) state.ExtraRootFields.Remove(ObjectRecords.Key);
                    else state.ExtraRootFields[ObjectRecords.Key] = next;
                    Records = snapshot;
                    Revision++;
                    return true;
                }
                catch (Exception e) { error = e.Message; return false; }
                finally { _busy = false; }
            }
        }
    }
}
