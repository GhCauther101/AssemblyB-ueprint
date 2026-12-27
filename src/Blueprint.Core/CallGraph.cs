using System.Text.RegularExpressions;

namespace Blueprint.Core;

/// <summary>One caller -> callee link. Site is null for a possible virtual/interface dispatch.</summary>
public sealed record CallEdge(MethodModel Caller, MethodModel Callee, CallSite? Site)
{
    public string Kind => Site?.Kind ?? "may dispatch to";
}

/// <summary>A frame in a reconstructed stack. Via is the edge that led into this frame.</summary>
public sealed record StackFrameInfo(MethodModel Method, CallEdge? Via);

public sealed partial class CallGraph
{
    private readonly Dictionary<MethodModel, List<CallEdge>> _out = [];
    private readonly Dictionary<MethodModel, List<CallEdge>> _in = [];
    private readonly ILookup<string, MethodModel> _byName;

    public CallGraph(IReadOnlyList<TypeModel> types)
    {
        var byKey = new Dictionary<string, MethodModel>(StringComparer.Ordinal);
        var byType = new Dictionary<string, TypeModel>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            byType.TryAdd(type.FullName, type);
            foreach (var method in type.Methods) byKey.TryAdd(method.Key, method);
        }

        foreach (var caller in types.SelectMany(t => t.Methods))
            foreach (var site in caller.Calls)
                if (byKey.TryGetValue(site.TargetKey, out var callee))
                    Add(new CallEdge(caller, callee, site));

        // Link interface and base virtual methods to the implementations that can receive the call.
        foreach (var type in types.Where(t => t.Kind != TypeKind.Interface))
            foreach (var method in type.Methods.Where(m => m.IsVirtual && !m.IsAbstract))
                foreach (var declaration in Declarations(type, method, byType))
                    Add(new CallEdge(declaration, method, null));

        _byName = types.SelectMany(t => t.Methods)
            .ToLookup(m => $"{m.Owner.FullName.Replace('+', '.')}.{m.Name}", StringComparer.Ordinal);
    }

    private static IEnumerable<MethodModel> Declarations(TypeModel type, MethodModel method,
        Dictionary<string, TypeModel> byType)
    {
        var signature = method.Key[(method.Key.IndexOf("::", StringComparison.Ordinal) + 2)..];
        MethodModel? Find(TypeModel t) => t.Methods.FirstOrDefault(m =>
            m.IsVirtual && m.Key.AsSpan(t.FullName.Length + 2).SequenceEqual(signature));

        foreach (var name in type.Interfaces)
            if (byType.TryGetValue(Strip(name), out var contract) && Find(contract) is { } declared)
                yield return declared;

        if (method.IsNewSlot) yield break;
        var seen = new HashSet<TypeModel>();
        var current = type;
        while (current.BaseType is { } baseName && byType.TryGetValue(Strip(baseName), out var parent)
               && seen.Add(parent))
        {
            if (Find(parent) is { } overridden)
            {
                yield return overridden;
                yield break;
            }
            current = parent;
        }
    }

    private static string Strip(string name)
    {
        var generic = name.IndexOf('<');
        return generic > 0 ? name[..generic] : name;
    }

    private void Add(CallEdge edge)
    {
        if (!_out.TryGetValue(edge.Caller, out var outgoing)) _out[edge.Caller] = outgoing = [];
        if (!_in.TryGetValue(edge.Callee, out var incoming)) _in[edge.Callee] = incoming = [];
        outgoing.Add(edge);
        incoming.Add(edge);
    }

    public IReadOnlyList<CallEdge> Callees(MethodModel method) => _out.GetValueOrDefault(method) ?? [];
    public IReadOnlyList<CallEdge> Callers(MethodModel method) => _in.GetValueOrDefault(method) ?? [];

    /// <summary>
    /// Possible stacks ending in <paramref name="target"/>, each ordered from the outermost frame inwards.
    /// This is static analysis: a path existing does not mean a given run took it.
    /// </summary>
    public List<List<StackFrameInfo>> StacksTo(MethodModel target, int maxStacks = 20, int maxDepth = 25)
    {
        var results = new List<List<StackFrameInfo>>();
        var path = new List<(MethodModel Method, CallEdge? Down)> { (target, null) };
        var visited = new HashSet<MethodModel> { target };
        var budget = 20_000;

        void Walk(MethodModel current)
        {
            if (results.Count >= maxStacks || budget-- <= 0) return;
            var incoming = Callers(current).Where(e => !visited.Contains(e.Caller))
                .DistinctBy(e => e.Caller).ToList();
            if (incoming.Count == 0 || path.Count >= maxDepth)
            {
                var frames = new List<StackFrameInfo>();
                for (var i = path.Count - 1; i >= 0; i--)
                    frames.Add(new StackFrameInfo(path[i].Method, i + 1 < path.Count ? path[i + 1].Down : null));
                results.Add(frames);
                return;
            }
            foreach (var edge in incoming)
            {
                visited.Add(edge.Caller);
                path.Add((edge.Caller, edge));
                Walk(edge.Caller);
                path.RemoveAt(path.Count - 1);
                visited.Remove(edge.Caller);
            }
        }

        Walk(target);
        return results;
    }

    [GeneratedRegex(@"^\s*at\s+(?<name>[^(]+)\((?<params>[^)]*)\)")]
    private static partial Regex TraceLine();

    [GeneratedRegex(@"^(?<outer>.*)\.<(?<method>[^>]+)>d__\d+(`\d+)?\.MoveNext$")]
    private static partial Regex StateMachineFrame();

    /// <summary>
    /// Matches the frames of a pasted .NET exception stack trace to loaded methods (outermost first).
    /// Frames from other assemblies come back with no method.
    /// </summary>
    public List<(string Line, MethodModel? Method)> ParseStackTrace(string text)
    {
        var frames = new List<(string, MethodModel?)>();
        foreach (var line in text.Split('\n'))
        {
            var match = TraceLine().Match(line);
            if (!match.Success) continue;
            var name = match.Groups["name"].Value.Trim().Replace('+', '.');
            var generic = name.IndexOf('[');
            if (generic > 0) name = name[..generic];
            var async = StateMachineFrame().Match(name);
            if (async.Success) name = $"{async.Groups["outer"].Value}.{async.Groups["method"].Value}";

            var parameters = match.Groups["params"].Value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p.Split(' ')[^1]).ToList();
            var candidates = _byName[name].ToList();
            // Overloads: prefer matching parameter names, then count.
            var method = candidates.FirstOrDefault(m => m.Parameters.Select(p => p.Name).SequenceEqual(parameters))
                         ?? candidates.FirstOrDefault(m => m.Parameters.Count == parameters.Count)
                         ?? candidates.FirstOrDefault();
            frames.Add((line.Trim(), method));
        }
        frames.Reverse();
        return frames;
    }
}
