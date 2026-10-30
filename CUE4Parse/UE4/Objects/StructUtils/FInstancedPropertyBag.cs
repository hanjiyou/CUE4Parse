using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Assets.Objects.Unversioned;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Exceptions;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;

namespace CUE4Parse.UE4.Objects.StructUtils;

[JsonConverter(typeof(EnumConverter<EPropertyBagPropertyType>))]
public enum EPropertyBagPropertyType : byte
{
    None,
    Bool,
    Byte,
    Int32,
    Int64,
    Float,
    Double,
    Name,
    String,
    Text,
    Enum,
    Struct,
    Object,
    SoftObject,
    Class,
    SoftClass,
    UInt32,	// Type not fully supported at UI, will work with restrictions to type editing
    UInt64, // Type not fully supported at UI, will work with restrictions to type editing

    Count
};

[JsonConverter(typeof(EnumConverter<EPropertyBagContainerType>))]
public enum EPropertyBagContainerType : byte
{
    None,
    Array,
    Count
};

public class FInstancedPropertyBag : IUStruct
{
    public FPropertyBagPropertyDesc[] PropertyDescs = [];
    public int SerialSize;
    public FStructFallback? Values;
    public bool ValuesDecoded;
    public int[] ZeroValuePropertyIndices = [];
    public string[] ZeroValuePaths = [];

    public FInstancedPropertyBag(FAssetArchive Ar)
    {
        if (this is FInstancedOverridablePropertyBag
            && FOverridablePropertyBagCustomVersion.Get(Ar) < FOverridablePropertyBagCustomVersion.Type.FixSerializer)
        {
            return;
        }

        var Version = EVersion.LatestVersion;
        if (FPropertyBagCustomVersion.Get(Ar) < FPropertyBagCustomVersion.Type.ContainerTypes)
        {
            Version = Ar.Read<EVersion>();
        }

        var bHasData = Ar.ReadBoolean();
        if (!bHasData)
            return;

        PropertyDescs = Ar.ReadArray(() => new FPropertyBagPropertyDesc(Ar));

        if (Version >= EVersion.SerializeStructSize)
            SerialSize = Ar.Read<int>();

        if (Version < EVersion.SerializeStructSize)
            throw new ParserException(Ar, "Property bag values without a serialized size are unsupported");

        Values = ReadValues(Ar, PropertyDescs, SerialSize, out ZeroValuePropertyIndices, out ZeroValuePaths);
        ValuesDecoded = true;
    }

    // The bag's serialized descriptors are its schema. Older generated UObject
    // memory classes can have different register orders, types and defaults.
    // Never insert this dynamic schema into the package's shared mappings.
    public static FStructFallback ReadValues(FAssetArchive Ar, IReadOnlyList<FPropertyBagPropertyDesc> descriptors, int serialSize)
        => ReadValues(Ar, descriptors, serialSize, out _);

    public static FStructFallback ReadValues(FAssetArchive Ar, IReadOnlyList<FPropertyBagPropertyDesc> descriptors, int serialSize,
        out int[] zeroValuePropertyIndices)
        => ReadValues(Ar, descriptors, serialSize, out zeroValuePropertyIndices, out _);

    public static FStructFallback ReadValues(FAssetArchive Ar, IReadOnlyList<FPropertyBagPropertyDesc> descriptors, int serialSize,
        out int[] zeroValuePropertyIndices, out string[] zeroValuePaths)
    {
        zeroValuePropertyIndices = [];
        zeroValuePaths = [];
        if (serialSize < 0 || serialSize > Ar.Length - Ar.Position)
            throw new ParserException(Ar, $"Invalid property bag SerialSize {serialSize}");

        var mappings = new PropertyInfo[descriptors.Count];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < descriptors.Count; index++)
        {
            var descriptor = descriptors[index];
            if (descriptor.Name.IsNone || !names.Add(descriptor.Name.Text))
                throw new ParserException(Ar, $"Empty or duplicated property bag name at {index}");
            mappings[index] = new PropertyInfo(0, descriptor.Name.Text, PropertyTypeFromDescriptor(Ar, descriptor));
        }

        // A bounded archive prevents a bad schema from consuming the following
        // RigVM memory domain. Package names and object references retain their
        // original package context.
        using var payload = new FAssetArchive(new FByteArchive(Ar.Name, Ar.ReadBytes(serialSize), Ar.Versions), Ar.Owner);
        var properties = new List<FPropertyTag>();
        var zeroIndices = new List<int>();
        if (payload.HasUnversionedProperties)
        {
            var header = new FUnversionedHeader(payload);
            if (header.HasValues)
            {
                using var iterator = new FIterator(header);
                do
                {
                    var (index, isNonZero) = iterator.Current;
                    if (index < 0 || index >= mappings.Length)
                        throw new ParserException(payload, $"Unknown property bag register {index}");
                    var tag = new FPropertyTag(payload, mappings[index], isNonZero ? ReadType.NORMAL : ReadType.ZERO);
                    if (tag.Tag == null)
                        throw new ParserException(payload, $"Undecoded property bag register {index}");
                    properties.Add(tag);
                    if (!isNonZero) zeroIndices.Add(index);
                } while (iterator.MoveNext());
            }
        }
        else
        {
            Assets.Exports.UObject.DeserializePropertiesTagged(properties, payload, true);
        }

        if (payload.Position != serialSize)
            throw new ParserException(payload, $"Property bag value size mismatch: consumed {payload.Position}/{serialSize}");
        if (properties.Count != mappings.Length
            || properties.Select(p => p.Name.Text).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mappings.Length
            || properties.Any(p => p.Tag == null || !names.Contains(p.Name.Text)))
            throw new ParserException(payload, "Property bag values do not cover every descriptor exactly once");

        zeroValuePropertyIndices = zeroIndices.ToArray();
        if (payload.HasUnversionedProperties)
        {
            var paths = new List<string>();
            foreach (var property in properties)
            {
                var path = "/" + PointerSegment(property.Name.Text);
                if (property.Size == 0) paths.Add(path);
                else CollectNestedZeroPaths(property.Tag, path, paths);
            }
            zeroValuePaths = paths.ToArray();
        }
        return new FStructFallback(properties);
    }

    private static string PointerSegment(string name) => name.Replace("~", "~0").Replace("/", "~1");

    private static void CollectNestedZeroPaths(FPropertyTagType? value, string path, List<string> paths)
    {
        if (value is StructProperty { Value.StructType: FStructFallback structure })
        {
            foreach (var property in structure.Properties)
            {
                var childPath = path + "/" + PointerSegment(property.Name.Text);
                // In an unversioned stream NORMAL always consumes value bytes.
                // ZERO is the only successful zero-byte FPropertyTag read.
                if (property.Size == 0) paths.Add(childPath);
                else CollectNestedZeroPaths(property.Tag, childPath, paths);
            }
        }
        else if (value is ArrayProperty { Value: { } array })
        {
            for (var index = 0; index < array.Properties.Count; index++)
                CollectNestedZeroPaths(array.Properties[index], path + "/" + index, paths);
        }
    }

    private static PropertyType PropertyTypeFromDescriptor(FAssetArchive Ar, FPropertyBagPropertyDesc descriptor)
    {
        if (descriptor.KeyType != EPropertyBagPropertyType.None)
            throw new ParserException(Ar, $"Unsupported property bag key type {descriptor.KeyType}");
        var type = descriptor.ValueType switch
        {
            EPropertyBagPropertyType.Bool => new PropertyType("BoolProperty", b: false),
            EPropertyBagPropertyType.Byte => new PropertyType("ByteProperty"),
            EPropertyBagPropertyType.Int32 => new PropertyType("IntProperty"),
            EPropertyBagPropertyType.Int64 => new PropertyType("Int64Property"),
            EPropertyBagPropertyType.UInt32 => new PropertyType("UInt32Property"),
            EPropertyBagPropertyType.UInt64 => new PropertyType("UInt64Property"),
            EPropertyBagPropertyType.Float => new PropertyType("FloatProperty"),
            EPropertyBagPropertyType.Double => new PropertyType("DoubleProperty"),
            EPropertyBagPropertyType.Name => new PropertyType("NameProperty"),
            EPropertyBagPropertyType.String => new PropertyType("StrProperty"),
            EPropertyBagPropertyType.Text => new PropertyType("TextProperty"),
            EPropertyBagPropertyType.Enum => new PropertyType("EnumProperty", enumName: RequiredTypeName(Ar, descriptor)),
            EPropertyBagPropertyType.Struct => new PropertyType("StructProperty", structType: RequiredTypeName(Ar, descriptor)),
            EPropertyBagPropertyType.Object => new PropertyType("ObjectProperty"),
            EPropertyBagPropertyType.SoftObject => new PropertyType("SoftObjectProperty"),
            EPropertyBagPropertyType.Class => new PropertyType("ClassProperty"),
            EPropertyBagPropertyType.SoftClass => new PropertyType("SoftClassProperty"),
            _ => throw new ParserException(Ar, $"Unsupported property bag value type {descriptor.ValueType}")
        };
        var containers = descriptor.ContainerTypes.Types ?? [];
        // Before ContainerTypes the single ContainerType was used instead.
        if (containers.Length == 0 && descriptor.ContainerType != EPropertyBagContainerType.None)
            containers = [descriptor.ContainerType];
        for (var index = containers.Length - 1; index >= 0; index--)
        {
            if (containers[index] != EPropertyBagContainerType.Array)
                throw new ParserException(Ar, $"Unsupported property bag container {containers[index]}");
            type = new PropertyType("ArrayProperty", innerType: type);
        }
        return type;
    }

    private static string RequiredTypeName(FAssetArchive Ar, FPropertyBagPropertyDesc descriptor)
    {
        var name = descriptor.ValueTypeObject?.ResolvedObject?.Name.Text;
        if (string.IsNullOrEmpty(name) || name == "None")
            throw new ParserException(Ar, $"Unresolved property bag type for {descriptor.Name.Text}");
        return name;
    }

    public enum EVersion : byte
    {
        InitialVersion = 0,
        SerializeStructSize,
        // -----<new versions can be added above this line>-----
        VersionPlusOne,
        LatestVersion = VersionPlusOne - 1
    };
}

public struct FPropertyBagPropertyDesc
{
    public FPackageIndex ValueTypeObject;
    public FGuid ID;
    public FName Name;
    public EPropertyBagPropertyType ValueType;
    public EPropertyBagContainerType ContainerType;
    public EPropertyFlags PropertyFlags;
    public FPropertyBagContainerTypes ContainerTypes;
    public FPropertyBagPropertyDescMetaData[]? MetaData;
    public FPackageIndex? MetaClass;
    public EPropertyBagPropertyType KeyType;
    public FPackageIndex? KeyTypeObject;

    public FPropertyBagPropertyDesc(FAssetArchive Ar)
    {
        ValueTypeObject = new FPackageIndex(Ar);
        ID = Ar.Read<FGuid>();
        Name = Ar.ReadFName();
        ValueType = Ar.Read<EPropertyBagPropertyType>();

        if (FPropertyBagCustomVersion.Get(Ar) < FPropertyBagCustomVersion.Type.ContainerTypes)
        {
            ContainerType = Ar.Read<EPropertyBagContainerType>();
            if (ContainerType != EPropertyBagContainerType.None)
                ContainerTypes = new FPropertyBagContainerTypes([ContainerType]);
        }
        else
        {
            ContainerTypes = new FPropertyBagContainerTypes(Ar);
        }

        var bHasMetaData = Ar.ReadBoolean();
        if (bHasMetaData)
        {
            MetaData = Ar.ReadArray(() => new FPropertyBagPropertyDescMetaData(Ar));
            if (FPropertyBagCustomVersion.Get(Ar) >= FPropertyBagCustomVersion.Type.MetaClass)
            {
                MetaClass = new FPackageIndex(Ar);
            }
        }

        if (FPropertyBagCustomVersion.Get(Ar) >= FPropertyBagCustomVersion.Type.PropertyFlags)
        {
            PropertyFlags = Ar.Read<EPropertyFlags>();
        }

        if (FPropertyBagCustomVersion.Get(Ar) >= FPropertyBagCustomVersion.Type.KeyTypes)
        {
            KeyType = Ar.Read<EPropertyBagPropertyType>();
            KeyTypeObject = new FPackageIndex(Ar);
        }
    }
}

public struct FPropertyBagPropertyDescMetaData(FAssetArchive Ar)
{
    public FName Key = Ar.ReadFName();
    public string Value = Ar.ReadFString();
}

public struct FPropertyBagContainerTypes
{
    public EPropertyBagContainerType[] Types;

    public FPropertyBagContainerTypes(EPropertyBagContainerType[] types)
    {
        Types = types;
    }

    public FPropertyBagContainerTypes(FAssetArchive Ar)
    {
        Types = Ar.ReadArray(Ar.Read<byte>(), Ar.Read<EPropertyBagContainerType>);
    }
}
