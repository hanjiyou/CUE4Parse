namespace CUE4Parse.MappingsProvider.Usmap;

/// <summary>Repairs a verified mapping dump without changing the source file.</summary>
public static class UsmapSchemaCompatibility
{
    // This dump repeats an immediate parent's declared fields in empty derived
    // structs/classes, while retaining the SuperType link. Do not infer this
    // correction for unrelated dumps or future builds just from matching names.
    public const string ArcRaiders200Sha256 = "C17D685DB8DFC09FCE3E54132D09A1D41051AC8B62E5EC2BAEFA7EFC3F5BB1FE";
    public const string ArcRaiders200Profile = "arc-raiders-2.00-inherited-fields-v1";

    public static string? ProfileFor(string sha256) =>
        string.Equals(sha256, ArcRaiders200Sha256, StringComparison.OrdinalIgnoreCase)
            ? ArcRaiders200Profile : null;

    public static IReadOnlyList<string> Apply(TypeMappings mappings, string sha256)
    {
        if (ProfileFor(sha256) is null) return Array.Empty<string>();

        // Collect before changing anything: several consecutive inheritance
        // levels can contain the same duplicated declaration.
        var duplicates = mappings.Types.Values
            .Where(s => IsDuplicatedDeclaration(s, mappings))
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .ToArray();
        foreach (var s in duplicates)
        {
            s.Properties.Clear();
            s.PropertyCount = 0;
        }
        return duplicates.Select(s => s.Name).ToArray();
    }

    private static bool IsDuplicatedDeclaration(Struct s, TypeMappings mappings)
    {
        if (s.SuperType is null || !mappings.Types.TryGetValue(s.SuperType, out var parent) ||
            ReferenceEquals(s, parent) || s.PropertyCount == 0 || s.Properties.Count == 0 ||
            s.PropertyCount != parent.PropertyCount || s.Properties.Count != parent.Properties.Count)
            return false;

        return s.Properties.All(pair => parent.Properties.TryGetValue(pair.Key, out var p) &&
            pair.Value.Index == p.Index && pair.Value.ArraySize == p.ArraySize &&
            pair.Value.Name == p.Name && SameType(pair.Value.MappingType, p.MappingType));
    }

    private static bool SameType(PropertyType? a, PropertyType? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return a.Type == b.Type && a.StructType == b.StructType && a.EnumName == b.EnumName &&
            a.IsEnumAsByte == b.IsEnumAsByte && a.Bool == b.Bool &&
            ReferenceEquals(a.Struct, b.Struct) && ReferenceEquals(a.Enum, b.Enum) &&
            SameType(a.InnerType, b.InnerType) && SameType(a.ValueType, b.ValueType);
    }
}
