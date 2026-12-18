using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace PEV.Loading
{
    // Inspect the PE metadata without executing the image or adding it to the AppDomain.
    // The target UMM ships Cecil inside Harmony as an internal type. Fail closed if the
    // installed host lacks that reader; do not substitute Assembly.Load for inspection.
    internal sealed class NativeImage
    {
        internal string Path;
        internal string Name;
        internal string FullName;
        internal string Hash;
        internal Guid Mvid;
        internal int Length;
        internal readonly List<AssemblyName> References = new List<AssemblyName>();

        private static readonly MethodInfo ReadAssembly = typeof(HarmonyLib.Harmony).Assembly
            .GetType("Mono.Cecil.AssemblyDefinition")?.GetMethod("ReadAssembly", new[] { typeof(Stream) });

        private static object Get(object obj, string prop) => obj.GetType().GetProperty(prop).GetValue(obj);

        internal static NativeImage Inspect(string path, byte[] bytes)
        {
            if (ReadAssembly == null) throw new NotSupportedException("Harmony metadata reader unavailable");
            using var stream = new MemoryStream(bytes, writable: false);
            using var definition = (IDisposable)ReadAssembly.Invoke(null, new object[] { stream });
            var module = Get(definition, "MainModule");
            var full = (string)Get(definition, "FullName");
            using var sha = SHA256.Create();
            var image = new NativeImage
            {
                Path = path,
                Name = new AssemblyName(full).Name,
                FullName = full,
                Mvid = (Guid)Get(module, "Mvid"),
                Length = bytes.Length,
                Hash = BitConverter.ToString(sha.ComputeHash(bytes))
            };
            if (string.IsNullOrEmpty(image.Name) || image.Mvid == Guid.Empty)
                throw new InvalidDataException("missing assembly identity: " + path);
            foreach (var reference in (IEnumerable)Get(module, "AssemblyReferences"))
            {
                if (image.References.Count >= 512) throw new InvalidDataException("too many assembly references");
                image.References.Add(new AssemblyName((string)Get(reference, "FullName")));
            }
            return image;
        }
    }
}
