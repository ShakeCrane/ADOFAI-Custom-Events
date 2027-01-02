// Generates a LOCAL-ONLY host enum catalog from raw CLR metadata in an ADOFAI installation.
// Never loads the game assemblies into the running desktop runtime: reflection there
// resolves framework types from the desktop .NET Framework instead of the game's Mono
// mscorlib/System.Core/System.Data copies and produces a polluted enum catalog.
// The catalog is derived from locally installed game/Unity assemblies: it must stay
// outside the repository and is never committed, bundled into Studio, or shipped in a
// release. The output JSON path is always explicit; nothing defaults to docs/.
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Length != 2 && args.Length != 3)
{
    Console.Error.WriteLine("usage: HostEnumCatalog <ADOFAI Managed directory> <output.json outside repository> [game-label]");
    return 2;
}

string managedDir = Path.GetFullPath(args[0]);
string output = Path.GetFullPath(args[1]);
string? repoRoot = FindRepoRoot(Environment.CurrentDirectory) ?? FindRepoRoot(AppContext.BaseDirectory);
if (repoRoot != null && IsInside(repoRoot, output))
{
    Console.Error.WriteLine("refusing to write the host enum catalog inside the repository; " +
        "pass an explicit local path outside the repo, for example under a temporary directory: " + output);
    return 2;
}
if (!Directory.Exists(managedDir))
{
    Console.Error.WriteLine("ADOFAI Managed directory not found: " + managedDir);
    return 2;
}
string gameLabel = args.Length >= 3 ? args[2] : "ADOFAI r152 (Assembly-CSharp build 3e8c565)";
if (string.IsNullOrWhiteSpace(gameLabel))
{
    Console.Error.WriteLine("game-label must not be empty");
    return 2;
}
string[] files = Directory.GetFiles(managedDir, "*.dll")
    .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).ToArray();
var enums = new SortedDictionary<string, EnumInfo>(StringComparer.Ordinal);
var inputs = new List<InputInfo>();
int assembliesScanned = 0, assembliesWithEnums = 0, memberCount = 0;

foreach (string path in files)
{
    string fileName = Path.GetFileName(path);
    byte[] bytes = File.ReadAllBytes(path);
    string sha = Convert.ToHexString(SHA256.HashData(bytes));
    inputs.Add(new InputInfo(fileName, sha));
    try
    {
        using var pe = new PEReader(ImmutableArray.Create(bytes));
        if (!pe.HasMetadata) continue;
        MetadataReader reader = pe.GetMetadataReader();
        if (!reader.IsAssembly) continue;
        assembliesScanned++;
        string assemblyName = reader.GetString(reader.GetAssemblyDefinition().Name);
        bool contributed = false;
        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            if (!IsEnum(reader, type)) continue;
            string fullName = FullName(reader, handle);
            var members = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (FieldDefinitionHandle fieldHandle in type.GetFields())
            {
                FieldDefinition field = reader.GetFieldDefinition(fieldHandle);
                if ((field.Attributes & FieldAttributes.Literal) == 0) continue;
                if ((field.Attributes & FieldAttributes.HasDefault) == 0) continue;
                ConstantHandle constantHandle = field.GetDefaultValue();
                if (constantHandle.IsNil) continue;
                Constant constant = reader.GetConstant(constantHandle);
                string? value = ConstantText(reader.GetBlobReader(constant.Value), constant.TypeCode);
                if (value == null) continue;
                members[reader.GetString(field.Name)] = value;
                memberCount++;
            }
            string key = assemblyName + ":" + fullName;
            if (!enums.TryAdd(key, new EnumInfo(reader.GetString(type.Name), members)))
                throw new InvalidDataException($"duplicate enum key {key}");
            contributed = true;
        }
        if (contributed) assembliesWithEnums++;
    }
    catch (BadImageFormatException)
    {
        // Native DLLs in Managed are expected; they carry no CLR metadata.
    }
}

var document = new Catalog
{
    Format = "pev-host-enums-v1",
    Source = new SourceInfo
    {
        Game = gameLabel,
        Mode = "raw CLR metadata via System.Reflection.Metadata (no desktop reflection load)",
        Generator = "tools/HostEnumCatalog/Program.cs",
        AssembliesScanned = assembliesScanned,
        AssembliesWithEnums = assembliesWithEnums,
        EnumCount = enums.Count,
        MemberCount = memberCount,
    },
    Inputs = inputs,
    Enums = enums,
};
var options = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    WriteIndented = false,
    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
};
string json = JsonSerializer.Serialize(document, options) + "\n";
File.WriteAllText(output, json, new UTF8Encoding(false));
Console.WriteLine($"assembliesScanned={assembliesScanned} assembliesWithEnums={assembliesWithEnums} " +
    $"enums={enums.Count} members={memberCount} bytes={new FileInfo(output).Length}");
return 0;

static string? FindRepoRoot(string start)
{
    DirectoryInfo? current;
    try
    {
        current = new DirectoryInfo(Path.GetFullPath(start));
    }
    catch
    {
        return null;
    }
    if (!current.Exists) current = current.Parent;
    for (; current != null; current = current.Parent)
    {
        if (Directory.Exists(Path.Combine(current.FullName, ".git")) ||
            File.Exists(Path.Combine(current.FullName, ".git")) ||
            File.Exists(Path.Combine(current.FullName, "tools", "HostEnumCatalog", "Program.cs")))
            return current.FullName;
    }
    return null;
}

static bool IsInside(string root, string path)
{
    StringComparison comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    string candidate = Path.GetFullPath(path);
    return candidate.Equals(fullRoot, comparison) ||
        candidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
}

static bool IsEnum(MetadataReader reader, TypeDefinition type)
{
    EntityHandle baseType = type.BaseType;
    if (baseType.IsNil) return false;
    if (baseType.Kind == HandleKind.TypeReference)
    {
        TypeReference reference = reader.GetTypeReference((TypeReferenceHandle)baseType);
        return reader.GetString(reference.Namespace) == "System" && reader.GetString(reference.Name) == "Enum";
    }
    if (baseType.Kind == HandleKind.TypeDefinition)
    {
        TypeDefinition definition = reader.GetTypeDefinition((TypeDefinitionHandle)baseType);
        return reader.GetString(definition.Namespace) == "System" && reader.GetString(definition.Name) == "Enum";
    }
    return false;
}

static string FullName(MetadataReader reader, TypeDefinitionHandle handle)
{
    TypeDefinition type = reader.GetTypeDefinition(handle);
    string name = reader.GetString(type.Name);
    TypeDefinitionHandle declaring = type.GetDeclaringType();
    if (!declaring.IsNil) return FullName(reader, declaring) + "+" + name;
    string ns = reader.GetString(type.Namespace);
    return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
}

static string? ConstantText(BlobReader blob, ConstantTypeCode code)
{
    object? value = code switch
    {
        ConstantTypeCode.Boolean => blob.ReadBoolean(),
        ConstantTypeCode.Char => blob.ReadChar(),
        ConstantTypeCode.SByte => blob.ReadSByte(),
        ConstantTypeCode.Byte => blob.ReadByte(),
        ConstantTypeCode.Int16 => blob.ReadInt16(),
        ConstantTypeCode.UInt16 => blob.ReadUInt16(),
        ConstantTypeCode.Int32 => blob.ReadInt32(),
        ConstantTypeCode.UInt32 => blob.ReadUInt32(),
        ConstantTypeCode.Int64 => blob.ReadInt64(),
        ConstantTypeCode.UInt64 => blob.ReadUInt64(),
        _ => null,
    };
    return value switch
    {
        null => null,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}

sealed class Catalog
{
    public string Format { get; set; } = "";
    public SourceInfo Source { get; set; } = new();
    public List<InputInfo> Inputs { get; set; } = new();
    public SortedDictionary<string, EnumInfo> Enums { get; set; } = new();
}

sealed class SourceInfo
{
    public string Game { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Generator { get; set; } = "";
    public int AssembliesScanned { get; set; }
    public int AssembliesWithEnums { get; set; }
    public int EnumCount { get; set; }
    public int MemberCount { get; set; }
}

sealed class InputInfo(string file, string sha256)
{
    public string File { get; set; } = file;
    public string Sha256 { get; set; } = sha256;
}

sealed class EnumInfo(string name, SortedDictionary<string, string> members)
{
    public string Name { get; set; } = name;
    public SortedDictionary<string, string> Members { get; set; } = members;
}
