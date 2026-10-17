using System.Security.Cryptography;

namespace CUE4Parse.MappingsProvider.Usmap;

public abstract class UsmapTypeMappingsProvider : AbstractTypeMappingsProvider
{
    public override TypeMappings? MappingsForGame { get; protected set; } = new();
    public string SourceSha256 { get; private set; } = string.Empty;
    public string? CompatibilityProfile { get; private set; }
    public IReadOnlyList<string> NormalizedTypes { get; private set; } = Array.Empty<string>();

    public override void Load(string path, StringComparer? comparer = null)
    {
        LoadMappings(File.ReadAllBytes(path), Path.GetFileName(path), comparer);
    }

    public override void Load(byte[] bytes, StringComparer? comparer = null)
    {
        LoadMappings(bytes, "An unnamed usmap", comparer);
    }

    private void LoadMappings(byte[] bytes, string name, StringComparer? comparer)
    {
        var usmap = new UsmapParser(bytes, name, comparer);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var normalized = usmap.Mappings is null ? Array.Empty<string>() :
            UsmapSchemaCompatibility.Apply(usmap.Mappings, hash);
        MappingsForGame = usmap.Mappings;
        SourceSha256 = hash;
        CompatibilityProfile = UsmapSchemaCompatibility.ProfileFor(hash);
        NormalizedTypes = normalized;
    }
}
