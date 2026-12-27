using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Blueprint.Core;

internal sealed record GenericContext(ImmutableArray<string> TypeParameters, ImmutableArray<string> MethodParameters)
{
    public static readonly GenericContext Empty = new([], []);
}

internal sealed class SignatureProvider : ISignatureTypeProvider<TypeSig, GenericContext>
{
    private const byte ElementTypeValueType = 0x11;

    public TypeSig GetPrimitiveType(PrimitiveTypeCode code)
    {
        var (display, isValue) = code switch
        {
            PrimitiveTypeCode.Boolean => ("bool", true),
            PrimitiveTypeCode.Byte => ("byte", true),
            PrimitiveTypeCode.SByte => ("sbyte", true),
            PrimitiveTypeCode.Char => ("char", true),
            PrimitiveTypeCode.Int16 => ("short", true),
            PrimitiveTypeCode.UInt16 => ("ushort", true),
            PrimitiveTypeCode.Int32 => ("int", true),
            PrimitiveTypeCode.UInt32 => ("uint", true),
            PrimitiveTypeCode.Int64 => ("long", true),
            PrimitiveTypeCode.UInt64 => ("ulong", true),
            PrimitiveTypeCode.Single => ("float", true),
            PrimitiveTypeCode.Double => ("double", true),
            PrimitiveTypeCode.IntPtr => ("nint", true),
            PrimitiveTypeCode.UIntPtr => ("nuint", true),
            PrimitiveTypeCode.String => ("string", false),
            PrimitiveTypeCode.Object => ("object", false),
            PrimitiveTypeCode.Void => ("void", true),
            _ => (code.ToString(), true)
        };
        return new TypeSig(display, display, isValue);
    }

    public TypeSig GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var full = Names.Of(reader, handle);
        return new TypeSig(Names.Short(full), full, rawTypeKind == ElementTypeValueType);
    }

    public TypeSig GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var full = Names.Of(reader, handle);
        return new TypeSig(Names.Short(full), full, rawTypeKind == ElementTypeValueType);
    }

    public TypeSig GetTypeFromSpecification(MetadataReader reader, GenericContext context,
        TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, context);

    public TypeSig GetGenericInstantiation(TypeSig genericType, ImmutableArray<TypeSig> typeArguments) =>
        new($"{genericType.Display}<{string.Join(", ", typeArguments.Select(a => a.Display))}>",
            $"{genericType.Key}<{string.Join(",", typeArguments.Select(a => a.Key))}>",
            genericType.IsValueType) { Arguments = typeArguments };

    public TypeSig GetGenericTypeParameter(GenericContext context, int index) =>
        new(index < context.TypeParameters.Length ? context.TypeParameters[index] : $"!{index}",
            $"!{index}", false, true);

    public TypeSig GetGenericMethodParameter(GenericContext context, int index) =>
        new(index < context.MethodParameters.Length ? context.MethodParameters[index] : $"!!{index}",
            $"!!{index}", false, true);

    public TypeSig GetSZArrayType(TypeSig element) => new($"{element.Display}[]", $"{element.Key}[]", false);

    public TypeSig GetArrayType(TypeSig element, ArrayShape shape)
    {
        var commas = new string(',', Math.Max(0, shape.Rank - 1));
        return new TypeSig($"{element.Display}[{commas}]", $"{element.Key}[{commas}]", false);
    }

    public TypeSig GetByReferenceType(TypeSig element) => new($"ref {element.Display}", $"{element.Key}&", false);
    public TypeSig GetPointerType(TypeSig element) => new($"{element.Display}*", $"{element.Key}*", true);
    public TypeSig GetPinnedType(TypeSig element) => element;
    public TypeSig GetModifiedType(TypeSig modifier, TypeSig unmodifiedType, bool isRequired) => unmodifiedType;

    public TypeSig GetFunctionPointerType(MethodSignature<TypeSig> signature) => new("fnptr", "fnptr", true);
}

internal static class Names
{
    public static string Of(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var name = reader.GetString(type.Name);
        var parent = type.GetDeclaringType();
        if (!parent.IsNil) return $"{Of(reader, parent)}+{name}";
        var ns = reader.GetString(type.Namespace);
        return ns.Length == 0 ? name : $"{ns}.{name}";
    }

    public static string Of(MetadataReader reader, TypeReferenceHandle handle)
    {
        var type = reader.GetTypeReference(handle);
        var name = reader.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return $"{Of(reader, (TypeReferenceHandle)type.ResolutionScope)}+{name}";
        var ns = reader.GetString(type.Namespace);
        return ns.Length == 0 ? name : $"{ns}.{name}";
    }

    /// <summary>"A.B.Outer+List`1" -> "List"</summary>
    public static string Short(string fullName)
    {
        var cut = fullName.LastIndexOfAny(['.', '+']);
        var name = cut >= 0 && cut < fullName.Length - 1 ? fullName[(cut + 1)..] : fullName;
        var tick = name.IndexOf('`');
        return tick > 0 ? name[..tick] : name;
    }
}
