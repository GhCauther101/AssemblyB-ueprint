namespace Blueprint.Core;

/// <summary>Everything loaded from one dll, project or solution.</summary>
public sealed class Workspace
{
    public List<AssemblyModel> Assemblies { get; } = [];
    public List<string> Messages { get; } = [];
    public IReadOnlyList<TypeModel> Types { get; private set; } = [];
    public IReadOnlyList<MethodModel> Methods { get; private set; } = [];
    public IReadOnlyList<MemberModel> Members { get; private set; } = [];
    public CallGraph Calls { get; private set; } = new([]);
    public MemoryLayout Layout { get; private set; } = new([]);

    public static Workspace Load(string path)
    {
        var workspace = new Workspace();
        var resolved = ProjectResolver.Resolve(path);
        workspace.Messages.AddRange(resolved.Messages);

        foreach (var file in resolved.Assemblies)
        {
            try
            {
                workspace.Assemblies.Add(AssemblyReader.Read(file));
            }
            catch (Exception e) when (e is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                workspace.Messages.Add($"{Path.GetFileName(file)}: {e.Message}");
            }
        }

        workspace.Types = [.. workspace.Assemblies.SelectMany(a => a.Types)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)];
        workspace.Methods = [.. workspace.Types.SelectMany(t => t.Methods)];
        workspace.Members = [.. workspace.Types.SelectMany(t => t.Members)];
        workspace.Calls = new CallGraph(workspace.Types);
        workspace.Layout = new MemoryLayout(workspace.Types);
        return workspace;
    }
}
