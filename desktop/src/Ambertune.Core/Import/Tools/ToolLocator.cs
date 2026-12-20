using System.Text.RegularExpressions;

namespace Ambertune.Core.Import.Tools;

/// <summary>Helper programs Ambertune can use.</summary>
public enum ToolKind
{
    /// <summary>Converts almost any format (optional: Windows' own converter handles MP4 and the like).</summary>
    Ffmpeg,
}

/// <summary>A helper program found on this PC, and its version (when known).</summary>
public sealed record ToolInfo(ToolKind Kind, string Path, string? Version, bool IsOwnCopy);

/// <summary>
/// Finds helper programs: Ambertune's own copies (in its data folder's "tools" folder) first, then the PATH, including
/// folders added since Ambertune started (e.g. by <c>winget install</c>) and winget's links folder.
/// </summary>
public sealed partial class ToolLocator
{
    private readonly Func<IEnumerable<string>> _searchFolders;
    private readonly IToolRunner _runner;
    private readonly Dictionary<string, string?> _versions = new(StringComparer.OrdinalIgnoreCase);

    public ToolLocator(AppPaths paths, IToolRunner runner)
        : this(paths.ToolsDirectory, runner, DefaultSearchFolders)
    {
    }

    internal ToolLocator(string toolsDirectory, IToolRunner runner, Func<IEnumerable<string>> searchFolders)
    {
        ToolsDirectory = toolsDirectory;
        _runner = runner;
        _searchFolders = searchFolders;
    }

    /// <summary>Where Ambertune keeps the helper programs it downloaded.</summary>
    public string ToolsDirectory { get; }

    /// <summary>Raised after a helper program was installed or updated, so screens can check again.</summary>
    public event EventHandler? ToolsChanged;

    public static string ExeName(ToolKind kind) => kind switch
    {
        ToolKind.Ffmpeg => "ffmpeg.exe",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Where Ambertune puts its own copy of a helper program.</summary>
    public string OwnPath(ToolKind kind) => Path.Combine(ToolsDirectory, ExeName(kind));

    /// <summary>The program's full path, or null when it isn't on this PC.</summary>
    public string? Find(ToolKind kind)
    {
        var own = OwnPath(kind);
        if (File.Exists(own))
        {
            return own;
        }

        foreach (var folder in _searchFolders())
        {
            try
            {
                var candidate = Path.Combine(folder, ExeName(kind));
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry.
            }
        }

        return null;
    }

    /// <summary>The program, with its version only if it's already known (nothing is run), or null.</summary>
    public ToolInfo? Peek(ToolKind kind)
    {
        if (Find(kind) is not { } path)
        {
            return null;
        }

        string? version;
        lock (_versions)
        {
            _versions.TryGetValue(path, out version);
        }

        return new ToolInfo(kind, path, version, IsOwnCopy(path));
    }

    /// <summary>The program and its version (asking it costs a fraction of a second, so it's remembered), or null.</summary>
    public async Task<ToolInfo?> GetAsync(ToolKind kind, CancellationToken cancellationToken = default)
    {
        if (Find(kind) is not { } path)
        {
            return null;
        }

        string? version;
        lock (_versions)
        {
            _versions.TryGetValue(path, out version);
        }

        if (version is null)
        {
            version = await AskVersionAsync(kind, path, cancellationToken);
            lock (_versions)
            {
                _versions[path] = version;
            }
        }

        return new ToolInfo(kind, path, version, IsOwnCopy(path));
    }

    /// <summary>Forgets remembered versions (after an install or update) and tells listeners.</summary>
    public void NotifyChanged()
    {
        lock (_versions)
        {
            _versions.Clear();
        }

        ToolsChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool IsOwnCopy(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd('\\'), Path.GetFullPath(ToolsDirectory).TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>"7.1" or "8.0.1" from what the program prints about itself.</summary>
    internal static string? ParseVersion(ToolKind kind, IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var match = kind switch
            {
                ToolKind.Ffmpeg => FfmpegVersion().Match(line),
                _ => PlainVersion().Match(line),
            };
            if (match.Success)
            {
                return match.Groups["v"].Value;
            }
        }

        return null;
    }

    private async Task<string?> AskVersionAsync(ToolKind kind, string path, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        var arguments = kind == ToolKind.Ffmpeg ? new[] { "-hide_banner", "-version" } : ["--version"];
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20)); // the first start can be slow (virus scanners)
            await _runner.RunAsync(new ToolCommand(path, arguments), Add, Add, timeout.Token);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            Log.Warn($"Could not ask '{path}' for its version.", ex);
        }

        lock (lines)
        {
            return ParseVersion(kind, lines);
        }

        void Add(string line)
        {
            lock (lines)
            {
                lines.Add(line);
            }
        }
    }

    private static IEnumerable<string> DefaultSearchFolders()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new[]
        {
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"),
        };
        foreach (var source in sources)
        {
            foreach (var part in (source ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var folder = Environment.ExpandEnvironmentVariables(part.Trim('"'));
                if (folder.Length > 0 && seen.Add(folder))
                {
                    yield return folder;
                }
            }
        }
    }

    [GeneratedRegex(@"^ffmpeg version n?(?<v>\d+(\.\d+)*)")]
    private static partial Regex FfmpegVersion();

    [GeneratedRegex(@"(?<v>\d+\.\d+(\.\d+)?)")]
    private static partial Regex PlainVersion();
}
