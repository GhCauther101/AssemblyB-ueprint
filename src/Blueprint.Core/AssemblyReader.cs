using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Blueprint.Core;

/// <summary>Reads a managed assembly from its metadata. The assembly is never loaded or executed.</summary>
public sealed class AssemblyReader
{
    private readonly SignatureProvider _signatures = new();
    private readonly PEReader _pe;
    private readonly MetadataReader _md;
    private readonly MetadataReader? _pdb;

    private AssemblyReader(PEReader pe, MetadataReader? pdb)
    {
        _pe = pe;
        _md = pe.GetMetadataReader();
        _pdb = pdb;
    }

    public static AssemblyModel Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
            throw new BadImageFormatException($"{Path.GetFileName(path)} is not a .NET assembly.");

        MetadataReaderProvider? symbols = null;
        try
        {
            symbols = OpenSymbols(pe, path);
            var reader = new AssemblyReader(pe, symbols?.GetMetadataReader());
            return reader.ReadAssembly(path);
        }
        finally
        {
            symbols?.Dispose();
        }
    }

    private static MetadataReaderProvider? OpenSymbols(PEReader pe, string path)
    {
        try
        {
            return pe.TryOpenAssociatedPortablePdb(path,
                p => File.Exists(p) ? File.OpenRead(p) : null, out var provider, out _)
                ? provider : null;
        }
        catch (Exception e) when (e is IOException or BadImageFormatException)
        {
            return null; // Symbols are optional.
        }
    }

    private AssemblyModel ReadAssembly(string path)
    {
        var name = _md.IsAssembly
            ? _md.GetString(_md.GetAssemblyDefinition().Name)
            : Path.GetFileNameWithoutExtension(path);
        var assembly = new AssemblyModel { Name = name, Path = path };
        foreach (var handle in _md.TypeDefinitions)
        {
            var definition = _md.GetTypeDefinition(handle);
            if (_md.GetString(definition.Name) == "<Module>") continue;
            assembly.Types.Add(ReadType(name, handle, definition));
        }
        return assembly;
    }

    private TypeModel ReadType(string assembly, TypeDefinitionHandle handle, TypeDefinition definition)
    {
        var generics = new GenericContext(GenericNames(definition.GetGenericParameters()), []);
        var full = Names.Of(_md, handle);
        var baseName = TypeName(definition.BaseType, generics);
        var attributes = definition.Attributes;
        var isInterface = (attributes & TypeAttributes.Interface) != 0;

        var kind = isInterface ? TypeKind.Interface
            : baseName == "System.Enum" ? TypeKind.Enum
            : baseName == "System.ValueType" && full != "System.Enum" ? TypeKind.Struct
            : baseName == "System.MulticastDelegate" ? TypeKind.Delegate
            : TypeKind.Class;

        // Records have no metadata flag; the compiler-emitted clone method is the usual marker.
        if (kind == TypeKind.Class &&
            definition.GetMethods().Any(m => _md.GetString(_md.GetMethodDefinition(m).Name) == "<Clone>$"))
            kind = TypeKind.Record;

        var outer = definition;
        while (!outer.GetDeclaringType().IsNil) outer = _md.GetTypeDefinition(outer.GetDeclaringType());

        var layout = definition.GetLayout();
        var isAbstract = (attributes & TypeAttributes.Abstract) != 0;
        var isSealed = (attributes & TypeAttributes.Sealed) != 0;
        var type = new TypeModel
        {
            AssemblyName = assembly,
            FullName = full,
            Name = Names.Short(full),
            Namespace = _md.GetString(outer.Namespace),
            Kind = kind,
            Access = (attributes & TypeAttributes.VisibilityMask) switch
            {
                TypeAttributes.Public or TypeAttributes.NestedPublic => "public",
                TypeAttributes.NestedPrivate => "private",
                TypeAttributes.NestedFamily => "protected",
                TypeAttributes.NestedFamORAssem => "protected internal",
                TypeAttributes.NestedFamANDAssem => "private protected",
                _ => "internal"
            },
            BaseType = baseName,
            IsStatic = isAbstract && isSealed,
            IsAbstract = isAbstract && !isSealed && !isInterface,
            IsCompilerGenerated = IsCompilerGenerated(definition.GetCustomAttributes()) || full.Contains('<'),
            IsExplicitLayout = (attributes & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout,
            IsSequentialLayout = (attributes & TypeAttributes.LayoutMask) == TypeAttributes.SequentialLayout,
            Pack = layout.IsDefault ? 0 : layout.PackingSize,
            DeclaredSize = layout.IsDefault ? 0 : layout.Size
        };

        foreach (var i in definition.GetInterfaceImplementations())
            if (TypeName(_md.GetInterfaceImplementation(i).Interface, generics) is { } interfaceName)
                type.Interfaces.Add(interfaceName);

        ReadFields(type, definition, generics);
        ReadProperties(type, definition, generics);
        ReadEvents(type, definition, generics);
        foreach (var m in definition.GetMethods())
            type.Methods.Add(ReadMethod(type, m, generics));
        return type;
    }

    private void ReadFields(TypeModel type, TypeDefinition definition, GenericContext generics)
    {
        foreach (var handle in definition.GetFields())
        {
            var field = _md.GetFieldDefinition(handle);
            var name = _md.GetString(field.Name);
            var signature = field.DecodeSignature(_signatures, generics);
            if (type.Kind == TypeKind.Enum && name == "value__")
            {
                type.EnumUnderlying = signature;
                continue;
            }
            var isLiteral = (field.Attributes & FieldAttributes.Literal) != 0;
            var offset = field.GetOffset();
            type.Members.Add(new MemberModel
            {
                Owner = type,
                Name = name,
                Kind = type.Kind == TypeKind.Enum ? MemberKind.EnumValue : MemberKind.Field,
                Access = Access((MethodAttributes)(field.Attributes & FieldAttributes.FieldAccessMask)),
                Type = signature,
                IsStatic = (field.Attributes & FieldAttributes.Static) != 0,
                IsLiteral = isLiteral,
                ConstantValue = isLiteral ? Constant(field.GetDefaultValue()) : null,
                ExplicitOffset = offset >= 0 ? offset : null
            });
        }
    }

    private void ReadProperties(TypeModel type, TypeDefinition definition, GenericContext generics)
    {
        foreach (var handle in definition.GetProperties())
        {
            var property = _md.GetPropertyDefinition(handle);
            var accessors = property.GetAccessors();
            var accessor = accessors.Getter.IsNil ? accessors.Setter : accessors.Getter;
            var attributes = accessor.IsNil ? 0 : _md.GetMethodDefinition(accessor).Attributes;
            type.Members.Add(new MemberModel
            {
                Owner = type,
                Name = _md.GetString(property.Name),
                Kind = MemberKind.Property,
                Access = Access(attributes),
                Type = property.DecodeSignature(_signatures, generics).ReturnType,
                IsStatic = (attributes & MethodAttributes.Static) != 0
            });
        }
    }

    private void ReadEvents(TypeModel type, TypeDefinition definition, GenericContext generics)
    {
        foreach (var handle in definition.GetEvents())
        {
            var ev = _md.GetEventDefinition(handle);
            var adder = ev.GetAccessors().Adder;
            var attributes = adder.IsNil ? 0 : _md.GetMethodDefinition(adder).Attributes;
            var typeName = TypeName(ev.Type, generics) ?? "?";
            type.Members.Add(new MemberModel
            {
                Owner = type,
                Name = _md.GetString(ev.Name),
                Kind = MemberKind.Event,
                Access = Access(attributes),
                Type = new TypeSig(Names.Short(typeName), typeName, false),
                IsStatic = (attributes & MethodAttributes.Static) != 0
            });
        }
    }

    private MethodModel ReadMethod(TypeModel type, MethodDefinitionHandle handle, GenericContext typeGenerics)
    {
        var definition = _md.GetMethodDefinition(handle);
        var generics = typeGenerics with { MethodParameters = GenericNames(definition.GetGenericParameters()) };
        var signature = definition.DecodeSignature(_signatures, generics);
        var name = _md.GetString(definition.Name);
        var attributes = definition.Attributes;

        var method = new MethodModel
        {
            Owner = type,
            Name = name,
            Key = MethodKey(type.FullName, name, signature),
            Access = Access(attributes),
            ReturnType = signature.ReturnType,
            IsStatic = (attributes & MethodAttributes.Static) != 0,
            IsVirtual = (attributes & MethodAttributes.Virtual) != 0,
            IsAbstract = (attributes & MethodAttributes.Abstract) != 0,
            IsNewSlot = (attributes & MethodAttributes.NewSlot) != 0,
            IsCompilerGenerated = IsCompilerGenerated(definition.GetCustomAttributes()) || name.Contains('<')
        };

        var parameterNames = new Dictionary<int, string>();
        foreach (var p in definition.GetParameters())
        {
            var parameter = _md.GetParameter(p);
            parameterNames[parameter.SequenceNumber] = _md.GetString(parameter.Name);
        }
        for (var i = 0; i < signature.ParameterTypes.Length; i++)
            method.Parameters.Add(new Variable(
                parameterNames.GetValueOrDefault(i + 1, $"arg{i}"), signature.ParameterTypes[i], i));

        try
        {
            if (definition.RelativeVirtualAddress != 0 &&
                (definition.ImplAttributes & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.IL)
                ReadBody(method, handle, definition, generics);
            AddStateMachineCall(method, definition);
        }
        catch (Exception e) when (e is BadImageFormatException or KeyNotFoundException or ArgumentException
                                      or InvalidCastException)
        {
            method.Warning = $"Body could not be decoded: {e.Message}";
        }
        return method;
    }

    private void ReadBody(MethodModel method, MethodDefinitionHandle handle, MethodDefinition definition,
        GenericContext generics)
    {
        var body = _pe.GetMethodBody(definition.RelativeVirtualAddress);
        method.MaxStack = body.MaxStack;
        var il = body.GetILReader();
        method.IlSize = il.Length;

        var localNames = new Dictionary<int, string>();
        var points = new List<(int Offset, string Location)>();
        if (_pdb is not null) ReadSymbols(method, handle, localNames, points);

        if (!body.LocalSignature.IsNil)
        {
            var locals = _md.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(_signatures, generics);
            for (var i = 0; i < locals.Length; i++)
                method.Locals.Add(new Variable(localNames.GetValueOrDefault(i, $"V_{i}"), locals[i], i));
        }

        var handlers = body.ExceptionRegions.SelectMany(r => r.FilterOffset >= 0
            ? new[] { r.HandlerOffset, r.FilterOffset }
            : [r.HandlerOffset]);

        IlAnalyzer.Analyze(method, IlAnalyzer.Decode(il), token => Resolve(token, generics), handlers,
            offset => points.LastOrDefault(p => p.Offset <= offset).Location);
    }

    private void ReadSymbols(MethodModel method, MethodDefinitionHandle handle,
        Dictionary<int, string> localNames, List<(int, string)> points)
    {
        try
        {
            foreach (var scopeHandle in _pdb!.GetLocalScopes(handle))
                foreach (var variableHandle in _pdb.GetLocalScope(scopeHandle).GetLocalVariables())
                {
                    var variable = _pdb.GetLocalVariable(variableHandle);
                    localNames.TryAdd(variable.Index, _pdb.GetString(variable.Name));
                }

            var debug = _pdb.GetMethodDebugInformation(handle);
            foreach (var point in debug.GetSequencePoints())
            {
                if (point.IsHidden || point.Document.IsNil) continue;
                var document = _pdb.GetString(_pdb.GetDocument(point.Document).Name);
                var file = document[(document.LastIndexOfAny(['/', '\\']) + 1)..];
                points.Add((point.Offset, $"{file}:{point.StartLine}"));
            }
            method.HasSymbols = true;
        }
        catch (BadImageFormatException)
        {
            // A stale or damaged PDB only costs us names and line numbers.
        }
    }

    /// <summary>async and iterator methods keep their real code in a generated MoveNext.</summary>
    private void AddStateMachineCall(MethodModel method, MethodDefinition definition)
    {
        foreach (var handle in definition.GetCustomAttributes())
        {
            var attribute = _md.GetCustomAttribute(handle);
            var name = AttributeName(attribute);
            if (name is null || !name.EndsWith("StateMachineAttribute", StringComparison.Ordinal)) continue;
            var blob = _md.GetBlobReader(attribute.Value);
            if (blob.ReadUInt16() != 1) continue;
            var stateMachine = blob.ReadSerializedString()?.Split(',')[0];
            if (stateMachine is null) continue;
            method.Calls.Add(new CallSite(0, $"{stateMachine}::MoveNext()",
                $"{Names.Short(stateMachine)}.MoveNext", "state machine"));
        }
    }

    private TokenInfo Resolve(int token, GenericContext generics)
    {
        if ((token >> 24) == 0x70)
        {
            var text = _md.GetUserString(MetadataTokens.UserStringHandle(token & 0xFFFFFF));
            text = text.Replace("\r", "\\r").Replace("\n", "\\n");
            return new TokenInfo($"\"{(text.Length > 40 ? text[..37] + "..." : text)}\"");
        }

        var handle = MetadataTokens.EntityHandle(token);
        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
            {
                var method = _md.GetMethodDefinition((MethodDefinitionHandle)handle);
                var owner = Names.Of(_md, method.GetDeclaringType());
                return MethodToken(owner, _md.GetString(method.Name),
                    method.DecodeSignature(_signatures, GenericContext.Empty));
            }
            case HandleKind.MemberReference:
            {
                var member = _md.GetMemberReference((MemberReferenceHandle)handle);
                var owner = ParentName(member.Parent);
                var name = _md.GetString(member.Name);
                return member.GetKind() == MemberReferenceKind.Method
                    ? MethodToken(owner, name, member.DecodeMethodSignature(_signatures, GenericContext.Empty))
                    : new TokenInfo(name);
            }
            case HandleKind.MethodSpecification:
                return Resolve(MetadataTokens.GetToken(
                    _md.GetMethodSpecification((MethodSpecificationHandle)handle).Method), generics);
            case HandleKind.FieldDefinition:
                return new TokenInfo(_md.GetString(_md.GetFieldDefinition((FieldDefinitionHandle)handle).Name));
            case HandleKind.TypeDefinition:
            case HandleKind.TypeReference:
            case HandleKind.TypeSpecification:
                return new TokenInfo(Names.Short(TypeName(handle, generics) ?? "?"));
            default:
                return new TokenInfo($"token 0x{token:x8}");
        }
    }

    private static TokenInfo MethodToken(string owner, string name, MethodSignature<TypeSig> signature)
    {
        var shortOwner = Names.Short(owner);
        var display = name is ".ctor" ? shortOwner : $"{shortOwner}.{name}";
        return new TokenInfo(display, MethodKey(owner, name, signature), signature.ParameterTypes.Length,
            signature.Header.IsInstance, signature.ReturnType.Key != "void");
    }

    private static string MethodKey(string owner, string name, MethodSignature<TypeSig> signature)
    {
        var arity = signature.GenericParameterCount > 0 ? $"`{signature.GenericParameterCount}" : "";
        return $"{owner}::{name}{arity}({string.Join(",", signature.ParameterTypes.Select(p => p.Key))})";
    }

    private string ParentName(EntityHandle parent)
    {
        var name = parent.Kind == HandleKind.MethodDefinition
            ? Names.Of(_md, _md.GetMethodDefinition((MethodDefinitionHandle)parent).GetDeclaringType())
            : TypeName(parent, GenericContext.Empty) ?? "?";
        var generic = name.IndexOf('<', StringComparison.Ordinal);
        // "List`1<int>" refers to List`1. Compiler names such as "<>c" do not follow a `n.
        return generic > 0 && name.LastIndexOf('`', generic) >= 0 && char.IsDigit(name[generic - 1])
            ? name[..generic] : name;
    }

    private string? TypeName(EntityHandle handle, GenericContext generics)
    {
        if (handle.IsNil) return null;
        return handle.Kind switch
        {
            HandleKind.TypeDefinition => Names.Of(_md, (TypeDefinitionHandle)handle),
            HandleKind.TypeReference => Names.Of(_md, (TypeReferenceHandle)handle),
            HandleKind.TypeSpecification => _md.GetTypeSpecification((TypeSpecificationHandle)handle)
                .DecodeSignature(_signatures, generics).Key,
            _ => null
        };
    }

    private ImmutableArray<string> GenericNames(GenericParameterHandleCollection handles) =>
        [.. handles.Select(h => _md.GetString(_md.GetGenericParameter(h).Name))];

    private string? AttributeName(CustomAttribute attribute)
    {
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MemberReference:
                return TypeName(_md.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
                    GenericContext.Empty);
            case HandleKind.MethodDefinition:
                return Names.Of(_md,
                    _md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType());
            default:
                return null;
        }
    }

    private bool IsCompilerGenerated(CustomAttributeHandleCollection attributes) =>
        attributes.Any(a => AttributeName(_md.GetCustomAttribute(a)) ==
                            "System.Runtime.CompilerServices.CompilerGeneratedAttribute");

    private string? Constant(ConstantHandle handle)
    {
        if (handle.IsNil) return null;
        var constant = _md.GetConstant(handle);
        var blob = _md.GetBlobReader(constant.Value);
        var value = blob.ReadConstant(constant.TypeCode);
        return value is string s ? $"\"{s}\"" : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "null";
    }

    private static string Access(MethodAttributes attributes) =>
        (attributes & MethodAttributes.MemberAccessMask) switch
        {
            MethodAttributes.Public => "public",
            MethodAttributes.Family => "protected",
            MethodAttributes.Assembly => "internal",
            MethodAttributes.FamORAssem => "protected internal",
            MethodAttributes.FamANDAssem => "private protected",
            _ => "private"
        };
}
