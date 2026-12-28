namespace HomeVideoLibrary.Infrastructure.Editing;

/// <summary>A stretch of a source's sound and subtitles, and where it goes in an output.</summary>
/// <param name="End">Null for everything to the end of each track.</param>
internal sealed record TrackSpan(TimeSpan Start, TimeSpan? End, TimeSpan Offset);

/// <summary>Lays a source's sound, subtitles and attachments along a picture that was cut on its own. ffmpeg's packet
/// filters drop and re-time packets without decoding them. Removing 3 s to 5 s, for example, gives each sound track:
/// <code>noise=drop='not(1*lt(pts*tb,2.9995)+gte(pts*tb,4.9995))',setts=ts='TS-(0+gte(TS*TB,4.9995)*2)/TB'</code>
/// (with its commas escaped).</summary>
internal sealed class OtherTracks(MediaCommands commands)
{
    /// <summary>Copies the sound, subtitles and attachments of one or two <paramref name="spans"/>, each packet at its own
    /// time in the output. mkvmerge cannot cut tracks apart from the video: it moves them to where their first packet is,
    /// which puts sound away from its picture when a track starts late, has a hole or a subtitle spans the cut. Returns
    /// the mkvmerge inputs that add the result.</summary>
    public async Task<IReadOnlyList<string>> CopyAsync(EditSource source, IReadOnlyList<TrackSpan> spans, string scratch,
        CancellationToken cancellationToken)
    {
        MkvTrack[] tracks = [.. source.AudioTracks, .. source.Mkv.Tracks.Where(track => track.Type == "subtitles")];
        var inputs = new List<string>();
        if (tracks.Length > 0)
        {
            // Sound can start with a priming packet just before the origin, which decoders need for the first real one.
            var isFromOrigin = spans[0].Start <= source.Timeline.StartTime;
            var drop = "noise=drop='not(" + string.Join('+', spans.Select((span, index) =>
                (isFromOrigin && index == 0 ? "1" : $"gte(pts*tb\\,{Boundary(span.Start)})") + (span.End is { } end ? $"*lt(pts*tb\\,{Boundary(end)})" : ""))) + ")'";
            var move = $"{drop},setts=ts='TS-{Shift(spans)}/TB'";
            var filters = tracks.SelectMany((track, index) => new[] { $"-bsf:{index}",
                track.Type == "audio" ? move : $"{move}:duration='{SubtitleDuration(spans)}'" });
            var others = Path.Combine(scratch, "other-tracks.mka");
            await commands.FfmpegAsync(["-copyts", "-i", source.Path, "-map", "0:a?", "-map", "0:s?", "-c", "copy", .. filters,
                "-avoid_negative_ts", "disabled", "-f", "matroska", others], TimeSpan.Zero, null, cancellationToken);
            foreach (var (track, index) in tracks.Select((track, index) => (track, index))) inputs.AddRange(track.HeaderArguments(index));
            inputs.Add(others);
        }
        inputs.AddRange(MergeEditor.ForeignAttachmentInputs([source]));
        return inputs;
    }

    /// <summary>A subtitle on screen at a cut ends there, or loses the removed time when it is still on screen after it.</summary>
    private static string SubtitleDuration(IReadOnlyList<TrackSpan> spans)
    {
        const string end = "(TS+DURATION)*TB";
        var duration = "DURATION";
        if (spans[^1].End is { } last) duration = $"min({duration}\\,{Boundary(last)}/TB-TS)";
        if (spans is [{ End: { } cut }, var next])
            duration = $"if(lt(TS*TB\\,{Boundary(cut)})\\,if(gte({end}\\,{Boundary(next.Start)})\\,{duration}-{MediaProbe.Seconds(next.Start - cut)}/TB\\," +
                $"min({duration}\\,{Boundary(cut)}/TB-TS))\\,{duration})";
        return duration;
    }

    /// <summary>How far back a packet moves, as an ffmpeg expression in seconds.</summary>
    private static string Shift(IReadOnlyList<TrackSpan> spans)
    {
        var first = spans[0].Start - spans[0].Offset;
        return spans.Count == 1 ? $"({MediaProbe.Seconds(first)})"
            : $"({MediaProbe.Seconds(first)}+gte(TS*TB\\,{Boundary(spans[1].Start)})*{MediaProbe.Seconds(spans[1].Start - spans[1].Offset - first)})";
    }

    /// <summary>Matroska times are whole milliseconds; half of one keeps rounding from moving a packet across a cut.</summary>
    private static string Boundary(TimeSpan time) => MediaProbe.Seconds(time - TimeSpan.FromTicks(5_000));
}
