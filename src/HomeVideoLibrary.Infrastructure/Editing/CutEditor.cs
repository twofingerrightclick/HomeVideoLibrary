using System.Globalization;
using HomeVideoLibrary.Core;

namespace HomeVideoLibrary.Infrastructure.Editing;

/// <summary>Where each kept range starts in a cut's output, and how long the output is.</summary>
internal sealed record CutOutput(IReadOnlyList<TimeSpan> Offsets, TimeSpan Duration);

/// <summary>Plans and renders trims, removals and splits of one library MKV with mkvmerge, re-encoding only the frames a
/// frame-accurate cut cannot copy.</summary>
internal sealed class CutEditor(MediaTools tools, MediaProcess process, MediaProbe probe, MediaCommands commands, MergeEditor merges)
{
    private static readonly TimeSpan SearchRadius = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan WideSearch = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HalfMillisecond = TimeSpan.FromTicks(5_000);
    private readonly OtherTracks _otherTracks = new(commands);

    /// <exception cref="ClipRangeException">A frame-accurate cut would keep no frame, because the range lies between two frames.</exception>
    public async Task<CutPlan> PlanTrimAsync(EditSource source, TimeSpan start, TimeSpan end, ClipCutMode mode,
        CancellationToken cancellationToken)
    {
        var range = await ReadRangeAsync(source, start, end, cancellationToken);
        if (mode == ClipCutMode.Precise && !range.HasFrame)
            throw new ClipRangeException("There is no picture between those points. Move the in and out points further apart.");
        return (await PlanRangesAsync(source, [range], mode, cancellationToken)).Plans[0];
    }

    /// <summary>Plans one video made of <paramref name="kept"/>, the footage around a removed range. A part too short to
    /// hold a frame of a slow frame rate is removed too.</summary>
    /// <exception cref="ClipRangeException">The range cannot be removed from this video.</exception>
    public async Task<RemovalPlan> PlanRemovalAsync(EditSource source, IReadOnlyList<(TimeSpan Start, TimeSpan End)> kept, ClipCutMode mode,
        CancellationToken cancellationToken)
    {
        var ranges = new List<NearbyFrames>();
        foreach (var (start, end) in kept)
            if (await ReadRangeAsync(source, start, end, cancellationToken) is { HasFrame: true } range) ranges.Add(range);
        if (ranges.Count == 0) throw new ClipRangeException("That would remove every frame of the video. Leave some of it outside the in and out points.");
        if (ranges.Count > 1 && UnusualTrack(source) is { } unusual)
            throw new ClipRangeException($"This video uses an unusual format ({unusual}), so a part can't be removed from its middle. Trim or split it instead.");
        var (plans, reason) = await PlanRangesAsync(source, ranges, mode, cancellationToken);
        var origin = source.Timeline.StartTime;
        return CutPlanner.PlanRemoval(plans, ranges[0].Start == origin, ranges[^1].End == source.VideoEnd, origin, source.VideoEnd, reason);
    }

    /// <summary>Plans every range the same way: all frame-accurate, or all snapped to keyframes with the reason why.</summary>
    private async Task<(IReadOnlyList<CutPlan> Plans, string? FallbackReason)> PlanRangesAsync(EditSource source,
        IReadOnlyList<NearbyFrames> ranges, ClipCutMode mode, CancellationToken cancellationToken)
    {
        var origin = source.Timeline.StartTime;
        string? reason = null;
        if (mode == ClipCutMode.Precise)
        {
            reason = await PreciseIneligibilityAsync(source);
            if (reason is null)
            {
                var precise = ranges.Select(range => CutPlanner.PlanPreciseTrim(range.NearStart, range.NearEnd, range.Start, range.End, origin, source.VideoEnd)).ToArray();
                if (precise.All(plan => plan.IsLossless)) return (precise, null);
                foreach (var plan in precise) reason ??= await OpenGopReasonAsync(source, plan, cancellationToken);
                if (reason is null) return (precise, null);
            }
        }
        return (ranges.Select(range => CutPlanner.PlanFastTrim(range.NearStart, range.NearEnd, range.Start, range.End, origin, source.VideoEnd, reason)).ToArray(), reason);
    }

    private async Task<NearbyFrames> ReadRangeAsync(EditSource source, TimeSpan start, TimeSpan end, CancellationToken cancellationToken) =>
        new(start, end, await PacketsAroundAsync(source, start, cancellationToken),
            end >= source.VideoEnd - CutPlanner.Epsilon ? [] : await PacketsAroundAsync(source, end, cancellationToken));

    /// <summary>A range to keep, with the video frames around its two ends.</summary>
    private sealed record NearbyFrames(TimeSpan Start, TimeSpan End, IReadOnlyList<VideoPacket> NearStart, IReadOnlyList<VideoPacket> NearEnd)
    {
        public bool HasFrame => NearStart.Any(packet => packet.Pts >= Start - CutPlanner.Epsilon && packet.Pts < End - CutPlanner.Epsilon);
    }

    public async Task<TimeSpan> PlanSplitAsync(EditSource source, TimeSpan position, CancellationToken cancellationToken) =>
        CutPlanner.PlanSplit(await PacketsAroundAsync(source, position, cancellationToken), position, source.VideoEnd)
            ?? throw new ClipRangeException("There is no keyframe near that position to split at.");

    /// <summary>Renders the footage of <paramref name="kept"/>, in source order, as one video.</summary>
    public async Task<CutOutput> RenderAsync(EditSource source, IReadOnlyList<CutPlan> kept, string output, string scratch, Action<double> progress,
        CancellationToken cancellationToken)
    {
        if (KeepsPieces(source, kept))
            return VideoEncoding.AnnexB(source.Video.CodecName) is not null && source.Mkv.Tracks.Count(track => track.Type == "video") == 1
                ? await RenderPiecesAsync(source, kept, output, scratch, progress, cancellationToken)
                : await RenderCopiedPictureAsync(source, kept, output, scratch, progress, cancellationToken);
        var plan = kept[0];
        var arguments = new List<string> { "--no-date", "-o", output };
        if (plan.ActualStart > TimeSpan.Zero || plan.ActualEnd < source.VideoEnd - CutPlanner.Epsilon)
            arguments.AddRange(["--split", "parts:" + PartRange(source, plan)]);
        arguments.AddRange(SourceOptions(source));
        arguments.Add(source.Path);
        await commands.MkvMergeAsync(arguments, progress, cancellationToken);
        return new CutOutput([TimeSpan.Zero], plan.Duration);
    }

    /// <summary>Whether rendering <paramref name="kept"/> keeps its pieces on disk until the output is written.</summary>
    public static bool KeepsPieces(EditSource source, IReadOnlyList<CutPlan> kept) =>
        kept.Count > 1 || source.HasFlacSound || kept.Any(plan => !plan.IsLossless);

    /// <summary>For a codec without raw pieces (MPEG-2, DV), or more than one video track: copies only the picture of one or
    /// two ranges, joins it, and lays the other tracks along it. mkvmerge would append whole parts after their longest
    /// track, so a subtitle or sound outlasting the first part would leave a hole in the picture.</summary>
    private async Task<CutOutput> RenderCopiedPictureAsync(EditSource source, IReadOnlyList<CutPlan> kept, string output, string scratch,
        Action<double> progress, CancellationToken cancellationToken)
    {
        var parts = new List<EditSource>();
        foreach (var (plan, index) in kept.Select((plan, index) => (plan, index)))
        {
            var part = Path.Combine(scratch, $"kept-{index}.mkv");
            await commands.MkvMergeAsync(["--no-date", "-o", part, "--split", "parts:" + PartRange(source, plan),
                "-A", "-S", "-B", "-M", "--no-chapters", "--no-global-tags", source.Path],
                local => progress((index + local) / kept.Count * 0.4), cancellationToken);
            parts.Add(await probe.ProbeAsync(part, cancellationToken));
        }
        // mkvmerge starts a part at zero, except one from the first keyframe, which keeps the source's times. An open-GOP
        // keyframe comes after its leading pictures, so the sound waits for it.
        var key = await FirstKeyAsync(parts[0], TimeSpan.Zero, cancellationToken);
        var sourceKey = await FirstKeyAsync(source, kept[0].ActualStart, cancellationToken);
        var keepsTimes = (key - sourceKey).Duration() <= CutPlanner.Epsilon;
        var shift = keepsTimes ? kept[0].ActualStart : TimeSpan.Zero;
        var lead = keepsTimes ? TimeSpan.Zero : key - (sourceKey - kept[0].ActualStart);
        var picture = parts[0].Path;
        var spans = new List<TrackSpan> { Span(source, kept[0], lead) };
        var duration = kept[0].Duration;
        if (parts.Count > 1)
        {
            picture = Path.Combine(scratch, "kept.mkv");
            var joined = await merges.AppendAsync(parts, picture, local => progress(0.4 + local * 0.3), cancellationToken)
                ?? throw new InvalidDataException("The footage around the removed range could not be joined.");
            // Where the second part's keyframe really is, which a variable frame rate can move from the planned time.
            var join = joined.Joins[0] - shift;
            foreach (var part in parts) ScratchFiles.TryDelete(part.Path);
            spans = [new TrackSpan(kept[0].ActualStart, kept[0].ActualStart + join - lead, lead), Span(source, kept[1], join)];
            duration = join + kept[1].Duration;
        }
        var others = await _otherTracks.CopyAsync(source, spans, scratch, cancellationToken);
        var sync = shift == TimeSpan.Zero ? [] : parts[0].Mkv.Tracks.SelectMany(track => new[] { "--sync",
            string.Create(CultureInfo.InvariantCulture, $"{track.Id}:{-(long)Math.Round(shift.TotalMilliseconds)}") });
        await commands.MkvMergeAsync([.. MediaCommands.JoinedOutput, output, .. sync, "--no-chapters", picture, .. others],
            local => progress(0.7 + local * 0.3), cancellationToken);
        ScratchFiles.TryDelete(picture);
        return new CutOutput(spans.Select(span => span.Offset).ToArray(), duration);
    }

    private async Task<TimeSpan> FirstKeyAsync(EditSource source, TimeSpan from, CancellationToken cancellationToken) =>
        CutPlanner.KeyAtOrAfter(await PacketsAroundAsync(source, from, cancellationToken), from) ?? from;

    /// <summary>Writes the two parts to <paramref name="first"/> and <paramref name="second"/>.</summary>
    public async Task RenderSplitAsync(EditSource source, TimeSpan position, string first, string second, string scratch,
        Action<double> progress, CancellationToken cancellationToken)
    {
        if (source.HasFlacSound)
        {
            CutPlan Part(TimeSpan start, TimeSpan end) => new(start, end, [new CutPiece(PieceKind.Copy, start, end)], "");
            await RenderAsync(source, [Part(source.Timeline.StartTime, position)], first, scratch, local => progress(local / 2), cancellationToken);
            await RenderAsync(source, [Part(position, source.VideoEnd)], second, scratch, local => progress(0.5 + local / 2), cancellationToken);
            return;
        }
        var pattern = Path.Combine(scratch, "split-%d.mkv");
        await commands.MkvMergeAsync(["--no-date", "-o", pattern, "--split", "timestamps:" + SplitTime(position), .. SourceOptions(source), source.Path],
            progress, cancellationToken);
        var parts = new[] { Path.Combine(scratch, "split-1.mkv"), Path.Combine(scratch, "split-2.mkv") };
        if (!parts.All(File.Exists) || File.Exists(Path.Combine(scratch, "split-3.mkv")))
            throw new InvalidDataException("The video could not be split into exactly two parts.");
        File.Move(parts[0], first);
        File.Move(parts[1], second);
    }

    /// <summary>Global tags, chapters and this app's attachments are rewritten after muxing, so they are left out;
    /// tracks, their tags and other attachments are kept.</summary>
    public static IEnumerable<string> SourceOptions(EditSource source)
    {
        yield return "--no-global-tags";
        yield return "--no-chapters";
        if (source.Mkv.AppAttachmentIds.Count == 0) yield break;
        yield return "--attachments";
        yield return "!" + string.Join(',', source.Mkv.AppAttachmentIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Re-encodes the frames next to each frame-accurate cut, copies the GOPs between them, and joins the pieces as
    /// raw (Annex-B) video so each piece carries its own parameter sets. Raw video has no timestamps; mkvmerge gets the
    /// source's own presentation times, so variable frame rates and dropped frames stay in sync.</summary>
    private async Task<CutOutput> RenderPiecesAsync(EditSource source, IReadOnlyList<CutPlan> kept, string output, string scratch, Action<double> progress,
        CancellationToken cancellationToken)
    {
        var (bitstreamFilter, rawFormat) = VideoEncoding.AnnexB(source.Video.CodecName)!.Value;
        var frameTimes = new List<TimeSpan>();
        var offsets = new List<TimeSpan>();
        var offset = TimeSpan.Zero;
        var duration = CutPlan.TotalDuration(kept);
        var total = (double)duration.Ticks;
        var done = 0d;
        void Step(TimeSpan length, double local) => progress(Math.Clamp((done + length.Ticks * local) / total * 0.8, 0, 0.8));

        var pieces = new List<string>();
        foreach (var plan in kept)
        {
            offsets.Add(offset);
            var shift = plan.ActualStart - offset;
            foreach (var piece in plan.Pieces)
            {
                var length = piece.End - piece.Start;
                var path = Path.Combine(scratch, $"piece-{pieces.Count}.{rawFormat}");
                TimeSpan[] frames;
                long written;
                if (piece.Kind == PieceKind.Encode)
                {
                    // ffprobe stops at the first packet past the interval in decode order, so read a margin for reordered frames.
                    frames = (await probe.ReadPacketsAsync(source.Path, piece.Start, length + SearchRadius, cancellationToken)).Select(packet => packet.Pts)
                        .Where(pts => pts >= piece.Start - CutPlanner.Epsilon && pts < piece.End - CutPlanner.Epsilon).ToArray();
                    written = await commands.FfmpegAsync(["-noautorotate", "-ss", source.Timeline.Seek(piece.Start - HalfMillisecond), "-i", source.Path,
                        "-map", "0:v:0", "-an", "-sn", "-dn", "-t", MediaProbe.Seconds(length), "-frames:v", frames.Length.ToString(CultureInfo.InvariantCulture), "-fps_mode", "passthrough",
                        .. VideoEncoding.MatchingVideoArguments(source.Video)!, "-f", rawFormat, path], length, local => Step(length, local), cancellationToken);
                }
                else
                {
                    var copy = Path.Combine(scratch, $"piece-{pieces.Count}.mkv");
                    await commands.MkvMergeAsync(["--no-date", "-o", copy,
                        "--split", "parts:" + SplitTime(piece.Start) + "-" + EndTime(source, piece.End),
                        "-A", "-S", "-B", "-M", "-T", "--no-chapters", "--no-global-tags", "-d", source.VideoTrack.Id.ToString(CultureInfo.InvariantCulture), source.Path],
                        local => Step(length, local / 2), cancellationToken);
                    // An open-GOP keyframe's leading pictures need frames the cut leaves out, so they are left out too.
                    var packets = await probe.ReadPacketsAsync(copy, TimeSpan.Zero, null, cancellationToken);
                    var key = packets.First(packet => packet.IsKey).Pts;
                    var sourceKey = await FirstKeyAsync(source, piece.Start, cancellationToken);
                    frames = packets.Where(packet => packet.Pts >= key).Select(packet => packet.Pts - key + sourceKey).ToArray();
                    written = await commands.FfmpegAsync(["-i", copy, "-map", "0:v:0", "-c", "copy",
                        "-bsf:v", "noise=drop='lt(pts\\,startpts)'," + bitstreamFilter, "-f", rawFormat, path],
                        length, local => Step(length, 0.5 + local / 2), cancellationToken);
                    File.Delete(copy);
                }
                if (written != frames.Length)
                    throw new InvalidDataException($"A cut piece has {written} frames; the source has {frames.Length} there.");
                frameTimes.AddRange(frames.Select(pts => pts - shift));
                pieces.Add(path);
                done += length.Ticks;
            }
            offset += plan.Duration;
        }

        var timestamps = Path.Combine(scratch, "timestamps.txt");
        await TimestampFile.WriteAsync(timestamps, frameTimes, cancellationToken);
        var others = await _otherTracks.CopyAsync(source, kept.Zip(offsets, (plan, start) => Span(source, plan, start)).ToArray(), scratch, cancellationToken);
        await commands.MkvMergeAsync([.. MediaCommands.JoinedOutput, output, .. source.VideoTrack.HeaderArguments(0), "--timestamps", "0:" + timestamps,
            .. await VideoEncoding.JoinRawAsync(source.Video.CodecName, pieces, scratch, cancellationToken), .. others], local => progress(0.8 + local * 0.2), cancellationToken);
        await commands.SetVideoHeaderAsync(output, source.VideoTrack.DefaultDurationNanoseconds, source.Video.IsProgressive, cancellationToken);
        await probe.EnsureFrameCountAsync(output, frameTimes.Count, cancellationToken);
        return new CutOutput(offsets, duration);
    }

    private static TrackSpan Span(EditSource source, CutPlan plan, TimeSpan offset) =>
        new(plan.ActualStart, plan.ActualEnd >= source.VideoEnd - CutPlanner.Epsilon ? null : plan.ActualEnd, offset);

    private async Task<IReadOnlyList<VideoPacket>> PacketsAroundAsync(EditSource source, TimeSpan time, CancellationToken cancellationToken)
    {
        var packets = await probe.ReadPacketsAsync(source.Path, time - SearchRadius, SearchRadius * 2, cancellationToken);
        if (CutPlanner.KeyAtOrAfter(packets, time) is null && time + SearchRadius < source.VideoEnd)
            packets = await probe.ReadPacketsAsync(source.Path, time - SearchRadius, WideSearch, cancellationToken);
        if (CutPlanner.KeyAtOrAfter(packets, time) is null && time + WideSearch < source.VideoEnd)
            packets = await probe.ReadPacketsAsync(source.Path, time - SearchRadius, null, cancellationToken);
        if (CutPlanner.KeyAtOrBefore(packets, time) is null && time > SearchRadius)
            packets = [.. await probe.ReadPacketsAsync(source.Path, time - WideSearch, WideSearch, cancellationToken), .. packets];
        return packets.DistinctBy(packet => packet.Pts).OrderBy(packet => packet.Pts).ToArray();
    }

    /// <summary>Why a frame-accurate cut is unsafe for this source, judged from its stream parameters, or null.</summary>
    private async Task<string?> PreciseIneligibilityAsync(EditSource source)
    {
        const string prefix = "Frame-accurate cutting is unavailable for this video";
        if (VideoEncoding.AnnexB(source.Video.CodecName) is null) return $"{prefix} ({source.Video.CodecName} video).";
        if (source.Mkv.Tracks.Count(track => track.Type == "video") != 1) return $"{prefix} (more than one video track).";
        if (!source.Video.IsProgressive) return $"{prefix} (interlaced or unknown field order).";
        if (VideoEncoding.MatchingVideoArguments(source.Video) is null) return $"{prefix} ({source.Video.Profile} {source.Video.PixelFormat}).";
        if (UnusualTrack(source) is { } unusual) return $"{prefix} ({unusual}).";
        if (!await VideoEncoding.CanEncodeAsync(tools, process, source.Video.CodecName)) return $"{prefix} (no {source.Video.CodecName} encoder).";
        return null;
    }

    /// <summary>A track that <see cref="OtherTracks"/> cannot copy intact: ffmpeg does not read it, or its packets lack
    /// times of their own. Such videos are only cut whole, by mkvmerge at keyframes. None is common in home videos.</summary>
    private static string? UnusualTrack(EditSource source) => source.Mkv.Tracks.Select(track => track.CodecId switch
    {
        "A_ALAC" => "ALAC sound",
        "A_TTA1" => "TTA sound",
        "A_WAVPACK4" => "WavPack sound",
        "S_HDMV/PGS" or "S_DVBSUB" => "image subtitles",
        "S_TEXT/WEBVTT" => "WebVTT subtitles",
        _ => null,
    }).FirstOrDefault(name => name is not null);

    /// <summary>Copied pieces must start on, and end before, IDR frames: an open-GOP keyframe's leading pictures
    /// reference frames that the cut removes.</summary>
    private async Task<string?> OpenGopReasonAsync(EditSource source, CutPlan plan, CancellationToken cancellationToken)
    {
        var lengthSize = NalUnits.LengthSize(source.VideoTrack.CodecPrivate, source.Video.CodecName);
        var keyframes = plan.Pieces.Where(piece => piece.Kind == PieceKind.Copy)
            .SelectMany(piece => new[] { piece.Start, piece.End }).Where(time => time < source.VideoEnd - CutPlanner.Epsilon).Distinct();
        foreach (var keyframe in keyframes)
        {
            var packet = await probe.ReadPacketAsync(source.Path, keyframe, cancellationToken);
            if (packet is not { } read || (read.Pts - keyframe).Duration() > CutPlanner.Epsilon ||
                !NalUnits.StartsWithIdr(read.Data, lengthSize, source.Video.CodecName))
                return "Frame-accurate cutting is unavailable for this video (open-GOP keyframes).";
        }
        return null;
    }

    /// <summary>mkvmerge splits at the first keyframe at or after the given time; one millisecond early selects
    /// exactly the keyframe at <paramref name="keyframe"/> despite timestamp rounding.</summary>
    private static string SplitTime(TimeSpan keyframe) =>
        MediaProbe.Seconds(keyframe > CutPlanner.Epsilon ? keyframe - CutPlanner.Epsilon : TimeSpan.Zero) + "s";

    private static string PartRange(EditSource source, CutPlan plan) => SplitTime(plan.ActualStart) + "-" + EndTime(source, plan.ActualEnd);

    private static string EndTime(EditSource source, TimeSpan end) =>
        end >= source.VideoEnd - CutPlanner.Epsilon ? "" : SplitTime(end);
}
