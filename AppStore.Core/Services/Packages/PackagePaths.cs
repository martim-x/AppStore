using System.Text;

namespace Project.Services.Packages;

internal static class PackagePaths
{
    internal const string InstalledEntry = ".appstore-entry";
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "CLOCK$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³"
    };

    internal static string Normalize(string name, bool directory)
    {
        var path = name.Replace('\\', '/');
        if (directory)
            path = path[..^1];
        return Validate(path);
    }

    internal static string Append(string parent, string name)
    {
        if (name.Contains('\\') || name.Contains('/'))
            throw Unsafe(name);
        return Validate(parent.Length == 0 ? name : $"{parent}/{name}");
    }

    private static string Validate(string path)
    {
        if (path.Length is 0 or > 1024)
            throw Unsafe(path);
        var components = path.Split('/');
        if (components.Length > 32 || components[0].Equals(InstalledEntry, StringComparison.OrdinalIgnoreCase))
            throw Unsafe(path);

        foreach (var component in components)
        {
            if (component.Length is 0 or > 255 || component[^1] is ' ' or '.' ||
                component.Any(c => c < 32 || c is '<' or '>' or ':' or '"' or '|' or '?' or '*'))
                throw Unsafe(path);

            var dot = component.IndexOf('.');
            var stem = dot >= 0 ? component[..dot] : component;
            if (DeviceNames.Contains(stem.TrimEnd(' ')) || LooksLikeShortAlias(stem))
                throw Unsafe(path);
        }
        try
        {
            _ = Utf8.GetByteCount(path);
        }
        catch (EncoderFallbackException)
        {
            throw Unsafe(path);
        }
        return path;
    }

    private static bool LooksLikeShortAlias(string stem)
    {
        // NTFS can manufacture aliases during extraction; don't allow archive names to address them.
        var tilde = stem.LastIndexOf('~');
        return stem.Length <= 8 && tilde > 0 && tilde < stem.Length - 1 &&
            stem[(tilde + 1)..].All(char.IsAsciiDigit);
    }

    private static PackageValidationException Unsafe(string path) =>
        new(PackageValidationError.UnsafePath, $"Not a safe Windows relative path: '{path}'.");

    internal sealed class Index
    {
        private readonly Node _root = new("", true);

        internal void Add(string path, bool directory)
        {
            var node = _root;
            var components = path.Split('/');
            for (var i = 0; i < components.Length; i++)
            {
                var name = components[i];
                var last = i == components.Length - 1;
                var isDirectory = !last || directory;
                var children = node.Children ??= new(StringComparer.OrdinalIgnoreCase);
                if (!children.TryGetValue(name, out var child))
                    children.Add(name, child = new Node(name, isDirectory));
                if (child.Name != name || child.IsDirectory != isDirectory || (last && child.Explicit))
                    throw new PackageValidationException(PackageValidationError.PathConflict,
                        $"Duplicate or conflicting package path: '{path}'.");
                if (last)
                    child.Explicit = true;
                node = child;
            }
        }

        private sealed class Node(string name, bool directory)
        {
            internal string Name { get; } = name;
            internal bool IsDirectory { get; } = directory;
            internal bool Explicit { get; set; }
            internal Dictionary<string, Node>? Children { get; set; }
        }
    }
}
