using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

/// <summary>Reads the compiler's entry points without loading the assembly or its dependencies.</summary>
sealed record PluginInfo(string Path, string Name, string[] Generators, string[] Analyzers)
{
    public static PluginInfo? Inspect(string path)
    {
        var entries = EntryPoints(path, out var name);
        return entries is [] ? null : new(System.IO.Path.GetFullPath(path), name, Names(false), Names(true));

        string[] Names(bool analyzer) => [.. entries.Where(x => x.Analyzer == analyzer).Select(x => x.Name)];
    }

    internal readonly record struct EntryPoint(int Token, string Name, bool Analyzer);

    internal static EntryPoint[] EntryPoints(string path, out string name)
    {
        using var pe = new PEReader(File.OpenRead(path));
        if (!pe.HasMetadata)
        {
            name = "";
            return [];
        }

        var reader = pe.GetMetadataReader();
        name = reader.GetString(reader.GetAssemblyDefinition().Name);
        var types = new List<(TypeDefinitionHandle Handle, string Name, bool Analyzer)>();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            if ((type.Attributes & TypeAttributes.Abstract) != 0)
                continue;

            foreach (var attributeHandle in type.GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(attributeHandle);
                var analyzer = AttributeName(attribute) switch
                {
                    "Microsoft.CodeAnalysis.GeneratorAttribute" => false,
                    "Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzerAttribute" => true,
                    _ => (bool?)null,
                };
                if (analyzer.HasValue && SupportsCSharp(reader.GetBlobReader(attribute.Value)))
                    types.Add((handle, reader.GetString(type.Name), analyzer.Value));
            }
        }

        var duplicates = types.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Where(x => x.Count() > 1)
            .Select(x => x.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. types.Select(x => new EntryPoint(
            MetadataTokens.GetToken(x.Handle),
            duplicates.Contains(x.Name) ? FullName(x.Handle) : x.Name,
            x.Analyzer
        ))];

        string? AttributeName(CustomAttribute attribute)
        {
            if (attribute.Constructor.Kind != HandleKind.MemberReference ||
                reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is not { Kind: HandleKind.TypeReference } parent)
                return null;

            var type = reader.GetTypeReference((TypeReferenceHandle)parent);
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference ||
                !reader.StringComparer.Equals(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name, "Microsoft.CodeAnalysis"))
                return null;

            return $"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}";
        }

        string FullName(TypeDefinitionHandle handle)
        {
            var type = reader.GetTypeDefinition(handle);
            var declaring = type.GetDeclaringType();
            var simpleName = reader.GetString(type.Name);
            if (!declaring.IsNil)
                return $"{FullName(declaring)}+{simpleName}";
            return type.Namespace.IsNil ? simpleName : $"{reader.GetString(type.Namespace)}.{simpleName}";
        }

        // [Generator] defaults to C#. Both explicit constructors take a language followed by a string array.
        static bool SupportsCSharp(BlobReader blob)
        {
            if (blob.ReadUInt16() != 1)
                throw new BadImageFormatException("Invalid Roslyn attribute prolog.");
            if (blob.RemainingBytes == 2 || blob.ReadSerializedString() == "C#")
                return true;
            for (var remaining = blob.ReadInt32(); remaining > 0; remaining--)
                if (blob.ReadSerializedString() == "C#")
                    return true;
            return false;
        }
    }

    /// <summary>Content hash of the plugin and its resolved private references, in metadata order, independent of paths.</summary>
    public static string Fingerprint(string path, string[] references)
    {
        var files = new PluginFiles(path, references);
        var visited = new HashSet<string>();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(System.IO.Path.GetFullPath(path));
        return Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 8));

        void Append(string file)
        {
            if (!visited.Add(file))
                return;
            using var stream = File.OpenRead(file);
            hash.AppendData(SHA256.HashData(stream));
            stream.Position = 0;
            using var pe = new PEReader(stream);
            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.AssemblyReferences)
                if (files.Resolve(reader.GetString(reader.GetAssemblyReference(handle).Name)) is { } dependency)
                    Append(dependency);
        }
    }
}

/// <summary>Share Roslyn and the runtime with the host. Prefer each build's own dependencies to the project's analyzer paths.</summary>
sealed class PluginFiles(string path, string[] references)
{
    static readonly HashSet<string?> Host = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Select(Path.GetFileNameWithoutExtension)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    readonly string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
    readonly Lazy<ILookup<string?, string>> analyzers = new(() => references
        .Where(File.Exists)
        .Select(Path.GetFullPath)
        .ToLookup(x => AssemblyName.GetAssemblyName(x).Name, StringComparer.OrdinalIgnoreCase));

    public string? Resolve(string name)
    {
        if (Host.Contains(name) || name is "Microsoft.CodeAnalysis" or "Microsoft.CodeAnalysis.CSharp" or "Microsoft.CodeAnalysis.VisualBasic")
            return null;

        var adjacent = Path.Combine(directory, $"{name}.dll");
        if (File.Exists(adjacent))
            return adjacent;
        return analyzers.Value[name].Distinct().ToArray() switch
        {
            [] => null,
            [var file] => file,
            _ => throw new ArgumentException($"Multiple dependencies named {name}. Place the intended DLL beside {path}."),
        };
    }
}
