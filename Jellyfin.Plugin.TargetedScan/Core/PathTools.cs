namespace Jellyfin.Plugin.TargetedScan.Core;

/// <summary>A single "from =&gt; to" path prefix rewrite.</summary>
public sealed record PathMapping(string From, string To);

/// <summary>
/// Pure path helpers (no Jellyfin dependencies) so the matching rules can be unit tested.
/// Paths are compared on whole path segments: "/tv" matches "/tv/Show" but not "/tv2/Show".
/// </summary>
public static class PathTools
{
    /// <summary>Trims whitespace and trailing separators, and collapses repeated separators.</summary>
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var p = path.Trim();
        var isUnc = p.StartsWith(@"\\", StringComparison.Ordinal);
        var sep = p.Contains('/', StringComparison.Ordinal) || !p.Contains('\\', StringComparison.Ordinal) ? '/' : '\\';
        var doubled = new string(sep, 2);
        var body = isUnc ? p[2..] : p;
        while (body.Contains(doubled, StringComparison.Ordinal))
        {
            body = body.Replace(doubled, sep.ToString(), StringComparison.Ordinal);
        }

        p = isUnc ? @"\\" + body : body;
        while (p.Length > 1 && (p[^1] == '/' || p[^1] == '\\') && !(p.Length == 3 && p[1] == ':'))
        {
            p = p[..^1];
        }

        return p;
    }

    /// <summary>
    /// Parses mapping lines of the form <c>from =&gt; to</c> (or <c>from|to</c>).
    /// Blank lines and lines starting with # are ignored; malformed lines are skipped.
    /// </summary>
    public static IReadOnlyList<PathMapping> ParseMappings(string? text)
    {
        var result = new List<PathMapping>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split("=>", 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
            {
                parts = line.Split('|', 2, StringSplitOptions.TrimEntries);
            }

            if (parts.Length != 2)
            {
                continue;
            }

            var from = Normalize(parts[0]);
            var to = Normalize(parts[1]);
            if (from.Length > 0 && to.Length > 0)
            {
                result.Add(new PathMapping(from, to));
            }
        }

        return result;
    }

    /// <summary>Applies the longest matching mapping prefix. Returns the input (normalised) if none match.</summary>
    public static string ApplyMappings(string path, IReadOnlyList<PathMapping> mappings)
    {
        var p = Normalize(path);
        PathMapping? best = null;
        foreach (var m in mappings)
        {
            if (IsSameOrUnder(p, m.From) && (best is null || m.From.Length > best.From.Length))
            {
                best = m;
            }
        }

        if (best is null)
        {
            return p;
        }

        var rest = p.Length == best.From.Length ? string.Empty : p[best.From.Length..];
        return Normalize(best.To + rest);
    }

    /// <summary>
    /// True for paths that are safe to act on: absolute, no "." or ".." segments (which could
    /// step outside a library folder) and no control characters.
    /// </summary>
    public static bool IsAcceptable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || path.Any(char.IsControl))
        {
            return false;
        }

        var p = path.Trim();
        var absolute = p.StartsWith('/') || p.StartsWith(@"\\", StringComparison.Ordinal)
            || (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/'));
        if (!absolute)
        {
            return false;
        }

        return !p.Split('/', '\\').Any(seg => seg is "." or "..");
    }

    /// <summary>Drive-letter and UNC paths are compared case-insensitively, POSIX paths exactly.</summary>
    private static StringComparison ComparisonFor(string root) =>
        (root.Length >= 2 && root[1] == ':') || root.StartsWith(@"\\", StringComparison.Ordinal)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>True if <paramref name="path"/> equals <paramref name="root"/> or lies beneath it.</summary>
    public static bool IsSameOrUnder(string path, string root)
    {
        var p = Normalize(path);
        var r = Normalize(root);
        if (r.Length == 0 || p.Length < r.Length || !p.StartsWith(r, ComparisonFor(r)))
        {
            return false;
        }

        if (p.Length == r.Length || r == "/")
        {
            return true;
        }

        var next = p[r.Length];
        return next == '/' || next == '\\';
    }

    /// <summary>
    /// The entry directly beneath <paramref name="root"/> on the way to <paramref name="path"/>:
    /// for root "/movies" and path "/movies/Film (2025)/Film.mkv" this is "/movies/Film (2025)".
    /// Null if the path is the root itself or not under it.
    /// </summary>
    public static string? ChildUnder(string path, string root)
    {
        var p = Normalize(path);
        var r = Normalize(root);
        if (!IsSameOrUnder(p, r) || p.Length == r.Length)
        {
            return null;
        }

        var start = r == "/" ? 1 : r.Length + 1;
        var end = p.IndexOfAny(['/', '\\'], start);
        return end < 0 ? p : p[..end];
    }

    /// <summary>The path itself, then each parent directory up to (and including) the filesystem root.</summary>
    public static IEnumerable<string> SelfAndAncestors(string path)
    {
        var p = Normalize(path);
        while (p.Length > 0)
        {
            yield return p;
            var cut = p.LastIndexOfAny(['/', '\\']);
            if (cut < 0 || (cut == 0 && p.Length == 1) || (p.Length == 3 && p[1] == ':'))
            {
                yield break;
            }

            var parent = cut == 0 ? p[..1] : p[..cut];
            if (parent.Length == 2 && parent[1] == ':')
            {
                parent += p[cut];
            }

            if (parent == p)
            {
                yield break;
            }

            p = parent;
        }
    }

    /// <summary>The longest library location that contains <paramref name="path"/>, or null.</summary>
    public static string? FindLibraryRoot(string path, IEnumerable<string> libraryLocations)
    {
        string? best = null;
        foreach (var loc in libraryLocations)
        {
            var l = Normalize(loc);
            if (l.Length > 0 && IsSameOrUnder(path, l) && (best is null || l.Length > best.Length))
            {
                best = l;
            }
        }

        return best;
    }
}
