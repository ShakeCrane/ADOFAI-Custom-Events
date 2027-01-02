using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.IO;
using ADOFAI;
using PEV.Contracts.Storage;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        // A static field initializer would touch Assembly-CSharp while Program's type
        // initializer runs, before Main installs the game-assembly resolver. Keep it lazy.
        private static LevelEventType[] CarrierFamilies => new[]
        {
            LevelEventType.AddDecoration, LevelEventType.AddParticle, LevelEventType.AddText, LevelEventType.AddObject
        };

        private sealed class FamilyTableSnapshot
        {
            internal readonly Dictionary<string, LevelEventInfo> Infos = new Dictionary<string, LevelEventInfo>();
            internal readonly Dictionary<LevelEventType, string> Names = new Dictionary<LevelEventType, string>();
        }

        private static FamilyTableSnapshot CaptureFamilyTables()
        {
            var snapshot = new FamilyTableSnapshot();
            foreach (var type in CarrierFamilies)
            {
                if (GCS.levelEventsInfo != null && GCS.levelEventsInfo.TryGetValue(type.ToString(), out var info))
                    snapshot.Infos[type.ToString()] = info;
                if (GCS.levelEventTypeString != null && GCS.levelEventTypeString.TryGetValue(type, out var name))
                    snapshot.Names[type] = name;
            }
            return snapshot;
        }

        private static void RestoreFamilyTables(FamilyTableSnapshot snapshot)
        {
            foreach (var type in CarrierFamilies)
            {
                string name = type.ToString();
                if (snapshot.Infos.TryGetValue(name, out var info)) GCS.levelEventsInfo[name] = info;
                else GCS.levelEventsInfo.Remove(name);
                if (snapshot.Names.TryGetValue(type, out var mapped)) GCS.levelEventTypeString[type] = mapped;
                else GCS.levelEventTypeString.Remove(type);
            }
        }

        private static LevelEventInfo MakeFamilyInfo(LevelEventType type, params string[] properties)
        {
            var info = (LevelEventInfo)FormatterServices.GetUninitializedObject(typeof(LevelEventInfo));
            info.name = type.ToString();
            info.type = type;
            info.isDecoration = true;
            info.propertiesInfo = new Dictionary<string, ADOFAI.PropertyInfo>(StringComparer.Ordinal);
            foreach (string property in properties)
                info.propertiesInfo[property] = MakeProp(property, PropertyType.String, "");
            GCS.levelEventTypeString[type] = info.name;
            GCS.levelEventsInfo[info.name] = info;
            return info;
        }

        private static EventManifest FamilyManifest(LevelEventType family, string id, params ParamSpec[] specs)
        {
            var manifest = new EventManifest
            {
                Id = id, PackageId = "tests." + id, Version = "1.0.0",
                Kind = EventKind.Decoration, NativeDecorationType = family
            };
            manifest.Params.AddRange(specs);
            return manifest;
        }

        private static ParamSpec IntParam(string name, int value, int? order = null)
        {
            return new ParamSpec { Name = name, Type = "Int", Default = value, Order = order };
        }

        private static void RunNativeFamilyParamTests()
        {
            Check("NF01 AddParticle params publish into the AddParticle table only", () =>
            {
                var snapshot = CaptureFamilyTables();
                try
                {
                    var decoration = MakeFamilyInfo(LevelEventType.AddDecoration, "tag", "decorationImage", "maskingTarget");
                    var particle = MakeFamilyInfo(LevelEventType.AddParticle, "tag", "decorationImage");
                    var manifest = FamilyManifest(LevelEventType.AddParticle, "nf01", IntParam("amount", 5));
                    RegisterEventOffline(manifest);

                    int virtualType = (int)EventRegistry.GetVirtualType(manifest.Id);
                    string key = DecorationParams.PanelKey(manifest, "amount");
                    Assert(key == "__pev_" + virtualType + "_amount", "generated key lost its virtual type prefix: " + key);
                    Assert(!decoration.propertiesInfo.ContainsKey(key) && !particle.propertiesInfo.ContainsKey(key),
                        "injected key existed before publish");

                    PublishForTest();
                    Assert(particle.propertiesInfo.TryGetValue(key, out var property), "AddParticle metadata missing injected parameter");
                    Assert(!decoration.propertiesInfo.ContainsKey(key), "AddParticle parameter leaked into AddDecoration metadata");
                    Assert(ReferenceEquals(property.levelEventInfo, particle), "injected PropertyInfo points at the wrong family");
                    Assert(property.name == key, "injected PropertyInfo was renamed");
                    Assert(DecorationParams.Owns(key, property), "injected PropertyInfo is not owned");
                    Assert(DecorationParams.IsInjected(key), "injected key not registered");
                    Assert(DecorationParams.InjectedNamesFor(LevelEventType.AddParticle).Contains(key), "family name list missing key");
                    Assert(!DecorationParams.InjectedNamesFor(LevelEventType.AddDecoration).Contains(key), "key listed for AddDecoration");
                    Assert(DecorationParams.PanelKey(manifest, "amount") == key, "published key changed");

                    int count = particle.propertiesInfo.Count;
                    PublishForTest();
                    Assert(particle.propertiesInfo.Count == count && ReferenceEquals(particle.propertiesInfo[key], property),
                        "idempotent Publish duplicated or replaced the AddParticle control");

                    DecorationParams.ClearChart();
                    Assert(!particle.propertiesInfo.ContainsKey(key), "ClearChart left the AddParticle control behind");
                    Assert(!DecorationParams.Owns(key, property) && !DecorationParams.IsInjected(key), "ClearChart left ownership");
                    PublishForTest();
                    Assert(particle.propertiesInfo.TryGetValue(key, out var republished) && !ReferenceEquals(republished, property),
                        "republish did not recreate the AddParticle control");
                    Assert(DecorationParams.Owns(key, republished), "republished control lost ownership");
                    return null;
                }
                finally { RestoreFamilyTables(snapshot); }
            });

            Check("NF02 native passthrough is family-specific and preserves AddDecoration keys", () =>
            {
                var snapshot = CaptureFamilyTables();
                try
                {
                    var decoration = MakeFamilyInfo(LevelEventType.AddDecoration, "tag", "color", "position",
                        "decorationImage", "maskingTarget");
                    var particle = MakeFamilyInfo(LevelEventType.AddParticle, "tag", "color", "position");
                    var text = MakeFamilyInfo(LevelEventType.AddText, "tag", "color", "opacity");
                    decoration.propertiesInfo["color"] = MakeProp("color", PropertyType.Color, "");
                    decoration.propertiesInfo["position"] = MakeProp("position", PropertyType.Vector2, UnityEngine.Vector2.zero);
                    particle.propertiesInfo["color"] = MakeProp("color", PropertyType.MinMaxGradient, "");
                    particle.propertiesInfo["position"] = MakeProp("position", PropertyType.Vector2, UnityEngine.Vector2.zero);
                    text.propertiesInfo["color"] = MakeProp("color", PropertyType.Color, "");
                    text.propertiesInfo["opacity"] = MakeProp("opacity", PropertyType.Float, 1f);
                    var decorationColor = decoration.propertiesInfo["color"];
                    var particleColor = particle.propertiesInfo["color"];
                    var textOpacity = text.propertiesInfo["opacity"];
                    var decorationPosition = decoration.propertiesInfo["position"];

                    var legacy = FamilyManifest(LevelEventType.AddDecoration, "nf02.legacy",
                        new ParamSpec { Name = "color", Type = "String", Default = "ffffff" },
                        IntParam("amount", 1));
                    var particleManifest = FamilyManifest(LevelEventType.AddParticle, "nf02.particle",
                        new ParamSpec { Name = "color", Type = "String", Default = "ff0000" },
                        new ParamSpec { Name = "opacity", Type = "Int", Default = 100 },
                        IntParam("amount", 2));
                    var textManifest = FamilyManifest(LevelEventType.AddText, "nf02.text",
                        new ParamSpec { Name = "color", Type = "String", Default = "ff0000" },
                        new ParamSpec { Name = "opacity", Type = "Float", Default = 100f },
                        IntParam("amount", 3));
                    var legacyBad = FamilyManifest(LevelEventType.AddDecoration, "nf02.legacybad",
                        new ParamSpec { Name = "position", Type = "String", Default = "oops" });
                    RegisterEventOffline(legacy);
                    RegisterEventOffline(particleManifest);
                    RegisterEventOffline(textManifest);
                    RegisterEventOffline(legacyBad);

                    string legacyColorKey = DecorationParams.PanelKey(legacy, "color");
                    string legacyAmountKey = DecorationParams.PanelKey(legacy, "amount");
                    Assert(legacyColorKey == "color", "legacy AddDecoration whitelist key changed before publish");
                    Assert(legacyAmountKey == "__pev_" + (int)EventRegistry.GetVirtualType(legacy.Id) + "_amount",
                        "legacy generated key changed");

                    string particleOpacity = DecorationParams.PanelKey(particleManifest, "opacity");
                    Assert(particleOpacity != "opacity", "AddParticle has no native opacity but reused the bare key");
                    string particleColorKey = DecorationParams.PanelKey(particleManifest, "color");
                    Assert(particleColorKey != "color" &&
                           particleColorKey.StartsWith("__pev_" + (int)EventRegistry.GetVirtualType(particleManifest.Id) + "_"),
                        "AddParticle color:String was reused for native MinMaxGradient");
                    Assert(DecorationParams.PanelKey(textManifest, "opacity") == "opacity", "AddText opacity was not reused");
                    Assert(DecorationParams.PanelKey(textManifest, "color") == "color", "AddText color was not reused");
                    Assert(DecorationParams.PanelKey(legacyBad, "position") != "position",
                        "legacy AddDecoration position:String reused native Vector2 before publish");
                    Assert(!ParamCoercion.TryParameter(new ParamSpec { Name = "color", Type = "String" },
                               particleColor, "ff0000", out _, out string mismatchError),
                        "String color was coerced into a native MinMaxGradient field");
                    Assert(!string.IsNullOrEmpty(mismatchError), "type mismatch produced no error");
                    Assert(ParamCoercion.TryParameter(new ParamSpec { Name = "opacity", Type = "Float" },
                               textOpacity, 100, out object coercedOpacity, out _) &&
                           coercedOpacity is float && Math.Abs((float)coercedOpacity - 100f) < 0.0001f,
                        "compatible Float opacity did not coerce to the native Float");
                    string particleAmount = DecorationParams.PanelKey(particleManifest, "amount");
                    string textAmount = DecorationParams.PanelKey(textManifest, "amount");
                    Assert(particleAmount != textAmount, "two families collided on the same generated parameter name");

                    PublishForTest();
                    Assert(ReferenceEquals(decoration.propertiesInfo["color"], decorationColor) &&
                           ReferenceEquals(particle.propertiesInfo["color"], particleColor) &&
                           ReferenceEquals(text.propertiesInfo["opacity"], textOpacity),
                        "native passthrough replaced a vanilla control");
                    Assert(particle.propertiesInfo.TryGetValue(particleOpacity, out var particleOpacityProp) &&
                           !particle.propertiesInfo.ContainsKey("opacity"),
                        "AddParticle opacity was not generated under a family-scoped key");
                    Assert(particle.propertiesInfo.TryGetValue(particleColorKey, out var particleColorProp) &&
                           DecorationParams.Owns(particleColorKey, particleColorProp) &&
                           particleColorProp.levelEventInfo == particle,
                        "AddParticle color:String was not published as a scoped control");
                    Assert(text.propertiesInfo.ContainsKey("opacity") && !text.propertiesInfo.ContainsKey(particleOpacity),
                        "AddParticle generated key leaked into AddText");
                    string legacyBadPosition = DecorationParams.PanelKey(legacyBad, "position");
                    Assert(legacyBadPosition != "position" &&
                           decoration.propertiesInfo.TryGetValue(legacyBadPosition, out var legacyBadProp) &&
                           DecorationParams.Owns(legacyBadPosition, legacyBadProp),
                        "legacy AddDecoration position:String kept the bare native Vector2 key");
                    Assert(ReferenceEquals(decoration.propertiesInfo["position"], decorationPosition),
                        "native position control was replaced");
                    Assert(decoration.propertiesInfo.ContainsKey(legacyAmountKey) && !particle.propertiesInfo.ContainsKey(legacyAmountKey) &&
                           !text.propertiesInfo.ContainsKey(legacyAmountKey),
                        "AddDecoration generated key leaked into another family");
                    Assert(particle.propertiesInfo.ContainsKey(particleAmount) && text.propertiesInfo.ContainsKey(textAmount) &&
                           !particle.propertiesInfo.ContainsKey(textAmount) && !text.propertiesInfo.ContainsKey(particleAmount),
                        "same-name generated parameters across families aliased");
                    Assert(DecorationParams.Owns(particleOpacity, particleOpacityProp), "family-scoped generated key not owned");
                    Assert(!DecorationParams.Owns("color", particleColor), "reused native control became an injected control");
                    Assert(!DecorationParams.Owns("opacity", textOpacity), "reused native control became an injected control");
                    return null;
                }
                finally { RestoreFamilyTables(snapshot); }
            });

            Check("NF03 condition keys, visibility and ownership follow the AddParticle family", () =>
            {
                var snapshot = CaptureFamilyTables();
                try
                {
                    MakeFamilyInfo(LevelEventType.AddDecoration, "tag", "decorationImage", "maskingTarget");
                    MakeFamilyInfo(LevelEventType.AddParticle, "tag", "decorationImage");
                    var guardSpec = IntParam("guard", 1, 2);
                    guardSpec.ShowIf = new List<string> { "amount", "5" };
                    guardSpec.HideIf = new List<string> { "hide", "1" };
                    var manifest = FamilyManifest(LevelEventType.AddParticle, "nf03",
                        IntParam("amount", 5, 0), IntParam("hide", 0, 1), guardSpec);
                    RegisterEventOffline(manifest);
                    PublishForTest();

                    string amountKey = DecorationParams.PanelKey(manifest, "amount");
                    string hideKey = DecorationParams.PanelKey(manifest, "hide");
                    string guardKey = DecorationParams.PanelKey(manifest, "guard");
                    var guard = ParticleInfo().propertiesInfo[guardKey];
                    Assert(guard.showIfVals.Count == 1 && guard.showIfVals[0].Item1 == amountKey,
                        "showIf referenced the manifest name instead of the injected panel key");
                    Assert(guard.hideIfVals.Count == 0, "hideIf was left for ADOFAI's OR evaluator");
                    Assert(DecorationParams.IsConditional(guardKey), "conditional key not flagged");

                    var ev = CreateRawEvent(1, LevelEventType.AddParticle, new Dictionary<string, object>
                    {
                        [amountKey] = 5, [hideKey] = 0, [guardKey] = 1
                    });
                    var data = new EventInstanceData { Id = manifest.Id, PackageId = manifest.PackageId, Uid = "nf03u", Version = manifest.Version };
                    LevelStorage.Attach(ev, data);
                    Assert(DecorationParams.EvaluateRule(guardKey, ev), "visible condition evaluated false");
                    Assert(guard.CheckIfShown(ev, null), "native ShowIf lookup failed for the injected AddParticle key");

                    ev[amountKey] = 4;
                    Assert(!DecorationParams.EvaluateRule(guardKey, ev), "ShowIf did not hide the control");
                    Assert(!guard.CheckIfShown(ev, null), "native ShowIf did not hide the control");
                    ev[amountKey] = 5; ev[hideKey] = 1;
                    Assert(!DecorationParams.EvaluateRule(guardKey, ev), "HideIf did not hide the control");

                    var decoGuardSpec = IntParam("guard", 1, 1);
                    decoGuardSpec.ShowIf = new List<string> { "amount", "5" };
                    var deco = FamilyManifest(LevelEventType.AddDecoration, "nf03.deco",
                        IntParam("amount", 5, 0), decoGuardSpec);
                    // RegisterAll rejects duplicate ids only; this is a second manifest in the
                    // same running registry and exercises the AddDecoration path unchanged.
                    EventRegistry.RegisterAll(new[] { deco });
                    PublishForTest();
                    string decoAmount = DecorationParams.PanelKey(deco, "amount");
                    string decoGuard = DecorationParams.PanelKey(deco, "guard");
                    var decoProp = DecorationParams.TryGetNativeInfo(out var decoInfo) ? decoInfo.propertiesInfo[decoGuard] : null;
                    Assert(decoProp != null && decoProp.showIfVals.Count == 1 && decoProp.showIfVals[0].Item1 == decoAmount,
                        "AddDecoration condition key translation regressed");
                    Assert(decoInfo.propertiesInfo[decoAmount] != null && decoAmount != amountKey,
                        "AddDecoration generated key collided with the AddParticle one");
                    var boolSpec = new ParamSpec { Name = "flag", Type = "Bool", Default = false };
                    var colorSpec = new ParamSpec { Name = "tint", Type = "Color", Default = "ff0000" };
                    var guardedSpec = IntParam("guarded", 1, 0);
                    guardedSpec.ShowIf = new List<string> { "flag", "Enabled", "tint", "ff0000" };
                    var typedCondition = FamilyManifest(LevelEventType.AddParticle, "nf03.typed",
                        boolSpec, colorSpec, guardedSpec);
                    RegisterEventOffline(typedCondition);
                    PublishForTest();
                    string flagKey = DecorationParams.PanelKey(typedCondition, "flag");
                    string tintKey = DecorationParams.PanelKey(typedCondition, "tint");
                    string guardedKey = DecorationParams.PanelKey(typedCondition, "guarded");
                    var guardedProp = ParticleInfo().propertiesInfo[guardedKey];
                    var typedEvent = CreateRawEvent(1, LevelEventType.AddParticle, new Dictionary<string, object>
                    {
                        [flagKey] = true, [tintKey] = "ff0000", [guardedKey] = 1
                    });
                    var typedData = new EventInstanceData { Id = typedCondition.Id, PackageId = typedCondition.PackageId,
                        Uid = "nf03typedu", Version = typedCondition.Version };
                    LevelStorage.Attach(typedEvent, typedData);
                    Assert(guardedProp.CheckIfShown(typedEvent, null),
                        "Bool Enabled or Color showIf was not evaluated by owned rule override");
                    typedEvent[flagKey] = false;
                    Assert(!guardedProp.CheckIfShown(typedEvent, null), "Bool false did not hide guarded control");
                    var amountSpec = IntParam("amount", 5, 0);
                    var ratioSpec = new ParamSpec { Name = "ratio", Type = "Float", Default = 0.5f };
                    var numericGuard = IntParam("numericGuard", 1, 0);
                    numericGuard.ShowIf = new List<string> { "ratio", "0.5", "ratio", "5e-1", "amount", "+5" };
                    var numericCondition = FamilyManifest(LevelEventType.AddParticle, "nf03.numeric",
                        amountSpec, ratioSpec, numericGuard);
                    RegisterEventOffline(numericCondition);
                    PublishForTest();
                    string ratioKey = DecorationParams.PanelKey(numericCondition, "ratio");
                    string amountKey2 = DecorationParams.PanelKey(numericCondition, "amount");
                    string numericGuardKey = DecorationParams.PanelKey(numericCondition, "numericGuard");
                    var numericProp = ParticleInfo().propertiesInfo[numericGuardKey];
                    var numericEvent = CreateRawEvent(1, LevelEventType.AddParticle, new Dictionary<string, object>
                    {
                        [ratioKey] = 0.5f, [amountKey2] = 5, [numericGuardKey] = 1
                    });
                    var numericData = new EventInstanceData { Id = numericCondition.Id, PackageId = numericCondition.PackageId,
                        Uid = "nf03numericu", Version = numericCondition.Version };
                    LevelStorage.Attach(numericEvent, numericData);
                    var localeBefore = CultureInfo.CurrentCulture;
                    try
                    {
                        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                        Assert(numericProp.CheckIfShown(numericEvent, null),
                            "numeric showIf failed under de-DE or alternate numeric spellings");
                    }
                    finally { CultureInfo.CurrentCulture = localeBefore; }
                    return null;
                }
                finally { RestoreFamilyTables(snapshot); }
            });

            Check("NF04 replaced family metadata invalidates and republishes all families", () =>
            {
                var snapshot = CaptureFamilyTables();
                try
                {
                    var decoration = MakeFamilyInfo(LevelEventType.AddDecoration, "tag", "decorationImage", "maskingTarget");
                    var oldParticle = MakeFamilyInfo(LevelEventType.AddParticle, "tag", "decorationImage");
                    var decorationManifest = FamilyManifest(LevelEventType.AddDecoration, "nf04.deco", IntParam("amount", 1));
                    var particleManifest = FamilyManifest(LevelEventType.AddParticle, "nf04.particle", IntParam("amount", 2));
                    RegisterEventOffline(decorationManifest);
                    RegisterEventOffline(particleManifest);
                    PublishForTest();
                    string decoKey = DecorationParams.PanelKey(decorationManifest, "amount");
                    string particleKey = DecorationParams.PanelKey(particleManifest, "amount");
                    var oldParticleProp = oldParticle.propertiesInfo[particleKey];
                    Assert(decoration.propertiesInfo.ContainsKey(decoKey), "setup: AddDecoration control missing");

                    var newParticle = MakeFamilyInfo(LevelEventType.AddParticle, "tag", "decorationImage", "extra");
                    PublishForTest();
                    Assert(!oldParticle.propertiesInfo.ContainsKey(particleKey), "stale AddParticle control survived metadata replacement");
                    Assert(newParticle.propertiesInfo.TryGetValue(particleKey, out var newParticleProp) &&
                           !ReferenceEquals(newParticleProp, oldParticleProp),
                        "replacement AddParticle table did not receive a fresh control");
                    Assert(newParticleProp.levelEventInfo == newParticle && DecorationParams.Owns(particleKey, newParticleProp),
                        "replacement control points at the old family metadata");
                    Assert(decoration.propertiesInfo.ContainsKey(decoKey), "metadata replacement did not rebuild AddDecoration");
                    Assert(DecorationParams.TryGetNativeInfo(out var freshDeco) && freshDeco.propertiesInfo[decoKey] != null &&
                           DecorationParams.Owns(decoKey, freshDeco.propertiesInfo[decoKey]),
                        "AddDecoration republish lost ownership");
                    return null;
                }
                finally { RestoreFamilyTables(snapshot); }
            });

            Check("NF05 all four declared families inject into their own metadata", () =>
            {
                var snapshot = CaptureFamilyTables();
                try
                {
                    var decoration = MakeFamilyInfo(LevelEventType.AddDecoration, "tag", "color");
                    var particle = MakeFamilyInfo(LevelEventType.AddParticle, "tag", "color");
                    var text = MakeFamilyInfo(LevelEventType.AddText, "tag", "color");
                    var obj = MakeFamilyInfo(LevelEventType.AddObject, "tag");
                    decoration.propertiesInfo["color"] = MakeProp("color", PropertyType.Color, "");
                    particle.propertiesInfo["color"] = MakeProp("color", PropertyType.MinMaxGradient, "");
                    text.propertiesInfo["color"] = MakeProp("color", PropertyType.Color, "");
                    var families = new[]
                    {
                        LevelEventType.AddDecoration, LevelEventType.AddParticle,
                        LevelEventType.AddText, LevelEventType.AddObject
                    };
                    var infos = new Dictionary<LevelEventType, LevelEventInfo>
                    {
                        [LevelEventType.AddDecoration] = decoration,
                        [LevelEventType.AddParticle] = particle,
                        [LevelEventType.AddText] = text,
                        [LevelEventType.AddObject] = obj
                    };
                    var nativeColor = decoration.propertiesInfo["color"];
                    var particleColor = particle.propertiesInfo["color"];
                    var textColor = text.propertiesInfo["color"];
                    var manifests = new Dictionary<LevelEventType, EventManifest>();
                    int order = 0;
                    foreach (var family in families)
                    {
                        var manifest = FamilyManifest(family, "nf05." + family,
                            new ParamSpec { Name = "color", Type = "String", Default = "ffffff" },
                            IntParam("amount", ++order));
                        manifests[family] = manifest;
                        RegisterEventOffline(manifest);
                    }

                    var amountKeys = new Dictionary<LevelEventType, string>();
                    foreach (var family in families)
                    {
                        string color = DecorationParams.PanelKey(manifests[family], "color");
                        bool stringBacked = family == LevelEventType.AddDecoration || family == LevelEventType.AddText;
                        if (!stringBacked)
                            Assert(color != "color", family + " reused a bare color key without a text-backed native color");
                        else Assert(color == "color", family + " did not reuse its native Color field");
                        if (color != "color")
                        {
                            PublishForTest();
                            Assert(infos[family].propertiesInfo.TryGetValue(color, out var scopedColor) &&
                                   DecorationParams.Owns(color, scopedColor) && scopedColor.levelEventInfo == infos[family],
                                family + " did not publish its scoped color control");
                            DecorationParams.ClearChart();
                        }
                        amountKeys[family] = DecorationParams.PanelKey(manifests[family], "amount");
                        Assert(amountKeys[family].StartsWith("__pev_" + (int)EventRegistry.GetVirtualType(manifests[family].Id) + "_"),
                            family + " generated key has no virtual type prefix");
                    }
                    Assert(amountKeys.Values.Distinct().Count() == families.Length, "family generated keys collided");

                    PublishForTest();
                    foreach (var family in families)
                    {
                        var info = infos[family];
                        Assert(info.propertiesInfo.TryGetValue(amountKeys[family], out var property),
                            family + " did not receive its generated parameter");
                        Assert(ReferenceEquals(property.levelEventInfo, info) && DecorationParams.Owns(amountKeys[family], property),
                            family + " injected control has the wrong owner");
                        foreach (var other in families)
                            if (other != family)
                                Assert(!infos[other].propertiesInfo.ContainsKey(amountKeys[family]),
                                    family + " parameter leaked into " + other);
                    }
                    Assert(ReferenceEquals(decoration.propertiesInfo["color"], nativeColor) &&
                           ReferenceEquals(particle.propertiesInfo["color"], particleColor) &&
                           ReferenceEquals(text.propertiesInfo["color"], textColor),
                        "a native color control was replaced while publishing four families");
                    string objectColor = DecorationParams.PanelKey(manifests[LevelEventType.AddObject], "color");
                    Assert(obj.propertiesInfo.TryGetValue(objectColor, out var objectColorProp) &&
                           DecorationParams.Owns(objectColor, objectColorProp) && objectColorProp.levelEventInfo == obj,
                        "AddObject's whitelisted-but-missing color was not injected as a scoped control");

                    var injectedFamilies = new HashSet<LevelEventType>(DecorationParams.InjectedFamilies);
                    Assert(injectedFamilies.Count == families.Length && families.All(injectedFamilies.Contains),
                        "InjectedFamilies did not list all four families");
                    Assert(DecorationParams.InjectedNames.Contains(amountKeys[LevelEventType.AddDecoration]) &&
                           !DecorationParams.InjectedNames.Contains(amountKeys[LevelEventType.AddParticle]),
                        "legacy InjectedNames view changed beyond AddDecoration");
                    return null;
                }
                finally { RestoreFamilyTables(snapshot); }
            });

            Check("NF06 runtime parameter boundaries map LongString/File and reject native-only coercions", () =>
            {
                var snapshot = CaptureFamilyTables();
                try
                {
                    string badJson = @"{ ""schema"": 2, ""packageId"": ""com.test.types"", ""version"": ""1.0.0"",
                      ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
                      ""events"": [{ ""id"": ""com.test.types.ev"", ""kind"": ""decoration"", ""name"": { ""en"": ""Types"" },
                        ""params"": [{ ""name"": ""color"", ""type"": ""MinMaxGradient"", ""default"": ""ff0000"" }] }] }";
                    var bad = EventManifest.ParsePackage(badJson, "types.event", out string badError);
                    Assert(bad == null && !string.IsNullOrEmpty(badError) && badError.Contains("unsupported type"),
                        "runtime manifest parser accepted an unsupported native-only type");
                    var badToken = EventManifest.ParsePackage(badJson.Replace("\"MinMaxGradient\"", "[\"Float\"]"),
                        "types.event", out string tokenError);
                    Assert(badToken == null && !string.IsNullOrEmpty(tokenError),
                        "non-scalar param type did not fail as a manifest error");

                    string enumJson = @"{ ""schema"": 2, ""packageId"": ""com.test.types"", ""version"": ""1.0.0"",
                      ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
                      ""events"": [{ ""id"": ""com.test.types.enum"", ""kind"": ""action"", ""name"": { ""en"": ""Enum"" },
                        ""params"": [{ ""name"": ""dir"", ""type"": ""Enum:DecPlacementType"", ""default"": 0 }] }] }";
                    var enumDefs = EventManifest.ParsePackage(enumJson, "types.event", out string enumJsonError);
                    Assert(enumDefs != null && enumDefs.Count == 1 &&
                           enumDefs[0].Params[0].Default is string &&
                           (string)enumDefs[0].Params[0].Default == Enum.GetNames(typeof(DecPlacementType))[0],
                        "numeric explicit Enum default was not normalized to its member name: " + enumJsonError);
                    Assert(string.Equals(enumDefs[0].Params[0].ToPropertyDict()["type"] as string,
                              "Enum:DecPlacementType", StringComparison.Ordinal),
                        "host-native global enum name should be preserved for the real PropertyInfo constructor");
                    string levelMember = Enum.GetNames(typeof(ADOFAI.LevelEventType))[0];
                    string shortNamespaced = enumJson.Replace("Enum:DecPlacementType", "Enum:LevelEventType")
                        .Replace("\"default\": 0", "\"default\": \"" + levelMember + "\"");
                    var shortDefs = EventManifest.ParsePackage(shortNamespaced, "types.event", out string shortError);
                    Assert(shortDefs != null && string.Equals(shortDefs[0].Params[0].ToPropertyDict()["type"] as string,
                              "Enum:" + typeof(ADOFAI.LevelEventType).AssemblyQualifiedName, StringComparison.Ordinal),
                        "short name the real host cannot resolve was not rewritten to AQN: " + shortError);
                    string easeJson = enumJson.Replace("Enum:DecPlacementType", "Enum:Ease")
                        .Replace("\"default\": 0", "\"default\": \"OutQuad\"");
                    var easeDefs = EventManifest.ParsePackage(easeJson, "types.event", out string easeError);
                    Assert(easeDefs != null && string.Equals(easeDefs[0].Params[0].ToPropertyDict()["type"] as string,
                              "Enum:Ease", StringComparison.Ordinal),
                        "built-in Ease alias was rewritten and would lose native dropdown/localization: " + easeError);
                    foreach (string badDefaultText in new[] { "\"999\"", "\"-1\"", "\"0,1\"", "1.5" })
                    {
                        var rejectedDefault = EventManifest.ParsePackage(
                            enumJson.Replace("\"default\": 0", "\"default\": " + badDefaultText),
                            "types.event", out string defaultError);
                        Assert(rejectedDefault == null && !string.IsNullOrEmpty(defaultError),
                            "invalid explicit Enum default accepted: " + badDefaultText);
                    }
                    var badEnum = EventManifest.ParsePackage(enumJson.Replace("Enum:DecPlacementType", "Enum:No.Such.Type, NoSuchAssembly"),
                        "types.event", out string badEnumError);
                    Assert(badEnum == null && !string.IsNullOrEmpty(badEnumError),
                        "unresolvable Enum type was accepted by the runtime parser");
                    var nonEnum = EventManifest.ParsePackage(enumJson.Replace("Enum:DecPlacementType", "Enum:System.String, mscorlib"),
                        "types.event", out string nonEnumError);
                    Assert(nonEnum == null && !string.IsNullOrEmpty(nonEnumError),
                        "non-enum CLR type was accepted after Enum:");
                    var badDefault = EventManifest.ParsePackage(enumJson.Replace("\"default\": 0", "\"default\": 999999"),
                        "types.event", out string badDefaultError);
                    Assert(badDefault == null && !string.IsNullOrEmpty(badDefaultError),
                        "undefined numeric Enum default was accepted");
                    string defaultJson(string paramType, string paramDefault) =>
                        @"{ ""schema"": 2, ""packageId"": ""com.test.defaults"", ""version"": ""1.0.0"",
                          ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
                          ""events"": [{ ""id"": ""com.test.defaults.ev"", ""kind"": ""decoration"", ""name"": { ""en"": ""Defaults"" },
                            ""params"": [{ ""name"": ""v"", ""type"": """ + paramType + @""", ""default"": " + paramDefault + @" }] }] }";
                    foreach (var badShape in new[] {
                        new[] { "Float", "\"abc\"" }, new[] { "Int", "\"abc\"" }, new[] { "Int", "1.5" },
                        new[] { "Bool", "\"true\"" }, new[] { "Bool", "1" }, new[] { "Vector2", "[1]" },
                        new[] { "Vector2", "[\"x\",0]" }, new[] { "FloatPair", "[1,\"x\"]" },
                        new[] { "Tile", "[0,\"Nope\"]" }, new[] { "String", "[]" }, new[] { "File", "1" }, new[] { "Color", "123" } })
                    {
                        var parsedDefault = EventManifest.ParsePackage(defaultJson(badShape[0], badShape[1]),
                            "defaults.event", out string shapeError);
                        Assert(parsedDefault == null && !string.IsNullOrEmpty(shapeError),
                            "malformed " + badShape[0] + " default accepted: " + badShape[1]);
                    }
                    var validDefaults = EventManifest.ParsePackage(defaultJson("Tile", "[0, \"ThisTile\"]"),
                        "defaults.event", out string validDefaultError);
                    Assert(validDefaults != null, "valid Tile default rejected: " + validDefaultError);
                    foreach (string ratingBad in new[] { "2147483648", "1e30", "\"abc\"" })
                    {
                        var ratingRejected = EventManifest.ParsePackage(defaultJson("Rating", ratingBad),
                            "defaults.event", out string ratingError);
                        Assert(ratingRejected == null && !string.IsNullOrEmpty(ratingError),
                            "invalid Rating default accepted: " + ratingBad);
                    }
                    Assert(EventManifest.ParsePackage(defaultJson("Rating", "2.5"), "defaults.event", out _) != null,
                        "finite in-range Rating default rejected");
                    foreach (string badBounds in new[] {
                        "\"min\": 2147483647, \"max\": 2147483648",
                        "\"min\": 1e20" })
                    {
                        var boundsRejected = EventManifest.ParsePackage(
                            defaultJson("Int", "0").Replace("\"default\": 0", "\"default\": 0, " + badBounds),
                            "defaults.event", out string boundsError);
                        Assert(boundsRejected == null && !string.IsNullOrEmpty(boundsError),
                            "invalid Int bound accepted: " + badBounds);
                    }
                    Assert(EventManifest.ParsePackage(
                              defaultJson("Float", "0").Replace("\"default\": 0", "\"default\": 0, \"max\": 1e300"),
                              "defaults.event", out _) == null,
                        "Float bound outside Single range accepted");
                    Assert(EventManifest.ParsePackage(
                              defaultJson("Vector2", "[0,0]").Replace("\"default\": [0,0]", "\"default\": [0,0], \"min\": 1"),
                              "defaults.event", out _) == null,
                        "scalar Vector2 bound accepted");
                    string spacedEase = enumJson.Replace("Enum:DecPlacementType", "Enum: Ease")
                        .Replace("\"default\": 0", "\"default\": \"OutQuad\"");
                    var spacedDefs = EventManifest.ParsePackage(spacedEase, "types.event", out string spacedError);
                    Assert(spacedDefs != null &&
                           (spacedDefs[0].Params[0].ToPropertyDict()["type"] as string ?? "").StartsWith("Enum:DG.Tweening.Ease,", StringComparison.Ordinal),
                        "Enum with whitespace after colon leaked raw text to real PropertyInfo: " + spacedError);
                    string coreShort = enumJson.Replace("Enum:DecPlacementType", "Enum:DayOfWeek")
                        .Replace("\"default\": 0", "\"default\": \"Monday\"");
                    var coreDefs = EventManifest.ParsePackage(coreShort, "types.event", out string coreError);
                    Assert(coreDefs != null &&
                           string.Equals(coreDefs[0].Params[0].ToPropertyDict()["type"] as string,
                               "Enum:" + typeof(DayOfWeek).AssemblyQualifiedName, StringComparison.Ordinal),
                        "corelib short enum kept unresolvable text: " + coreError);
                    bool directRejected = false;
                    try { new ParamSpec { Name = "bad", Type = "Bool", Default = "true" }.ToPropertyDict(); }
                    catch (ArgumentException) { directRejected = true; }
                    Assert(directRejected, "direct ParamSpec with malformed default reached ToPropertyDict");
                    var directEnum = new ParamSpec { Name = "dir", Type = "Enum:DecPlacementType", Default = 0 };
                    var directDict = directEnum.ToPropertyDict();
                    Assert(directEnum.Default is string && (string)directEnum.Default == Enum.GetNames(typeof(DecPlacementType))[0] &&
                           string.Equals(directDict["type"] as string, "Enum:DecPlacementType", StringComparison.Ordinal),
                        "direct ParamSpec enum was not normalized/validated at ToPropertyDict");
                    var directText = new ParamSpec { Name = "notes", Type = "Text", Default = "line1\nline2" };
                    var directTextDict = directText.ToPropertyDict();
                    Assert(string.Equals(directTextDict["type"] as string, "Text", StringComparison.Ordinal) &&
                           directText.Type == "LongString", "direct legacy Text ParamSpec was not normalized");
                    bool choiceBoundsRejected = false;
                    try
                    {
                        new ParamSpec { Name = "c", Type = "Choice", Options = new List<string> { "A" }, Default = "A", Min = 0, Max = 1 }
                            .ToPropertyDict();
                    }
                    catch (ArgumentException) { choiceBoundsRejected = true; }
                    Assert(choiceBoundsRejected, "Choice min/max bounds were not rejected by ToPropertyDict");
                    var directChoice = new ParamSpec { Name = "c", Type = "Choice",
                        Options = new List<string> { "A" }, Default = "A" };
                    var directChoiceDict = directChoice.ToPropertyDict();
                    Assert(!string.IsNullOrEmpty(directChoice.ResolvedType) &&
                           (directChoiceDict["type"] as string ?? "").StartsWith("Enum:", StringComparison.Ordinal) &&
                           (directChoiceDict["type"] as string) != "Choice",
                        "direct Choice ParamSpec was not resolved to a host enum type");
                    var fallbackEnum = new ParamSpec { Name = "old", Type = "Enum:Old.Gone, OldAssembly",
                        Options = new List<string> { "One" }, Default = "One" };
                    fallbackEnum.OptionLabels.Add(new OptionSpec { Key = "One" });
                    var fallbackDict = fallbackEnum.ToPropertyDict();
                    Assert(!string.IsNullOrEmpty(fallbackEnum.ResolvedType) &&
                           (fallbackDict["type"] as string ?? "").StartsWith("Enum:", StringComparison.Ordinal) &&
                           ((string)fallbackDict["type"]).Contains("PEV.DynamicChoices"),
                        "direct fallback Enum ParamSpec leaked unresolvable raw type");
                    var missingFloatPair = EventManifest.ParsePackage(
                        defaultJson("Vector2", "[0,0]").Replace("\"type\": \"Vector2\", \"default\": [0,0]", "\"type\": \"FloatPair\""),
                        "defaults.event", out string missingFloatPairError);
                    Assert(missingFloatPair == null && !string.IsNullOrEmpty(missingFloatPairError),
                        "FloatPair without default was accepted (real Validate would dereference null)");
                    Assert(EventManifest.ParsePackage(
                              defaultJson("Int", "0").Replace("\"default\": 0", "\"default\": 0, \"order\": 1.5"),
                              "defaults.event", out _) == null, "fractional order accepted");
                    Assert(EventManifest.ParsePackage(
                              defaultJson("Int", "0").Replace("\"default\": 0", "\"default\": 0, \"order\": 2147483648"),
                              "defaults.event", out _) == null, "out-of-range order accepted");
                    Assert(EventManifest.ParsePackage(
                              defaultJson("Int", "0").Replace("\"default\": 0", "\"default\": 0, \"hidden\": \"yes\""),
                              "defaults.event", out _) == null, "non-boolean hidden accepted");
                    foreach (string badMeta in new[] {
                        "\"unit\": {\"x\": 1}", "\"unit\": [1]", "\"unit\": 12",
                        "\"group\": {\"x\": 1}", "\"group\": [\"g\"]", "\"fileKind\": {\"k\": 1}",
                        "\"fileType\": [\"Video\"]" })
                    {
                        Assert(EventManifest.ParsePackage(
                                  defaultJson("Float", "0").Replace("\"default\": 0", "\"default\": 0, " + badMeta),
                                  "defaults.event", out _) == null,
                            "malformed parameter metadata accepted: " + badMeta);
                    }
                    Assert(EventManifest.ParsePackage(
                              defaultJson("Int", "0").Replace("\"kind\": \"decoration\",",
                                  "\"kind\": \"decoration\", \"decoration\": { \"hideNative\": [{\"a\":1}] },"),
                              "defaults.event", out _) == null, "malformed hideNative entry accepted");
                    Assert(EventManifest.ParsePackage(
                              defaultJson("Int", "0").Replace("\"kind\": \"decoration\",", "\"kind\": {\"x\":1},"),
                              "defaults.event", out _) == null, "non-string kind accepted");
                    Assert(EventManifest.ParsePackage(
                              defaultJson("Int", "0").Replace("\"packageId\": \"com.test.defaults\",",
                                  "\"packageId\": {\"x\":1},"),
                              "defaults.event", out _) == null, "non-string packageId accepted");
                    string ConditionManifest(string extra) =>
                        @"{ ""schema"": 2, ""packageId"": ""com.test.conditions"", ""version"": ""1.0.0"",
                          ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
                          ""events"": [{ ""id"": ""com.test.conditions.ev"", ""kind"": ""action"", ""name"": { ""en"": ""Conditions"" },
                            ""params"": [{ ""name"": ""mode"", ""type"": ""Int"", ""default"": 1 },
                              { ""name"": ""amount"", ""type"": ""Float"", ""default"": 0.5, " + extra + @" }] }] }";
                    Assert(EventManifest.ParsePackage(
                              ConditionManifest(@"""showIf"": [""mode"", ""1"", ""amount"", ""0.5""], ""hideIf"": [""amount"", ""0""]"),
                              "conditions.event", out string validConditionError) != null,
                        "valid visibility conditions rejected: " + validConditionError);
                    foreach (string badCondition in new[] {
                        @"""showIf"": [""missing"", ""1""]",
                        @"""showIf"": [""mode"", ""1.5""]",
                        @"""showIf"": [""mode"", ""2147483648""]",
                        @"""hideIf"": [""amount"", ""abc""]",
                        @"""hideIf"": [""amount"", ""NaN""]",
                        @"""showIf"": ""mode""",
                        @"""showIf"": [""mode"", [""1""]]",
                        @"""showIf"": [""mode"", null]" })
                    {
                        var badConditions = EventManifest.ParsePackage(ConditionManifest(badCondition),
                            "conditions.event", out string conditionError);
                        Assert(badConditions == null && !string.IsNullOrEmpty(conditionError),
                            "invalid visibility condition accepted: " + badCondition);
                    }

                    string DecorationConditionManifest(string extra) =>
                        ConditionManifest(extra).Replace("\"kind\": \"action\"", "\"kind\": \"decoration\"");
                    Assert(EventManifest.ParsePackage(
                              DecorationConditionManifest(@"""showIf"": [""rotation"", ""45.5"", ""depth"", ""5"", ""opacity"", ""0""]"),
                              "conditions.event", out string validNativeConditionError) != null,
                        "valid native decoration conditions rejected: " + validNativeConditionError);
                    foreach (string badNativeCondition in new[] {
                        @"""showIf"": [""rotation"", ""abc""]",
                        @"""showIf"": [""depth"", ""1.5""]",
                        @"""hideIf"": [""opacity"", ""NaN""]",
                        @"""hideIf"": [""failHitboxRotation"", ""bad""]" })
                    {
                        Assert(EventManifest.ParsePackage(DecorationConditionManifest(badNativeCondition),
                                  "conditions.event", out _) == null,
                            "invalid native decoration condition accepted: " + badNativeCondition);
                    }
                    string FamilyConditionManifest(string family, string extra) =>
                        DecorationConditionManifest(extra).Replace("\"kind\": \"decoration\"",
                            "\"kind\": \"decoration\", \"decoration\": { \"nativeType\": \"" + family + "\" }");
                    foreach (var badFamilyCondition in new[] {
                        new[] { "AddParticle", "opacity", "50" }, new[] { "AddParticle", "tile", "Start" },
                        new[] { "AddText", "hitbox", "None" }, new[] { "AddText", "tile", "Start" },
                        new[] { "AddObject", "color", "abc" }, new[] { "AddObject", "opacity", "50" },
                        new[] { "AddObject", "hitboxEventTag", "x" } })
                    {
                        string condition = @"""showIf"": [""" + badFamilyCondition[1] + @""", """ + badFamilyCondition[2] + @"""]";
                        Assert(EventManifest.ParsePackage(FamilyConditionManifest(badFamilyCondition[0], condition),
                                  "conditions.event", out _) == null,
                            "native field absent from family accepted: " + string.Join("/", badFamilyCondition));
                    }
                    foreach (var goodFamilyCondition in new[] {
                        new[] { "AddParticle", "depth", "5" }, new[] { "AddParticle", "color", "abc" },
                        new[] { "AddText", "opacity", "50" }, new[] { "AddText", "color", "abc" },
                        new[] { "AddObject", "depth", "5" }, new[] { "AddObject", "rotation", "45.5" } })
                    {
                        string condition = @"""showIf"": [""" + goodFamilyCondition[1] + @""", """ + goodFamilyCondition[2] + @"""]";
                        Assert(EventManifest.ParsePackage(FamilyConditionManifest(goodFamilyCondition[0], condition),
                                  "conditions.event", out string familyError) != null,
                            "valid family native condition rejected: " + string.Join("/", goodFamilyCondition) + " " + familyError);
                    }
                    Assert(EventManifest.ParsePackage(
                              DecorationConditionManifest(@"""hideIf"": [""amount"", ""0""]").Replace("\"kind\": \"decoration\"",
                                  "\"kind\": \"decoration\", \"decoration\": { \"nativeType\": \"addtext\" }"),
                              "conditions.event", out _) == null, "lower-case nativeType accepted");
                    var previousCulture = CultureInfo.CurrentCulture;
                    try
                    {
                        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                        Assert(EventManifest.ParsePackage(
                                  ConditionManifest(@"""showIf"": [""mode"", 1.0, ""amount"", 0.5]"),
                                  "conditions.event", out string cultureError) != null,
                            "JSON numeric conditions rejected under decimal-comma culture: " + cultureError);
                        Assert(EventManifest.ParsePackage(
                                  DecorationConditionManifest(@"""showIf"": [""rotation"", 0.5]"),
                                  "conditions.event", out string nativeCultureError) != null,
                            "JSON native numeric condition rejected under decimal-comma culture: " + nativeCultureError);
                    }
                    finally { CultureInfo.CurrentCulture = previousCulture; }

                    var textSpec = new ParamSpec { Name = "notes", Type = "LongString", Default = "" };
                    var textDict = textSpec.ToPropertyDict();
                    Assert(string.Equals(textDict["type"] as string, "Text", StringComparison.Ordinal),
                        "LongString was not translated to the real PropertyInfo key Text");
                    var textProperty = MakeProp("notes", PropertyType.LongString, "");
                    Assert(ParamCoercion.TryParameter(textSpec, textProperty, "line1\nline2", out object textValue, out string textError) &&
                           textValue is string, "LongString parameter rejected after host mapping: " + textError);

                    var fileSpec = new ParamSpec { Name = "asset", Type = "File", Default = "" };
                    var fileDict = fileSpec.ToPropertyDict();
                    Assert(fileDict.TryGetValue("fileType", out object fileType) && string.Equals(fileType as string, "Audio", StringComparison.Ordinal),
                        "File parameter without fileKind did not supply the required host fileType key");

                    var particle = MakeFamilyInfo(LevelEventType.AddParticle, "tag", "color", "relativeTo");
                    particle.propertiesInfo["color"] = MakeProp("color", PropertyType.MinMaxGradient, "");
                    particle.propertiesInfo["relativeTo"] = MakeProp("relativeTo", PropertyType.Enum, 0);
                    particle.propertiesInfo["relativeTo"].enumType = typeof(DecPlacementType);
                    var gradientSpec = new ParamSpec { Name = "color", Type = "MinMaxGradient", Default = "ff0000" };
                    Assert(!ParamCoercion.IsNativeTypeCompatible(gradientSpec, particle.propertiesInfo["color"]),
                        "declaring MinMaxGradient still reused the native field");
                    Assert(!ParamCoercion.TryParameter(gradientSpec, particle.propertiesInfo["color"], "ff0000", out _, out _),
                        "string was accepted for an explicitly declared MinMaxGradient field");

                    string enumName = Enum.GetNames(typeof(DecPlacementType))[0];
                    var enumSpec = new ParamSpec { Name = "relativeTo", Type = "Enum:DecPlacementType", Default = enumName };
                    var enumManifest = FamilyManifest(LevelEventType.AddParticle, "nf06.enum", enumSpec);
                    RegisterEventOffline(enumManifest);
                    Assert(DecorationParams.PanelKey(enumManifest, "relativeTo") == "relativeTo",
                        "explicit Enum:DecPlacementType lost native passthrough");
                    Assert(ParamCoercion.TryParameter(enumSpec, particle.propertiesInfo["relativeTo"], enumName,
                               out object enumValue, out string enumError) &&
                           enumValue is DecPlacementType &&
                           (DecPlacementType)enumValue == (DecPlacementType)Enum.Parse(typeof(DecPlacementType), enumName),
                        "explicit native enum did not coerce through the host enumType: " + enumError);
                    var qualifiedSpec = new ParamSpec { Name = "relativeTo", Type = "Enum:DecPlacementType, Assembly-CSharp", Default = enumName };
                    bool qualifiedOk = ParamCoercion.TryParameter(qualifiedSpec, particle.propertiesInfo["relativeTo"], enumName, out _, out string qualifiedError);
                    Assert(ParamCoercion.IsNativeTypeCompatible(qualifiedSpec, particle.propertiesInfo["relativeTo"]) && qualifiedOk,
                        "partial assembly-qualified Enum was rejected: " + qualifiedError);
                    Assert(!ParamCoercion.IsNativeTypeCompatible(new ParamSpec { Name = "relativeTo", Type = "Enum:Ease" },
                               particle.propertiesInfo["relativeTo"]),
                        "a different enum type was accepted for native relativeTo");

                    var parseCapabilities = typeof(PEV.Loading.EventLoader).GetMethod("ParseCapabilities",
                        BindingFlags.Static | BindingFlags.NonPublic);
                    Assert(parseCapabilities != null, "EventLoader.ParseCapabilities not found");
                    foreach (string field in new[] { "required", "optional" })
                    {
                        Exception rejected = null;
                        try
                        {
                            parseCapabilities.Invoke(null, new object[] {
                                Newtonsoft.Json.Linq.JObject.Parse("{ \"" + field + "\": [\"scope.export-only\"] }")
                            });
                        }
                        catch (TargetInvocationException wrapped) { rejected = wrapped.InnerException; }
                        Assert(rejected is InvalidDataException && rejected.Message.Contains("scope.export-only"),
                            "manifest capabilities." + field + " accepted runtime-only scope.export-only");
                    }
                    return null;
                }
                finally { RestoreFamilyTables(snapshot); }
            });
        }

        private static LevelEventInfo ParticleInfo()
        {
            Assert(DecorationParams.TryGetInfo(LevelEventType.AddParticle, out var info), "AddParticle metadata missing");
            return info;
        }

        private static void PublishForTest()
        {
            DecorationParams.Publish(null, TestPropertyInfo);
        }

        /// <summary>
        /// ADOFAI's PropertyInfo(Dictionary, LevelEventInfo) constructor uses the netstandard
        /// CollectionExtensions type, which is not present in this net48 headless host. Build the
        /// same data-only surface through FormatterServices and mirror the fields the tests read.
        /// </summary>
        private static ADOFAI.PropertyInfo TestPropertyInfo(Dictionary<string, object> dict, LevelEventInfo info)
        {
            var property = (ADOFAI.PropertyInfo)FormatterServices.GetUninitializedObject(typeof(ADOFAI.PropertyInfo));
            property.dict = dict;
            property.levelEventInfo = info;
            property.name = dict.TryGetValue("name", out var name) ? name as string : null;
            if (dict.TryGetValue("type", out var typeRaw) && typeRaw is string typeName)
            {
                if (string.Equals(typeName, "Text", StringComparison.OrdinalIgnoreCase))
                    property.type = PropertyType.LongString;
                else if (Enum.TryParse<PropertyType>(typeName, true, out var type))
                    property.type = type;
            }
            if (dict.TryGetValue("default", out var defaultValue)) property.value_default = defaultValue;
            if (dict.TryGetValue("invisible", out var invisible) && invisible is bool hidden) property.invisible = hidden;
            property.showIfVals = ConditionPairs(dict, "showIf");
            property.hideIfVals = ConditionPairs(dict, "hideIf");
            return property;
        }

        private static List<Tuple<string, string>> ConditionPairs(Dictionary<string, object> dict, string key)
        {
            var result = new List<Tuple<string, string>>();
            if (!dict.TryGetValue(key, out var raw) || !(raw is IEnumerable<object> items)) return result;
            var values = items.ToList();
            for (int i = 0; i + 1 < values.Count; i += 2)
                result.Add(Tuple.Create(values[i]?.ToString(), values[i + 1]?.ToString()));
            return result;
        }
    }
}
