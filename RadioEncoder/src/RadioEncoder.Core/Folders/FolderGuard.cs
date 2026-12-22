namespace RadioEncoder.Core.Folders;

/// <summary>Limite la navigation, la création de dossiers et les enregistrements à des racines autorisées.</summary>
public sealed class FolderGuard
{
    private const int MaxLinks = 40;

    private readonly string[] _roots;

    public FolderGuard(IEnumerable<string> roots) =>
        _roots = [.. roots.Where(Path.IsPathFullyQualified).Select(RealPath).OfType<string>().Distinct()];

    /// <summary>Chemin réel (liens suivis) s'il est sous une racine, sans dossier caché ; sinon null.</summary>
    public string? Resolve(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0') || RealPath(path) is not { } real)
        {
            return null;
        }

        foreach (var root in _roots)
        {
            var relative = Path.GetRelativePath(root, real);
            if (relative == "."
                || (!Path.IsPathRooted(relative) && !relative.Split('/').Any(part => part.StartsWith('.'))))
            {
                return real;
            }
        }

        return null;
    }

    /// <summary>Équivalent de realpath, même si la fin du chemin n'existe pas encore ; null : liens en boucle.</summary>
    private static string? RealPath(string path)
    {
        var current = "/";
        var parts = new Stack<string>(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse());
        var links = 0;
        while (parts.TryPop(out var part))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                current = Path.GetDirectoryName(current) ?? "/";
                continue;
            }

            var next = Path.Combine(current, part);
            if (new FileInfo(next).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            if (++links > MaxLinks)
            {
                return null;
            }

            if (Path.IsPathRooted(target))
            {
                current = "/";
            }

            foreach (var piece in target.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                parts.Push(piece);
            }
        }

        return current;
    }
}
