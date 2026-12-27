namespace Blueprint.Core;

public enum Region { Header, MethodTable, Field, Padding, Static, Argument, Local, Control, EvalStack }

/// <param name="Offset">Byte offset inside its section, or null where the JIT decides placement.</param>
public sealed record Segment(string Label, string TypeName, int? Offset, int Size, Region Region,
    bool Estimated = false);

public sealed record MemorySection(string Title, List<Segment> Segments)
{
    public int TotalBytes => Segments.Sum(s => s.Size);
}

public sealed record MemoryMap(string Title, List<MemorySection> Sections, string Note);

/// <summary>
/// Estimated x64 memory maps. The CLR may reorder auto-layout fields and the JIT may keep
/// arguments and locals in registers or remove them, so these are blueprints, not measurements.
/// </summary>
public sealed class MemoryLayout
{
    private const int Pointer = 8;
    private readonly Dictionary<string, TypeModel> _types = new(StringComparer.Ordinal);

    public MemoryLayout(IReadOnlyList<TypeModel> types)
    {
        foreach (var type in types) _types.TryAdd(type.FullName, type);
    }

    private sealed record FieldInfo(string Name, TypeSig Type, int? ExplicitOffset);

    private (int Size, int Align, bool Estimated) Measure(TypeSig type, int depth = 0)
    {
        switch (type.Key)
        {
            case "bool" or "byte" or "sbyte": return (1, 1, false);
            case "char" or "short" or "ushort": return (2, 2, false);
            case "int" or "uint" or "float": return (4, 4, false);
            case "long" or "ulong" or "double" or "nint" or "nuint": return (8, 8, false);
            case "System.DateTime" or "System.TimeSpan": return (8, 8, false);
            case "System.Guid": return (16, 4, false);
            case "System.Decimal": return (16, 8, false);
            case "System.DateTimeOffset": return (16, 8, false);
            case "System.Threading.CancellationToken": return (8, 8, false);
        }
        if (type.IsGenericParameter) return (Pointer, Pointer, true);
        if (!type.IsValueType) return (Pointer, Pointer, false);
        if (type.Key.StartsWith("System.Nullable`1<", StringComparison.Ordinal) && type.Arguments.Count == 1)
        {
            var inner = Measure(type.Arguments[0], depth + 1);
            return (inner.Align + inner.Size, inner.Align, inner.Estimated);
        }
        if (type.Key.EndsWith('*') || type.Key == "fnptr") return (Pointer, Pointer, false);

        if (depth < 8 && _types.TryGetValue(type.Key, out var model))
        {
            if (model.Kind == TypeKind.Enum && model.EnumUnderlying is { } underlying)
                return Measure(underlying, depth + 1);
            var (segments, size, align) = Arrange(model, InstanceFields(model), 0, depth + 1);
            return (size, align, segments.Any(s => s.Estimated));
        }
        return (Pointer, Pointer, true); // A struct or enum from an assembly that is not loaded.
    }

    private static List<FieldInfo> InstanceFields(TypeModel type) =>
        [.. type.Members.Where(m => m.Kind == MemberKind.Field && !m.IsStatic && m.Type is not null)
            .Select(m => new FieldInfo(m.Name, m.Type!, m.ExplicitOffset))];

    private static int AlignUp(int value, int align) => (value + align - 1) / align * align;

    private (List<Segment> Segments, int Size, int Align) Arrange(TypeModel type, List<FieldInfo> fields,
        int start, int depth)
    {
        var measured = fields.Select(f => (Field: f, Layout: Measure(f.Type, depth))).ToList();
        // Auto layout (classes): references first, then by size. Structs default to declared order.
        if (!type.IsSequentialLayout && !type.IsExplicitLayout)
            measured = [.. measured.OrderBy(m => m.Field.Type.IsValueType).ThenByDescending(m => m.Layout.Size)];

        var segments = new List<Segment>();
        var cursor = start;
        var maxAlign = 1;
        var end = start;
        foreach (var (field, layout) in measured)
        {
            var align = type.Pack > 0 ? Math.Min(layout.Align, type.Pack) : layout.Align;
            maxAlign = Math.Max(maxAlign, align);
            var offset = type.IsExplicitLayout && field.ExplicitOffset is { } fixedOffset
                ? start + fixedOffset
                : AlignUp(cursor, align);
            if (offset > end)
                segments.Add(new Segment("padding", "", end, offset - end, Region.Padding));
            segments.Add(new Segment(field.Name, field.Type.Display, offset, layout.Size, Region.Field,
                layout.Estimated));
            cursor = offset + layout.Size;
            end = Math.Max(end, cursor);
        }

        var size = Math.Max(AlignUp(end - start, maxAlign), type.DeclaredSize);
        if (size == 0) size = 1; // An empty struct still occupies one byte.
        if (start + size > end && fields.Count > 0)
            segments.Add(new Segment("padding", "", end, start + size - end, Region.Padding));
        return (segments, size, maxAlign);
    }

    public MemoryMap ForType(TypeModel type)
    {
        var sections = new List<MemorySection>();
        var statics = type.Members.Where(m => m.Kind == MemberKind.Field && m.IsStatic && !m.IsLiteral
                                              && m.Type is not null).ToList();

        if (type.Kind == TypeKind.Enum)
        {
            var (size, _, _) = Measure(type.EnumUnderlying ?? new TypeSig("int", "int", true));
            sections.Add(new MemorySection("Value",
                [new Segment("value__", type.EnumUnderlying?.Display ?? "int", 0, size, Region.Field)]));
        }
        else if (type.Kind == TypeKind.Struct)
        {
            var (segments, _, _) = Arrange(type, InstanceFields(type), 0, 0);
            if (segments.Count == 0)
                segments.Add(new Segment("(empty)", "", 0, Math.Max(1, type.DeclaredSize), Region.Padding));
            sections.Add(new MemorySection("Value (inline: on the stack or inside its container)", segments));
        }
        else if (type.Kind != TypeKind.Interface && !type.IsStatic)
        {
            var segments = new List<Segment>
            {
                new("object header", "sync block", -Pointer, Pointer, Region.Header),
                new("method table", "type pointer", 0, Pointer, Region.MethodTable)
            };
            // Base class fields come first.
            var chain = new List<TypeModel>();
            for (var t = type; t is not null && !chain.Contains(t);
                 t = t.BaseType is { } b ? _types.GetValueOrDefault(b.Split('<')[0]) : null)
                chain.Insert(0, t);

            var cursor = Pointer;
            foreach (var level in chain)
            {
                var fields = InstanceFields(level);
                if (fields.Count == 0) continue;
                var (arranged, _, _) = Arrange(level, fields, cursor, 0);
                segments.AddRange(level == type
                    ? arranged
                    : arranged.Select(s => s.Region == Region.Field ? s with { Label = $"{level.Name}.{s.Label}" } : s));
                cursor = arranged.Max(s => s.Offset!.Value + s.Size);
            }
            var aligned = Math.Max(AlignUp(cursor, Pointer), 2 * Pointer); // Minimum object is 24 bytes.
            if (aligned > cursor)
                segments.Add(new Segment("padding", "", cursor, aligned - cursor, Region.Padding));
            sections.Add(new MemorySection("Heap object (offsets from the object reference)", segments));
        }

        if (statics.Count > 0)
            sections.Add(new MemorySection("Static storage (one per type, order not fixed)",
                [.. statics.Select(f =>
                {
                    var (size, _, estimated) = Measure(f.Type!);
                    return new Segment(f.Name, f.Type!.Display, null, size, Region.Static, estimated);
                })]));

        var baseName = type.BaseType;
        var external = baseName is not null && type.Kind is TypeKind.Class or TypeKind.Record
                       && baseName != "System.Object" && !_types.ContainsKey(baseName.Split('<')[0]);
        var note = "Estimated x64 layout. The CLR may reorder auto-layout fields."
                   + (external ? $" Fields inherited from {baseName} are not included (assembly not loaded)." : "");
        return new MemoryMap(type.FullName, sections, note);
    }

    public MemoryMap ForMethod(MethodModel method)
    {
        Segment Slot(string label, TypeSig type, Region region)
        {
            var (size, _, estimated) = Measure(type);
            return new Segment(label, type.Display, null, AlignUp(size, Pointer), region, estimated);
        }

        var arguments = new List<Segment>();
        if (!method.IsStatic)
            arguments.Add(new Segment("this", method.Owner.Name + (method.Owner.Kind == TypeKind.Struct ? "&" : ""),
                null, Pointer, Region.Argument));
        arguments.AddRange(method.Parameters.Select(p => Slot(p.Name, p.Type, Region.Argument)));

        var sections = new List<MemorySection>();
        if (arguments.Count > 0) sections.Add(new MemorySection("Arguments (registers, then stack)", arguments));
        sections.Add(new MemorySection("Frame",
            [new Segment("return address", "", null, Pointer, Region.Control),
             new Segment("saved frame pointer", "", null, Pointer, Region.Control)]));
        if (method.Locals.Count > 0)
            sections.Add(new MemorySection("Locals",
                [.. method.Locals.Select(l => Slot(l.Name, l.Type, Region.Local))]));
        if (method.MaxStack > 0)
            sections.Add(new MemorySection("IL evaluation stack (logical, mostly registers)",
                [new Segment($"maxstack {method.MaxStack}", "", null, method.MaxStack * Pointer,
                    Region.EvalStack, true)]));

        return new MemoryMap(method.Signature, sections,
            "Logical x64 stack frame. The real frame depends on the JIT: values can live in registers " +
            "or be removed entirely.");
    }
}
