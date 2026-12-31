using System.Text;
using System.Text.RegularExpressions;

internal static class SkillCommands
{
    internal static int Run(IReadOnlyList<string> args, string baseDirectory)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Count == 0 || IsHelp(args[0]))
        {
            Usage();
            return args.Count == 0 ? 2 : 0;
        }

        var root = FindSkillsRoot(baseDirectory);
        if (root == null)
        {
            Console.Error.WriteLine("Cannot find the compiler skills directory beside ppgdev.");
            return 3;
        }

        if (args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var directory in Directory.GetDirectories(root).OrderBy(path => path, StringComparer.Ordinal))
            {
                var entry = Path.Combine(directory, "SKILL.md");
                if (!File.Exists(entry)) continue;
                Console.WriteLine(Path.GetFileName(directory) + " — " + ReadDescription(entry));
            }
            return 0;
        }

        if (args[0].Equals("show", StringComparison.OrdinalIgnoreCase) && args.Count is 2 or 3)
        {
            if (!SafeName(args[1]))
            {
                Console.Error.WriteLine("Invalid skill name.");
                return 2;
            }
            var directory = Path.Combine(root, args[1]);
            var relative = args.Count == 2 ? "SKILL.md" : Path.Combine("references", args[2].EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? args[2] : args[2] + ".md");
            if (args.Count == 3 && !SafeName(args[2].Replace(".md", string.Empty, StringComparison.OrdinalIgnoreCase)))
            {
                Console.Error.WriteLine("Invalid reference name.");
                return 2;
            }
            var full = Path.GetFullPath(Path.Combine(directory, relative));
            if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                Console.Error.WriteLine(args.Count == 2 ? "Skill not found: " + args[1] : "Reference not found: " + Path.GetFileName(full));
                return 4;
            }
            Console.WriteLine(File.ReadAllText(full, Encoding.UTF8));
            return 0;
        }

        Console.Error.WriteLine("Unknown skill command or wrong argument count.");
        Usage();
        return 2;
    }

    private static bool IsHelp(string value) => value is "help" or "--help" or "-h";

    private static bool SafeName(string value) => Regex.IsMatch(value, "^[a-z0-9][a-z0-9-]*$", RegexOptions.IgnoreCase);

    private static string ReadDescription(string path)
    {
        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            if (line.StartsWith("description:", StringComparison.OrdinalIgnoreCase))
                return line.Substring("description:".Length).Trim();
            if (line.StartsWith("# ", StringComparison.Ordinal)) break;
        }
        return "No description";
    }

    private static string? FindSkillsRoot(string baseDirectory)
    {
        var candidates = new List<string>();
        var executableDirectory = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        candidates.Add(Path.Combine(executableDirectory, "skills"));
        var parent = Directory.GetParent(executableDirectory);
        if (parent != null) candidates.Add(Path.Combine(parent.FullName, "skills"));
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (var i = 0; i < 6 && current != null; i++, current = current.Parent)
        {
            candidates.Add(Path.Combine(current.FullName, "skills"));
            candidates.Add(Path.Combine(current.FullName, "ppgModCompiler", "skills"));
        }
        return candidates.FirstOrDefault(path => Directory.Exists(Path.Combine(path, "people-playground-modding")));
    }

    private static void Usage()
    {
        Console.Error.WriteLine("usage: ppgdev skill list");
        Console.Error.WriteLine("       ppgdev skill show people-playground-modding [reference]");
    }
}
