namespace Blueprint.Core;

public enum GroupBy { None, Assembly, Namespace, DeclaringType, Kind, Access, Modifier, ResultType }

public enum BlockCategory { Class, Method, Member, Enum }

/// <summary>One square block on a board.</summary>
public sealed record Block(string Title, string Subtitle, string Detail, BlockCategory Category, object Source,
    IReadOnlyDictionary<GroupBy, string> Keys, bool IsCompilerGenerated)
{
    public bool Matches(string filter) =>
        filter.Length == 0 ||
        Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        Subtitle.Contains(filter, StringComparison.OrdinalIgnoreCase);
}

public sealed record BlockGroup(string Name, List<Block> Blocks, List<BlockGroup> Children)
{
    public int Count => Children.Count > 0 ? Children.Sum(c => c.Count) : Blocks.Count;
}

public static class Grouping
{
    public static List<BlockGroup> Group(IEnumerable<Block> blocks, GroupBy first, GroupBy then)
    {
        if (first == GroupBy.None) (first, then) = (then, GroupBy.None);
        if (first == GroupBy.None) return [new BlockGroup("All", [.. blocks], [])];

        return [.. blocks.GroupBy(b => b.Keys.GetValueOrDefault(first, "(n/a)"))
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => then == GroupBy.None || then == first
                ? new BlockGroup(g.Key, [.. g], [])
                : new BlockGroup(g.Key, [], Group(g, then, GroupBy.None)))];
    }

    private static Dictionary<GroupBy, string> Keys(TypeModel type, string kind, string access, string modifier,
        string result) => new()
    {
        [GroupBy.Assembly] = type.AssemblyName,
        [GroupBy.Namespace] = type.Namespace.Length == 0 ? "(global)" : type.Namespace,
        [GroupBy.DeclaringType] = type.Name,
        [GroupBy.Kind] = kind,
        [GroupBy.Access] = access,
        [GroupBy.Modifier] = modifier,
        [GroupBy.ResultType] = result
    };

    private static string Modifier(TypeModel t) =>
        t.IsStatic ? "static" : t.IsAbstract ? "abstract" : "instance";

    public static Block For(TypeModel t) => new(
        t.Name, t.Namespace,
        t.Kind == TypeKind.Enum
            ? $"enum · {t.Members.Count} values"
            : $"{t.Kind.ToString().ToLowerInvariant()} · {t.Methods.Count} methods · {t.Members.Count} members",
        t.Kind == TypeKind.Enum ? BlockCategory.Enum : BlockCategory.Class, t,
        Keys(t, t.Kind.ToString(), t.Access, Modifier(t), t.BaseType ?? "(none)"),
        t.IsCompilerGenerated);

    public static Block For(MethodModel m) => new(
        m.Name, m.Owner.Name, $"{m.ReturnType} ({m.Parameters.Count} args, {m.Locals.Count} locals)",
        BlockCategory.Method, m,
        Keys(m.Owner,
            m.Name is ".ctor" or ".cctor" ? "Constructor"
                : m.Name.StartsWith("get_") || m.Name.StartsWith("set_") ? "Accessor" : "Method",
            m.Access, m.IsStatic ? "static" : m.IsAbstract ? "abstract" : m.IsVirtual ? "virtual" : "instance",
            m.ReturnType.Display),
        m.IsCompilerGenerated || m.Owner.IsCompilerGenerated);

    public static Block For(MemberModel m) => new(
        m.Name, m.Owner.Name, m.ConstantValue is null ? m.Type?.Display ?? "" : $"= {m.ConstantValue}",
        m.Kind == MemberKind.EnumValue ? BlockCategory.Enum : BlockCategory.Member, m,
        Keys(m.Owner, m.Kind.ToString(), m.Access, m.IsLiteral ? "const" : m.IsStatic ? "static" : "instance",
            m.Type?.Display ?? "(none)"),
        m.Owner.IsCompilerGenerated || m.Name.Contains('<'));
}
