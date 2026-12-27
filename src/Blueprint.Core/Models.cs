namespace Blueprint.Core;

public enum TypeKind { Class, Struct, Interface, Enum, Delegate, Record }

public enum MemberKind { Field, Property, Event, EnumValue }

/// <summary>A type as it appears in a signature.</summary>
/// <param name="Display">Readable C#-like name.</param>
/// <param name="Key">Stable name used to match references (generic parameters are !0 / !!0).</param>
public sealed record TypeSig(string Display, string Key, bool IsValueType, bool IsGenericParameter = false)
{
    public IReadOnlyList<TypeSig> Arguments { get; init; } = [];
    public override string ToString() => Display;
}

public sealed record Variable(string Name, TypeSig Type, int Index);

/// <summary>A call, constructor call or delegate creation found in a method body.</summary>
public sealed record CallSite(int Offset, string TargetKey, string TargetDisplay, string Kind)
{
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public string? SourceLocation { get; init; }
}

public sealed class TypeModel
{
    public required string AssemblyName { get; init; }
    public required string Namespace { get; init; }
    public required string Name { get; init; }
    /// <summary>Namespace.Outer+Inner, with the `n arity suffix.</summary>
    public required string FullName { get; init; }
    public required TypeKind Kind { get; init; }
    public required string Access { get; init; }
    public string? BaseType { get; init; }
    public List<string> Interfaces { get; } = [];
    public bool IsStatic { get; init; }
    public bool IsAbstract { get; init; }
    public bool IsCompilerGenerated { get; init; }
    public bool IsExplicitLayout { get; init; }
    public bool IsSequentialLayout { get; init; }
    public int Pack { get; init; }
    public int DeclaredSize { get; init; }
    public TypeSig? EnumUnderlying { get; set; }
    public List<MemberModel> Members { get; } = [];
    public List<MethodModel> Methods { get; } = [];

    public override string ToString() => $"{Kind} {FullName}";
}

public sealed class MemberModel
{
    public required TypeModel Owner { get; init; }
    public required string Name { get; init; }
    public required MemberKind Kind { get; init; }
    public required string Access { get; init; }
    public TypeSig? Type { get; init; }
    public bool IsStatic { get; init; }
    public bool IsLiteral { get; init; }
    public string? ConstantValue { get; init; }
    public int? ExplicitOffset { get; init; }
}

public sealed class MethodModel
{
    public required TypeModel Owner { get; init; }
    public required string Name { get; init; }
    /// <summary>Type::Name`arity(param keys)</summary>
    public required string Key { get; init; }
    public required string Access { get; init; }
    public required TypeSig ReturnType { get; init; }
    public bool IsStatic { get; init; }
    public bool IsVirtual { get; init; }
    public bool IsAbstract { get; init; }
    public bool IsNewSlot { get; init; }
    public bool IsCompilerGenerated { get; init; }
    public List<Variable> Parameters { get; } = [];
    public List<Variable> Locals { get; } = [];
    public List<CallSite> Calls { get; } = [];
    public List<string> Il { get; } = [];
    public int MaxStack { get; set; }
    public int IlSize { get; set; }
    public bool HasSymbols { get; set; }
    /// <summary>Set when the body could not be fully decoded.</summary>
    public string? Warning { get; set; }

    public string ShortSignature =>
        $"{Name}({string.Join(", ", Parameters.Select(p => p.Type.Display))})";

    public string Signature =>
        $"{Access}{(IsStatic ? " static" : "")}{(IsAbstract ? " abstract" : IsVirtual ? " virtual" : "")} " +
        $"{ReturnType} {Owner.Name}.{Name}({string.Join(", ", Parameters.Select(p => $"{p.Type} {p.Name}"))})";

    public override string ToString() => Signature;
}

public sealed class AssemblyModel
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public List<TypeModel> Types { get; } = [];
}
