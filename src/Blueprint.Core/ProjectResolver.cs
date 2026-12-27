using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Blueprint.Core;

public sealed record ResolveResult(List<string> Assemblies, List<string> Messages);

/// <summary>
/// Turns a .dll/.exe/.csproj/.sln/.slnx path into built assemblies. It never runs MSBuild,
/// because building a project can execute arbitrary code.
/// </summary>
public static partial class ProjectResolver
{
    [GeneratedRegex("""^Project\("\{[^}]+\}"\)\s*=\s*"[^"]*",\s*"(?<path>[^"]+\.(cs|fs|vb)proj)" """,
        RegexOptions.Multiline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex SlnProjectLine();

    public static ResolveResult Resolve(string path)
    {
        var result = new ResolveResult([], []);
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            result.Messages.Add($"File not found: {path}");
            return result;
        }

        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".dll":
                case ".exe":
                    result.Assemblies.Add(path);
                    break;
                case ".csproj":
                case ".fsproj":
                case ".vbproj":
                    ResolveProject(path, result);
                    break;
                case ".sln":
                    var projects = SlnProjectLine().Matches(File.ReadAllText(path))
                        .Select(m => m.Groups["path"].Value);
                    ResolveSolution(path, projects, result);
                    break;
                case ".slnx":
                    var listed = XDocument.Load(path).Descendants("Project")
                        .Select(e => (string?)e.Attribute("Path")).OfType<string>();
                    ResolveSolution(path, listed, result);
                    break;
                default:
                    result.Messages.Add($"Unsupported file type: {Path.GetFileName(path)}");
                    break;
            }
        }
        catch (Exception e) when (e is IOException or XmlException or UnauthorizedAccessException)
        {
            result.Messages.Add($"Could not read {Path.GetFileName(path)}: {e.Message}");
        }
        return result;
    }

    private static void ResolveSolution(string solution, IEnumerable<string> projects, ResolveResult result)
    {
        var root = Path.GetDirectoryName(solution)!;
        var any = false;
        foreach (var relative in projects)
        {
            any = true;
            var project = Path.GetFullPath(Path.Combine(root, relative.Replace('\\', Path.DirectorySeparatorChar)));
            if (File.Exists(project)) ResolveProject(project, result);
            else result.Messages.Add($"Project listed in the solution is missing: {relative}");
        }
        if (!any) result.Messages.Add("The solution lists no .NET projects.");
    }

    private static void ResolveProject(string project, ResolveResult result)
    {
        var projectName = Path.GetFileNameWithoutExtension(project);
        var declared = XDocument.Load(project).Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value.Trim();
        var assemblyName = string.IsNullOrEmpty(declared) || declared.Contains("$(") ? projectName : declared;
        var directory = Path.GetDirectoryName(project)!;

        var roots = new List<string> { Path.Combine(directory, "bin") };
        // SDK "artifacts" layout: <repo>/artifacts/bin/<project>/<configuration>/
        for (var parent = new DirectoryInfo(directory); parent is not null; parent = parent.Parent)
            roots.Add(Path.Combine(parent.FullName, "artifacts", "bin", projectName));

        var newest = roots.Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true
            }))
            .Where(f => IsOutput(f, assemblyName))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ThenBy(f => f, StringComparer.Ordinal)
            .FirstOrDefault();

        if (newest is null)
            result.Messages.Add($"{projectName}: no built output found. Run 'dotnet build' and open it again.");
        else if (!result.Assemblies.Contains(newest))
        {
            result.Assemblies.Add(newest);
            result.Messages.Add($"{projectName}: {Path.GetRelativePath(directory, newest)}");
        }
    }

    private static bool IsOutput(string file, string assemblyName)
    {
        var extension = Path.GetExtension(file);
        if (!extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        if (!Path.GetFileNameWithoutExtension(file).Equals(assemblyName, StringComparison.OrdinalIgnoreCase))
            return false;
        // Skip reference assemblies (no method bodies) and native app hosts.
        var segments = file.Split(Path.DirectorySeparatorChar);
        if (segments.Contains("ref") || segments.Contains("refint")) return false;
        return !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
               !File.Exists(Path.ChangeExtension(file, ".dll"));
    }
}
