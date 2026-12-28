using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HomeVideoLibrary.Infrastructure;

public sealed partial record MediaTools(string Ffmpeg, string Ffprobe)
{
    /// <summary>ffmpeg 5.1 added <c>-fps_mode</c>, which decoding checks rely on; everything else used is older.</summary>
    public static readonly Version MinimumFfmpeg = new(5, 1);

    /// <summary>MKVToolNix 50 has everything the edits use: append with generated chapters, v2 timestamp files and
    /// <c>--ui-language</c> with <see cref="MkvToolNixEnglish"/>.</summary>
    public static readonly Version MinimumMkvToolNix = new(50, 0);

    /// <summary>MKVToolNix's <c>--ui-language</c> name for English. Its Windows builds know only "en", the others only
    /// "en_US", and either refuses the other's name.</summary>
    public static string MkvToolNixEnglish => OperatingSystem.IsWindows() ? "en" : "en_US";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);
    // Only successes are cached: a failure may be a slow first launch or a tool installed while the app runs.
    private static readonly ConcurrentDictionary<string, bool> KnownAvailable = new();

    public string MkvExtract { get; init; } = Find("mkvextract");
    public string MkvMerge { get; init; } = Find("mkvmerge");
    public string MkvPropEdit { get; init; } = Find("mkvpropedit");
    public static MediaTools Discover() => Discover(AppContext.BaseDirectory);

    internal static MediaTools Discover(string applicationDirectory) => new(Find("ffmpeg", applicationDirectory), Find("ffprobe", applicationDirectory))
    {
        MkvExtract = Find("mkvextract", applicationDirectory),
        MkvMerge = Find("mkvmerge", applicationDirectory),
        MkvPropEdit = Find("mkvpropedit", applicationDirectory),
    };

    /// <summary>The tools that do not answer a version query within 10 s, by file name, or that are older than the
    /// minimum, with what is needed and found (for example "ffmpeg (needs 5.1 or newer; found 4.4)"). A tool that passed once is not
    /// probed again in this process; one that failed is probed again on the next call. Cancellation stops the wait,
    /// not the probes.</summary>
    public async Task<IReadOnlyList<string>> FindUnavailableAsync(CancellationToken cancellationToken = default)
    {
        (string Path, string VersionArgument, Version Minimum)[] tools =
        [
            (Ffmpeg, "-version", MinimumFfmpeg), (Ffprobe, "-version", MinimumFfmpeg), (MkvMerge, "--version", MinimumMkvToolNix),
            (MkvExtract, "--version", MinimumMkvToolNix), (MkvPropEdit, "--version", MinimumMkvToolNix),
        ];
        var problems = await Task.WhenAll(tools.Select(tool => CheckAsync(tool.Path, tool.VersionArgument, tool.Minimum))).WaitAsync(cancellationToken);
        return problems.OfType<string>().ToArray();
    }

    /// <summary>The version a tool's version banner states ("ffmpeg version 9.0.2", "ffmpeg version n6.1",
    /// "mkvmerge v103.0"), or null for builds that do not state one, such as ffmpeg development snapshots.</summary>
    internal static Version? ParseVersion(string banner) =>
        VersionPattern().Match(banner) is { Success: true } match
            ? new Version(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))
            : null;

    private static async Task<string?> CheckAsync(string executable, string versionArgument, Version minimum)
    {
        if (KnownAvailable.ContainsKey(executable)) return null;
        // A bundled Windows tool is found as ffmpeg.exe; the message names the tool.
        var name = OperatingSystem.IsWindows() ? Path.GetFileNameWithoutExtension(executable) : Path.GetFileName(executable);
        MediaProcessResult result;
        try { result = await new MediaProcess().RunAsync(executable, [versionArgument], ProbeTimeout); }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or IOException)
        {
            System.Diagnostics.Trace.TraceWarning($"{executable} is unavailable: {exception.Message}");
            return name;
        }
        if (result.ExitCode != 0) return name;
        if (ParseVersion(result.StandardOutput) is { } version && version < minimum)
        {
            System.Diagnostics.Trace.TraceWarning($"{executable} is version {version}; {minimum} or newer is required.");
            return $"{name} (needs {minimum} or newer; found {version})";
        }
        KnownAvailable.TryAdd(executable, true);
        return null;
    }

    [GeneratedRegex(@"(?:version n?|\bv)(\d+)\.(\d+)")]
    private static partial Regex VersionPattern();

    private static string Find(string name, string? applicationDirectory = null)
    {
        if (OperatingSystem.IsMacOS())
        {
            // A Finder launch has a minimal PATH. Resolve from the executable, never the working directory,
            // so the self-contained bundle keeps working when moved or renamed.
            var bundled = Path.GetFullPath(Path.Combine(applicationDirectory ?? AppContext.BaseDirectory, "..", "Resources", "Native", "bin", name));
            if (File.Exists(bundled)) return bundled;
            // Source builds can still use the developer's Homebrew installation.
            foreach (var root in new[] { "/opt/homebrew/bin", "/usr/local/bin" })
            {
                var candidate = Path.Combine(root, name);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            // The packaged app carries its own tools, so an older copy on PATH never replaces them.
            var bundled = Path.GetFullPath(Path.Combine(applicationDirectory ?? AppContext.BaseDirectory, "native", "bin", name + ".exe"));
            if (File.Exists(bundled)) return bundled;
        }
        return name;
    }
}
