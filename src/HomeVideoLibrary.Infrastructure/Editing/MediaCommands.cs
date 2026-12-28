using System.Diagnostics;
using System.Globalization;

namespace HomeVideoLibrary.Infrastructure.Editing;

/// <summary>Runs the muxing and encoding steps of an edit, reporting each step's own 0..1 progress.</summary>
internal sealed class MediaCommands(MediaTools tools, MediaProcess process)
{
    private static readonly TimeSpan LongRunning = TimeSpan.FromHours(24);
    private const string AppendWarning = "can probably not be appended";

    /// <summary>Runs mkvmerge in GUI mode. Exit code 1 means warnings, which are returned; anything above fails.</summary>
    public async Task<IReadOnlyList<string>> MkvMergeAsync(IEnumerable<string> arguments, Action<double>? progress,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var lines = new LineSplitter(line =>
        {
            if (line.StartsWith("#GUI#progress ", StringComparison.Ordinal) &&
                int.TryParse(line.AsSpan(14).TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent))
                progress?.Invoke(percent / 100d);
            else if (line.StartsWith("#GUI#warning ", StringComparison.Ordinal))
                warnings.Add(line[13..]);
        });
        // English messages, because the append refusal is recognized by its text.
        var result = await process.RunAsync(tools.MkvMerge, ["--ui-language", MediaTools.MkvToolNixEnglish, "--gui-mode", .. arguments], LongRunning, cancellationToken, lines.Append);
        lines.Append("\n");
        if (!result.MkvToolNixSucceeded)
        {
            Trace.TraceError($"mkvmerge failed ({result.ExitCode}): {result.StandardOutput} {result.StandardError}");
            throw new InvalidDataException("Video editing failed; originals unchanged. " +
                MediaErrors.Summarize(string.Join('\n', result.StandardOutput.Split('\n').Where(line => line.Contains("#GUI#error", StringComparison.Ordinal)))
                    is { Length: > 0 } error ? error.Replace("#GUI#error ", "", StringComparison.Ordinal) : result.StandardOutput));
        }
        foreach (var warning in warnings) Trace.TraceWarning($"mkvmerge: {warning}");
        return warnings;
    }

    /// <summary>mkvmerge options for an output whose sound is laid along a joined picture. By default several sound packets share
    /// one block with one time, and players space them evenly, which is wrong next to a join.</summary>
    public static readonly IReadOnlyList<string> JoinedOutput = ["--no-date", "--disable-lacing", "-o"];

    /// <summary>Completes the first video track's header in a file joined from raw pieces, which this process owns: the nominal
    /// frame duration, which mkvmerge derives from a timestamp file's millisecond values (83 ms for 12 fps) and players show
    /// as the frame rate, and that the video is progressive, which raw HEVC does not say. The frames are not touched.</summary>
    /// <param name="frameNanoseconds">Zero leaves the frame duration as it is.</param>
    public async Task SetVideoHeaderAsync(string path, long frameNanoseconds, bool isProgressive, CancellationToken cancellationToken)
    {
        string[] settings = [.. frameNanoseconds > 0 ? ["--set", string.Create(CultureInfo.InvariantCulture, $"default-duration={frameNanoseconds}")] : Array.Empty<string>(),
            .. isProgressive ? ["--set", "interlaced=2"] : Array.Empty<string>()];
        if (settings.Length == 0) return;
        var result = await process.RunAsync(tools.MkvPropEdit, [path, "--edit", "track:v1", .. settings], TimeSpan.FromMinutes(1), cancellationToken);
        if (!result.MkvToolNixSucceeded)
            throw new InvalidDataException("Video editing failed; originals unchanged. " + MediaErrors.Summarize(result.StandardOutput));
    }

    public static bool RefusesToAppend(IEnumerable<string> warnings) =>
        warnings.Any(warning => warning.Contains(AppendWarning, StringComparison.OrdinalIgnoreCase));

    /// <summary>Runs ffmpeg and returns the number of video frames it wrote.</summary>
    /// <param name="duration">The expected output duration, used to turn ffmpeg's position into a fraction.</param>
    public async Task<long> FfmpegAsync(IEnumerable<string> arguments, TimeSpan duration, Action<double>? progress,
        CancellationToken cancellationToken)
    {
        long frames = 0;
        var lines = new LineSplitter(line =>
        {
            if (line.StartsWith("frame=", StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out var frame))
                frames = frame;
            else if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && duration > TimeSpan.Zero &&
                long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds))
                progress?.Invoke(Math.Clamp(microseconds * 10d / duration.Ticks, 0, 1));
        });
        var result = await process.RunAsync(tools.Ffmpeg,
            ["-hide_banner", "-nostdin", "-v", "error", "-y", "-progress", "pipe:1", "-nostats", .. arguments],
            LongRunning, cancellationToken, lines.Append);
        lines.Append("\n");
        if (result.ExitCode != 0)
        {
            Trace.TraceError($"ffmpeg failed ({result.ExitCode}): {result.StandardError}");
            throw new InvalidDataException("Video editing failed; originals unchanged. " + MediaErrors.Summarize(result.StandardError));
        }
        return frames;
    }
}
