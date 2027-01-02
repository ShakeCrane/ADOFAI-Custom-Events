using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using ADOFAI;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Storage;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;

namespace PEV.Tests
{
    public sealed partial class NoiseProbe : MonoBehaviour
    {
        private sealed class SavedInstance
        {
            internal string Id;
            internal string Uid;
            internal string Version;
            internal string Kind;
            internal string Tag;
            internal JObject Row;
            internal EventInstanceData Data;
            internal List<KeyValuePair<string, object>> Expected;
        }

        private sealed class LoadedPackageInfo
        {
            internal string PackageId;
            internal object NativeModule;
        }

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static IEnumerator WaitUntil(Func<bool> condition, float seconds)
        {
            float start = Time.realtimeSinceStartup;
            while (!condition() && Time.realtimeSinceStartup - start < seconds) yield return null;
        }

        private static IEnumerable<LevelEvent> AllRows()
        {
            var level = _editor != null ? _editor.levelData : null;
            if (level == null) yield break;
            if (level.levelEvents != null)
                foreach (var row in level.levelEvents) if (row != null) yield return row;
            if (level.decorations != null)
                foreach (var row in level.decorations) if (row != null) yield return row;
        }

        private static List<LevelEvent> RowsWithId(string id)
        {
            var rows = new List<LevelEvent>();
            foreach (var row in AllRows())
                if (LevelStorage.TryGetData(row, out var data) && data.Id == id) rows.Add(row);
            return rows;
        }

        private static LevelEvent FindRow(string id)
        {
            var rows = RowsWithId(id);
            return rows.Count == 1 ? rows[0] : null;
        }

        private static ICoreServices GetCoreServices()
        {
            var type = typeof(PEV.Core.Plugin).Assembly.GetType("PEV.Core.CoreServices", true);
            var field = type.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return (ICoreServices)field.GetValue(null);
        }

        private static bool TryCreateMutation(LevelEvent row, out IParamMutation mutation, out EventManifest manifest)
        {
            var method = typeof(LevelStorage).GetMethod("TryCreateMutation",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var args = new object[] { row, null, null };
            bool ok = (bool)method.Invoke(null, args);
            mutation = ok ? (IParamMutation)args[1] : null;
            manifest = args[2] as EventManifest;
            return ok;
        }

        private static void SetParams(LevelEvent row, string label, IEnumerable<KeyValuePair<string, object>> values)
        {
            var list = values.ToList();
            Require(TryCreateMutation(row, out var mutation, out var manifest),
                label + " mutation available (" + (manifest != null ? manifest.Id : "no manifest") + ")");
            using (GetCoreServices().Editor.BeginTransaction(label))
            {
                foreach (var pair in list)
                {
                    mutation.Set(pair.Key, pair.Value);
                    Write(label + " set " + pair.Key + "=" + FormatValue(pair.Value));
                }
            }
        }

        private static string FormatValue(object value)
        {
            if (value == null) return "<null>";
            if (value is float f) return f.ToString("R", CultureInfo.InvariantCulture);
            if (value is double d) return d.ToString("R", CultureInfo.InvariantCulture);
            if (value is bool b) return b ? "true" : "false";
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static bool ValuesEqual(object actual, object expected)
        {
            if (expected == null) return actual == null;
            if (actual == null) return false;
            if (expected is bool expectedBool)
                return actual is bool actualBool && actualBool == expectedBool;
            if (expected is float || expected is double || expected is int)
            {
                if (actual is bool || actual is Enum || actual is string) return false;
                try
                {
                    double wanted = Convert.ToDouble(expected, CultureInfo.InvariantCulture);
                    double got = Convert.ToDouble(actual, CultureInfo.InvariantCulture);
                    double tolerance = Math.Max(1e-4, Math.Abs(wanted) * 1e-5);
                    return Math.Abs(got - wanted) <= tolerance;
                }
                catch { return false; }
            }
            return string.Equals(Convert.ToString(actual, CultureInfo.InvariantCulture),
                Convert.ToString(expected, CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        private static void RequireEffective(string label, LevelEvent row, IEnumerable<KeyValuePair<string, object>> expected)
        {
            Require(LevelStorage.TryGetData(row, out var data), label + " bound to EventInstanceData");
            foreach (var pair in expected)
            {
                Require(data.Effective.TryGetValue(pair.Key, out var actual),
                    label + " Effective has " + pair.Key);
                Require(ValuesEqual(actual, pair.Value),
                    label + " Effective." + pair.Key + "=" + FormatValue(actual) + " expected=" + FormatValue(pair.Value));
            }
        }

        private static void AssertNoProtocolToken(LevelEvent row, string label)
        {
            string tag = row.GetString("tag") ?? string.Empty;
            Require(tag.IndexOf("pev3:", StringComparison.Ordinal) < 0 &&
                    tag.IndexOf("pev2:", StringComparison.Ordinal) < 0,
                label + " live tag has no protocol token");
        }

        private static JObject ReadJson(string path)
        {
            return JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
        }

        private static List<SavedInstance> ReadSavedInstances(string path)
        {
            var root = ReadJson(path);
            var result = new List<SavedInstance>();
            if (root["actions"] is JArray actions)
            {
                foreach (var token in actions)
                {
                    if (!(token is JObject row)) continue;
                    string eventType = (string)row["eventType"] ?? string.Empty;
                    if (eventType != "EditorComment" && eventType != "Comment") continue;
                    string comment = (string)row["comment"] ?? string.Empty;
                    var data = EventInstanceData.ParseComment(comment, out _);
                    if (data == null || data.IsPlaceholder || data.NonObjectPayload != null) continue;
                    result.Add(new SavedInstance
                    {
                        Id = data.Id, Uid = data.Uid, Version = data.Version, Kind = "action",
                        Tag = data.ExtraTopLevel.TryGetValue("tag", out var tagToken) && tagToken.Type == JTokenType.String
                            ? (string)tagToken : string.Empty, Row = row, Data = data
                    });
                }
            }
            if (root["decorations"] is JArray decorations)
            {
                foreach (var token in decorations)
                {
                    if (!(token is JObject row)) continue;
                    string eventType = (string)row["eventType"] ?? string.Empty;
                    string tag = (string)row["tag"] ?? string.Empty;
                    string image = (string)row["decorationImage"] ?? string.Empty;
                    string mask = (string)row["maskingTarget"] ?? string.Empty;
                    var data = DecorationCarrier.ReadFields(eventType, tag, image, mask, out _);
                    if (data == null || data.IsPlaceholder || data.NonObjectPayload != null) continue;
                    result.Add(new SavedInstance
                    {
                        Id = data.Id, Uid = data.Uid, Version = data.Version, Kind = "decoration",
                        Tag = DecorationCarrier.StripTagPayload(tag), Row = row, Data = data
                    });
                }
            }
            return result;
        }

        private static bool RawValue(JToken token, object expected)
        {
            if (token == null) return false;
            if (expected is bool b) return token.Type == JTokenType.Boolean && (bool)token == b;
            if (expected is float || expected is double || expected is int)
            {
                if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) return false;
                return ValuesEqual(((JValue)token).Value, expected);
            }
            return token.Type == JTokenType.String &&
                   string.Equals((string)token, Convert.ToString(expected, CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        private static void AssertSavedInstances(string label, string chartPath, List<SavedInstance> expected)
        {
            var saved = ReadSavedInstances(chartPath);
            Require(saved.Count == expected.Count,
                label + " saved managed instance count=" + saved.Count + " expected=" + expected.Count);
            foreach (var item in expected)
            {
                var hits = saved.Where(s => s.Id == item.Id).ToList();
                Require(hits.Count == 1, label + " saved row unique " + item.Id);
                var hit = hits[0];
                var manifest = FindManifest(item.Id);
                Require(manifest != null, label + " manifest available for " + item.Id);
                Require(hit.Kind == item.Kind, label + " saved carrier kind " + item.Id + "=" + hit.Kind);
                Require(hit.Version == manifest.Version,
                    label + " saved version " + manifest.Version + " for " + item.Id + " got=" + hit.Version);
                Require(hit.Uid == item.Uid, label + " saved UID preserved for " + item.Id + "=" + hit.Uid);
                Require(hit.Tag == item.Tag, label + " saved user tag preserved for " + item.Id + "=" + hit.Tag);
                hit.Data.Materialize(manifest.Params);
                foreach (var pair in item.Expected)
                {
                    Require(hit.Data.Raw.TryGetValue(pair.Key, out var raw),
                        label + " saved payload contains " + item.Id + "." + pair.Key);
                    Require(RawValue(raw, pair.Value),
                        label + " saved payload " + item.Id + "." + pair.Key + "=" + raw + " expected=" + FormatValue(pair.Value));
                }
            }
        }

        private static EventManifest FindManifest(string id)
        {
            if (!EventRegistry.TryGetById(id, out var manifest)) return null;
            return manifest;
        }

        private static LevelEvent FindOnlyRow(string id)
        {
            var rows = RowsWithId(id);
            if (rows.Count != 1)
                throw new InvalidOperationException("expected exactly one live row for '" + id + "', found " + rows.Count);
            return rows[0];
        }

        private static List<LoadedPackageInfo> LoadedPackages()
        {
            var list = new List<LoadedPackageInfo>();
            var type = typeof(PEV.Core.Plugin).Assembly.GetType("PEV.Loading.ChartPackages", true);
            var prop = type.GetProperty("Active", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var active = prop != null ? prop.GetValue(null) as IEnumerable : null;
            if (active == null) return list;
            foreach (var package in active)
            {
                if (package == null) continue;
                list.Add(new LoadedPackageInfo
                {
                    PackageId = ReadMember(package, "PackageId") as string,
                    NativeModule = ReadMember(package, "NativeModule")
                });
            }
            return list;
        }

        private static object ReadMember(object target, string name)
        {
            if (target == null) return null;
            var type = target.GetType();
            var prop = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop != null) return prop.GetValue(target, null);
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return field != null ? field.GetValue(target) : null;
        }

        private static object UnwrapNativeModule(object module, string simpleTypeName)
        {
            object current = module;
            for (int depth = 0; current != null && depth < 8; depth++)
            {
                if (current.GetType().Name == simpleTypeName) return current;
                var inner = ReadMember(current, "_inner");
                if (inner == null || ReferenceEquals(inner, current)) break;
                current = inner;
            }
            return current;
        }

        private static Camera ActiveCamera()
        {
            Camera cam = scrCamera.instance != null && scrCamera.instance.camobj != null
                ? scrCamera.instance.camobj : Camera.main;
            return cam;
        }

        private static void SaveRgbPng(string path, Color32[] pixels, int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false, false);
                File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally { Destroy(texture); }
        }

        private static Color32[] CaptureCameraRgb(Camera cam, int width, int height)
        {
            var output = RenderTexture.GetTemporary(width, height, 24);
            var oldTarget = cam.targetTexture;
            var oldActive = RenderTexture.active;
            var frame = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                cam.targetTexture = output;
                cam.Render();
                RenderTexture.active = output;
                frame.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                frame.Apply(false, false);
                return frame.GetPixels32();
            }
            finally
            {
                cam.targetTexture = oldTarget;
                RenderTexture.active = oldActive;
                RenderTexture.ReleaseTemporary(output);
                Destroy(frame);
            }
        }

        private static string[] ExportAndUnpack(string label, out string unpackDir)
        {
            string stage = Loc(label + "-export-stage");
            Directory.CreateDirectory(stage);
            var method = AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles", new[] { typeof(string) });
            if (method == null) throw new MissingMethodException("scnEditor.GetExportLevelFiles(string)");
            var files = method.Invoke(_editor, new object[] { stage }) as List<string>;
            Require(files != null && files.Count > 0, label + " export produced files");
            string archive = Loc(label + "-export.adozip");
            ZipUtils.Zip(archive, files.Distinct().ToArray());
            unpackDir = Loc(label + "-unpack");
            if (Directory.Exists(unpackDir)) Directory.Delete(unpackDir, true);
            Directory.CreateDirectory(unpackDir);
            ZipUtils.Unzip(archive, unpackDir);
            Require(File.Exists(Path.Combine(unpackDir, "main.adofai")), label + " export archive contains main.adofai");
            var names = Directory.GetFiles(unpackDir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Write(label + "_export_archive=" + archive);
            Write(label + "_export_unpacked_files=" + string.Join(",", names));
            return names;
        }
    }
}
