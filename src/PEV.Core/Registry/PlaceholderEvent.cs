using PEV.Contracts.Storage;
using PEV.Model;

namespace PEV.Registry
{
    /// <summary>Built-in read-only placeholder event preserving missing or untrusted event payloads verbatim.</summary>
    public static class PlaceholderEvent
    {
        public const string Id = "pev.missing";

        public static EventManifest Build()
        {
            var m = new EventManifest
            {
                Schema = EventManifest.SupportedSchema,
                PackageId = Id,
                Id = Id,
                Version = "2.0.0",
                Kind = EventKind.Action,
                Category = "Conveniences",
                IsPlaceholder = true
            };
            m.Names["English"] = "Missing / Untrusted Event";
            m.Names["ChineseSimplified"] = "缺失或未信任事件";

            m.Params.Add(new ParamSpec { Name = "originalId", Type = "String", Default = "", CustomLabel = "Event ID" });
            m.Params.Add(new ParamSpec { Name = "originalVersion", Type = "String", Default = "", CustomLabel = "Version" });
            m.Params.Add(new ParamSpec { Name = "payloadPreview", Type = "String", Default = "", CustomLabel = "Payload" });
            return m;
        }
    }
}
