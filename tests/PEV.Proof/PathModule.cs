using System;
using System.IO;
using System.Linq;
using PEV.Contracts.Objects;
using UnityEngine;
using UnityModManagerNet;

namespace Proof
{
    // Built separately, with no game types, event definitions, Harmony, or core internals.
    public static class PathModule
    {
        private const string Key = "PEV.Proof/path";
        private const string Hash = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        private const string First = "0,0;3,4";
        private const string Second = "1,2;5,5";
        private static IDisposable registration;
        private static IObjectSession current, retired, checkpoint;
        private static int frames;
        private static string legacyProbe;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PEV_GAME_PROBE_DIR"))) return false;
            legacyProbe = Path.Combine(entry.Path, "LegacyCallSite.dll");
            registration = ObjectModules.Register(Key, Open);
            entry.OnUpdate = (_, dt) =>
            {
                if (current == null || current.Records.Count != 1 || current.CanEdit) return;
                // This object's behavior belongs entirely to the provider.
                var path = current.Records[0].Payload.Split(';');
                Vector2 Point(string s) => new Vector2(int.Parse(s.Split(',')[0]), int.Parse(s.Split(',')[1]));
                if (Vector2.Distance(Point(path[0]), Point(path[1])) == 5) ++frames;
            };
            return true;
        }

        private static IDisposable Open(IObjectSession session)
        {
            Check(current == null && session.TypeKey == Key && session.Services.HasCapability("objects.v1"), "bad session");
            current = session;
            frames = 0;
            return new Handle();
        }

        private sealed class Handle : IDisposable
        {
            public void Dispose() { retired = current; current = null; }
        }

        private static void Check(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
        }

        private static void Commit(string payload)
        {
            var record = new ChartObject("line-1", 1, payload, new[] { new ObjectAsset("curve.bin", true, Hash) });
            var revision = current.Revision;
            Check(current.TryCommit(revision, new[] { record }, out string error), error);
            Check(!current.TryCommit(revision, Array.Empty<ChartObject>(), out _), "stale write accepted");
        }

        private static void Verify(string text)
        {
            var item = current.Records.Single();
            Check(item.Uid == "line-1" && item.Version == 1 && item.Payload == text, "wrong path");
            var asset = item.Assets.Single();
            Check(asset.Required && asset.Path == "curve.bin" && asset.Sha256 == Hash &&
                File.ReadAllText(Path.Combine(current.ChartDirectory, asset.Path)) == "abc", "wrong asset");
        }

        public static void Exercise(string command)
        {
            if (command == "suspended")
            {
                Check(current == null && retired != null && !retired.CanEdit, "module received unverified file");
                return;
            }
            Check(current != null, "session not opened");
            if (retired != null)
                Check(!retired.CanEdit && !retired.TryCommit(retired.Revision, Array.Empty<ChartObject>(), out _), "retired write");
            switch (command)
            {
                case "legacy":
                    System.Reflection.Assembly.LoadFrom(legacyProbe).GetType("LegacyCallSite", true).GetMethod("Invoke")
                        .Invoke(null, new object[] { current.Services.Game });
                    break;
                case "empty":
                    Check(current.CanEdit && current.Records.Count == 0, "not an empty editable document");
                    break;
                case "create":
                    File.WriteAllBytes(Path.Combine(current.ChartDirectory, "curve.bin"), new byte[] { 97, 98, 99 });
                    Commit(First);
                    Verify(First);
                    break;
                case "edit":
                    Commit(Second);
                    Verify(Second);
                    break;
                case "undone": Verify(First); break;
                case "redone": Verify(Second); break;
                case "restored":
                    Check(current.CanEdit, "reopened document is locked");
                    Verify(Second);
                    frames = 0;
                    break;
                case "conflict":
                    var previous = current;
                    using (ObjectModules.Register(Key, Open))
                        Check(current == null && !previous.CanEdit, "ambiguous registration granted");
                    Check(previous.ResourceOwnerId != current.ResourceOwnerId, "owner reused");
                    Verify(Second);
                    checkpoint = current;
                    break;
                case "same":
                    Check(current == checkpoint, "wrong session after temporary or failed load");
                    Verify(Second);
                    break;
                case "playing":
                    Check(!current.CanEdit && !current.TryCommit(current.Revision, Array.Empty<ChartObject>(), out _) && frames > 0,
                        "playback was writable or no frames ran");
                    Verify(Second);
                    break;
                case "relocated":
                    Check(new DirectoryInfo(current.ChartDirectory).Name == "relocated", "stale chart directory");
                    Verify(Second);
                    break;
                default: throw new ArgumentException(command);
            }
        }
    }
}
