using System.Diagnostics;
using System.Security.Cryptography;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Infrastructure.Editing;

namespace HomeVideoLibrary.Infrastructure;

/// <summary>Creates new videos from library MKVs by stream copy wherever possible; sources are always read-only.
/// every track and foreign attachment is kept; this app's metadata is rewritten on the new timeline.</summary>
public sealed class ClipEditingService : IClipEditingService
{
    private const double MetadataReadWeight = 2, RenderWeight = 80, FinishWeight = 15, PublishWeight = 3;
    private const int MaxThumbnails = 20;
    private readonly LibraryCatalog _catalog;
    private readonly IVideoMetadataService _metadata;
    private readonly IMatroskaFileEditor _editor;
    private readonly MediaProbe _probe;
    private readonly MediaValidator _validator;
    private readonly CutEditor _cuts;
    private readonly MergeEditor _merges;
    private readonly MediaTools _tools;
    private readonly MediaProcess _process = new();

    public ClipEditingService(LibraryCatalog catalog, MediaTools tools, IVideoMetadataService? metadataService = null,
        IMatroskaFileEditor? fileEditor = null)
    {
        _catalog = catalog;
        _tools = tools;
        var matroska = new MatroskaMetadataService(catalog, tools);
        _metadata = metadataService ?? matroska;
        _editor = fileEditor ?? metadataService as IMatroskaFileEditor ?? matroska;
        _probe = new MediaProbe(tools, _process);
        var commands = new MediaCommands(tools, _process);
        _validator = new MediaValidator(tools, _process);
        _merges = new MergeEditor(tools, _process, _probe, commands);
        _cuts = new CutEditor(tools, _process, _probe, commands, _merges);
    }

    public async Task<ClipCutPlan> PlanTrimAsync(LibraryVideo source, TimeSpan start, TimeSpan end, ClipCutMode mode = ClipCutMode.Precise,
        CancellationToken cancellationToken = default)
    {
        var probe = await ProbeAsync(source, cancellationToken);
        var range = probe.ResolveRange(start, end);
        return (await _cuts.PlanTrimAsync(probe, range.Start, range.End, mode, cancellationToken)).ToPublic();
    }

    public async Task<ClipRemovalPlan> PlanRemovalAsync(LibraryVideo source, TimeSpan start, TimeSpan end, ClipCutMode mode = ClipCutMode.Precise,
        CancellationToken cancellationToken = default)
    {
        var probe = await ProbeAsync(source, cancellationToken);
        return (await _cuts.PlanRemovalAsync(probe, probe.ResolveRemoval(start, end), mode, cancellationToken)).ToPublic();
    }

    public async Task<ClipCutPlan> PlanSplitAsync(LibraryVideo source, TimeSpan position, CancellationToken cancellationToken = default)
    {
        var probe = await ProbeAsync(source, cancellationToken);
        var split = await PlanSplitAsync(probe, position, cancellationToken);
        var note = (split - position).Duration() <= CutPlanner.Epsilon
            ? "Lossless copy; the split falls on a keyframe."
            : $"Lossless copy; the split snaps to the keyframe at {Timecode.Format(split)}.";
        return new ClipCutPlan(split, probe.VideoEnd, true, note);
    }

    public async Task<ClipMergePlan> PlanMergeAsync(IReadOnlyList<LibraryVideo> sources, CancellationToken cancellationToken = default) =>
        (await PlanMergeCoreAsync(sources, cancellationToken)).ToPublic();

    public async Task<IReadOnlyList<LibraryVideo>> TrimAsync(LibraryVideo source, TimeSpan start, TimeSpan end, string title,
        IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default, ClipCutMode mode = ClipCutMode.Precise)
    {
        var probe = await ProbeAsync(source, cancellationToken);
        var range = probe.ResolveRange(start, end);
        return await CutAsync(source, probe, TitleOrDefault(title, BaseName(source) + " · trim"), "Copying the trimmed range",
            async cutMode => [await _cuts.PlanTrimAsync(probe, range.Start, range.End, cutMode, cancellationToken)], mode, progress, cancellationToken);
    }

    public async Task<IReadOnlyList<LibraryVideo>> RemoveAsync(LibraryVideo source, TimeSpan start, TimeSpan end, string title,
        IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default, ClipCutMode mode = ClipCutMode.Precise)
    {
        var probe = await ProbeAsync(source, cancellationToken);
        var kept = probe.ResolveRemoval(start, end);
        return await CutAsync(source, probe, TitleOrDefault(title, BaseName(source) + " · edited"), "Copying what is kept",
            async cutMode => (await _cuts.PlanRemovalAsync(probe, kept, cutMode, cancellationToken)).Kept, mode, progress, cancellationToken);
    }

    /// <summary>Saves the planned ranges of one source as one new video. A frame-accurate cut that cannot be rendered, or
    /// whose result fails validation, is planned and rendered again with keyframe cuts.</summary>
    private Task<IReadOnlyList<LibraryVideo>> CutAsync(LibraryVideo source, EditSource probe, string name, string copyStage,
        Func<ClipCutMode, Task<IReadOnlyList<CutPlan>>> planAsync, ClipCutMode mode, IProgress<ClipEditProgress>? progress, CancellationToken cancellationToken) =>
        ExecuteAsync([source], progress, async (scratch, report) =>
        {
            var tracks = probe.Mkv.Tracks.Select(track => track.Expected).ToArray();
            async Task<RenderedOutput> RenderAsync(IReadOnlyList<CutPlan> kept)
            {
                var staged = Path.Combine(scratch, kept.All(plan => plan.IsLossless) ? "cut.mkv" : "cut-precise.mkv");
                var output = await _cuts.RenderAsync(probe, kept, staged, scratch, local => report.Report(local), cancellationToken);
                var segments = kept.Zip(output.Offsets, (plan, offset) =>
                    new Segment(source, probe.Timeline.StartTime, plan.ActualStart, plan.ActualEnd, offset)).ToArray();
                return new RenderedOutput(name, staged, segments, output.Duration, tracks, CutBoundaries(probe.Path, kept, output), IsMerge: false);
            }
            async Task<RenderedOutput> RenderFastAsync()
            {
                IReadOnlyList<CutPlan> fast;
                try { fast = await planAsync(ClipCutMode.Fast); }
                catch (ClipRangeException exception)
                {
                    throw new InvalidDataException("This range could not be cut at the exact frames, and it is too short for keyframe cuts. Mark a longer range.", exception);
                }
                return await RenderAsync(fast);
            }

            var kept = await planAsync(mode);
            var isLossless = kept.All(plan => plan.IsLossless);
            EnsureFreeSpace(scratch, probe, CutPlan.TotalDuration(kept), CutEditor.KeepsPieces(probe, kept) ? 2.2 : 1.1);
            report.Begin(isLossless ? copyStage : "Cutting at the exact frames", RenderWeight);
            if (isLossless) return [await RenderAsync(kept)];
            try { return [await RenderAsync(kept) with { Fallback = RenderFastAsync }]; }
            catch (InvalidDataException exception)
            {
                Trace.TraceWarning($"Frame-accurate cut of {probe.Path} failed; using keyframes. {exception}");
                report.Warn(RenderedOutput.FallbackWarning);
                return [await RenderFastAsync()];
            }
        }, cancellationToken);

    /// <summary>The output's start and end, the seams between copied and re-encoded pieces, and where kept ranges meet.</summary>
    private static IReadOnlyList<EditBoundary> CutBoundaries(string path, IReadOnlyList<CutPlan> kept, CutOutput output)
    {
        var radius = MediaValidator.BoundaryRadius;
        var boundaries = new List<EditBoundary> { Start(path, kept[0].ActualStart) };
        foreach (var (plan, index) in kept.Select((plan, index) => (plan, index)))
        {
            var offset = output.Offsets[index];
            if (index > 0)
                boundaries.Add(new EditBoundary(offset, [new DecodeWindow(path, kept[index - 1].ActualEnd - radius, radius), new DecodeWindow(path, plan.ActualStart, radius)]));
            boundaries.AddRange(plan.Boundaries(path).Select(seam => seam with { Position = offset + seam.Position }));
        }
        boundaries.Add(End(output.Duration, path, kept[^1].ActualEnd));
        return boundaries;
    }

    public async Task<IReadOnlyList<LibraryVideo>> SplitAsync(LibraryVideo source, TimeSpan position, string title,
        IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var probe = await ProbeAsync(source, cancellationToken);
        var split = await PlanSplitAsync(probe, position, cancellationToken);
        var name = TitleOrDefault(title, BaseName(source));
        return await ExecuteAsync([source], progress, async (scratch, report) =>
        {
            EnsureFreeSpace(scratch, probe, probe.VideoEnd, probe.HasFlacSound ? 2.2 : 1.1);
            var first = Path.Combine(scratch, "part-1.mkv");
            var second = Path.Combine(scratch, "part-2.mkv");
            report.Begin("Splitting at a keyframe", RenderWeight);
            await _cuts.RenderSplitAsync(probe, split, first, second, scratch, local => report.Report(local), cancellationToken);
            var tracks = probe.Mkv.Tracks.Select(track => track.Expected).ToArray();
            var origin = probe.Timeline.StartTime;
            return [new RenderedOutput(name + " · part 1", first, [new Segment(source, origin, origin, split, TimeSpan.Zero)], split - origin, tracks,
                    [Start(probe.Path, origin), End(split - origin, probe.Path, split)], false),
                new RenderedOutput(name + " · part 2", second, [new Segment(source, origin, split, probe.VideoEnd, TimeSpan.Zero)], probe.VideoEnd - split, tracks,
                    [Start(probe.Path, split), End(probe.VideoEnd - split, probe.Path, probe.VideoEnd)], false)];
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<LibraryVideo>> MergeAsync(IReadOnlyList<LibraryVideo> sources, string title,
        IProgress<ClipEditProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var plan = await PlanMergeCoreAsync(sources, cancellationToken);
        var name = TitleOrDefault(title, "Merged home video");
        return await ExecuteAsync(sources, progress, async (scratch, report) =>
        {
            var staged = Path.Combine(scratch, "merge.mkv");
            var clips = plan.Clips.Select(clip => clip.Source).ToArray();
            ScratchFiles.EnsureFreeSpace(scratch, (long)(clips.Sum(clip => new FileInfo(clip.Path).Length) * (plan.ExpectAppend ? 1.1 : 2.2)));
            MergeOutput? output = null;
            if (plan.TryAppend)
            {
                report.Begin("Joining the clips without re-encoding", RenderWeight);
                output = await _merges.AppendAsync(clips, staged, local => report.Report(local), cancellationToken);
                if (output is null) Trace.TraceWarning("mkvmerge refused to append the merge sources; joining them as raw streams instead.");
            }
            if (output is null)
            {
                report.Begin(plan.Clips.Any(clip => clip.IsReencoded) ? "Re-encoding clips that do not match" : "Joining the clips", RenderWeight);
                output = await _merges.CompositeAsync(plan, staged, scratch, local => report.Report(local), cancellationToken);
                if (plan.CompositeNote != MergePlan.LosslessNote) report.Warn(plan.CompositeNote);
            }
            var offsets = new[] { TimeSpan.Zero }.Concat(output.Joins).ToArray();
            var segments = clips.Select((clip, index) =>
                new Segment(sources[index], clip.Timeline.StartTime, clip.Timeline.StartTime, clip.VideoEnd, offsets[index])).ToArray();
            var radius = MediaValidator.BoundaryRadius;
            var joins = output.Joins.Select((join, index) => new EditBoundary(join,
                [new DecodeWindow(clips[index].Path, clips[index].VideoEnd - radius, radius),
                    new DecodeWindow(clips[index + 1].Path, clips[index + 1].Timeline.StartTime, radius)]));
            var tracks = output.IsAppend ? clips[0].Mkv.Tracks.Select(track => track.Expected).ToArray() : plan.CompositeTracks;
            var planned = output.IsAppend ? offsets[^1] + clips[^1].VideoEnd - clips[^1].Timeline.StartTime : output.Duration;
            return [new RenderedOutput(name, staged, segments, planned, tracks,
                [Start(clips[0].Path, clips[0].Timeline.StartTime), .. joins, End(planned, clips[^1].Path, clips[^1].VideoEnd)], IsMerge: true)];
        }, cancellationToken);
    }

    private async Task<TimeSpan> PlanSplitAsync(EditSource probe, TimeSpan position, CancellationToken cancellationToken)
    {
        probe.ResolveRange(TimeSpan.Zero, position);
        probe.ResolveRange(position, probe.VideoEnd);
        return await _cuts.PlanSplitAsync(probe, position, cancellationToken);
    }

    private async Task<MergePlan> PlanMergeCoreAsync(IReadOnlyList<LibraryVideo> sources, CancellationToken cancellationToken)
    {
        if (sources.Count < 2) throw new ArgumentException("Select at least two videos to merge.", nameof(sources));
        var probes = new List<EditSource>();
        foreach (var source in sources) probes.Add(await ProbeAsync(source, cancellationToken));
        return MergePlanner.Plan(probes, await VideoEncoding.CanEncodeAsync(_tools, _process, "hevc"));
    }

    /// <summary>Renders into a private scratch directory, validates each output once (re-rendering a smart cut that
    /// fails as a keyframe trim), writes its metadata, then publishes every output in one catalog transaction, or none.</summary>
    private async Task<IReadOnlyList<LibraryVideo>> ExecuteAsync(IReadOnlyList<LibraryVideo> sources, IProgress<ClipEditProgress>? progress,
        Func<string, EditProgress, Task<IReadOnlyList<RenderedOutput>>> render, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scratch = Path.Combine(_catalog.Paths.ScratchDirectory, "edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var report = new EditProgress(progress, MetadataReadWeight + RenderWeight + FinishWeight + PublishWeight);
        try
        {
            report.Begin("Reading descriptions, chapters and thumbnails", MetadataReadWeight, determinate: false);
            var metadata = new Dictionary<string, VideoMetadata>();
            foreach (var source in sources.DistinctBy(source => source.RelativePath))
                metadata[source.RelativePath] = await ReadSourceMetadataAsync(source, report, cancellationToken);

            var prepared = new List<(LibraryVideo Video, string Staged)>();
            var outputs = await render(scratch, report);
            foreach (var rendered in outputs)
            {
                report.Begin("Checking the new video", FinishWeight / outputs.Count * 2 / 3, determinate: false);
                var output = await ValidateAsync(rendered, report, cancellationToken);
                report.Begin("Writing descriptions, chapters and thumbnails", FinishWeight / outputs.Count / 3, determinate: false);
                var timeline = await _probe.ReadTimelineAsync(output.StagedPath, cancellationToken);
                // Timestamps are whole milliseconds, so the file can end just before the plan, and chapters must not pass its end.
                var length = timeline.ContainerEnd - timeline.StartTime;
                var content = MapMetadata(length < output.Duration ? output with { Duration = length } : output, metadata);
                await _editor.WriteStagedAsync(output.StagedPath, content, cancellationToken: cancellationToken);
                var id = Guid.NewGuid();
                var staged = Path.Combine(scratch, LibraryPublisher.StagedName(id));
                File.Move(output.StagedPath, staged);
                prepared.Add((new LibraryVideo(id, LibraryPaths.VideoRelativePath(id), output.Title, timeline.VideoEnd - timeline.StartTime,
                    DateTimeOffset.UtcNow, content.RecordedAt ?? output.Segments[0].Source.RecordedAt)
                {
                    Title = content.Title,
                    Description = content.Description,
                }, staged));
            }

            report.Begin("Publishing the new videos", PublishWeight, determinate: false);
            if ((await LibraryPublisher.PublishAsync(_catalog, prepared, cancellationToken)).Unfinished.Count > 0)
                report.Warn(PublishResult.UnfinishedNotice);
            report.Complete("Saved new videos; originals unchanged");
            return prepared.Select(item => item.Video).ToArray();
        }
        finally { ScratchFiles.TryDeleteDirectory(scratch); }
    }

    private async Task<RenderedOutput> ValidateAsync(RenderedOutput output, EditProgress report, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> warnings;
        try { warnings = await _validator.ValidateStructureAsync(output.StagedPath, output.Tracks, output.Duration, output.Boundaries, cancellationToken); }
        catch (InvalidDataException exception) when (output.Fallback is { } fallback)
        {
            Trace.TraceWarning($"{output.StagedPath} failed validation; rendering it with keyframe cuts instead. {exception}");
            ScratchFiles.TryDelete(output.StagedPath);
            output = await fallback();
            report.Warn(RenderedOutput.FallbackWarning);
            warnings = await _validator.ValidateStructureAsync(output.StagedPath, output.Tracks, output.Duration, output.Boundaries, cancellationToken);
        }
        foreach (var warning in warnings) report.Warn(warning);
        return output;
    }

    private async Task<VideoMetadata> ReadSourceMetadataAsync(LibraryVideo source, EditProgress report, CancellationToken cancellationToken)
    {
        try { return await _metadata.ReadAsync(source, cancellationToken); }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            Trace.TraceWarning($"Reading {source.RelativePath} for an edit failed; using its text metadata only. {exception}");
            var text = await _editor.ReadTextAsync(_catalog.GetVideoPath(source.RelativePath), cancellationToken);
            report.Warn($"Thumbnails of \"{source.DisplayName}\" could not be read and were left out.");
            return text.Metadata;
        }
    }

    /// <summary>Carries each source's descriptions, chapters and thumbnails onto the output timeline, using the actual
    /// (keyframe-snapped) ranges. Each merged clip that lacks a chapter at its start gets one named after it, and
    /// thumbnails are taken from every clip in turn. The recorded date is written only when the first source states
    /// one (a reader's fallback such as the muxing date is not a recording date), and moves with a trim's start only
    /// when it includes a time of day.</summary>
    private static VideoMetadata MapMetadata(RenderedOutput output, IReadOnlyDictionary<string, VideoMetadata> metadata)
    {
        var chapters = new List<VideoChapter>();
        var thumbnailsBySegment = new List<Queue<VideoThumbnail>>();
        var uids = new HashSet<ulong>();
        var continuing = new Dictionary<VideoChapter, int>(ReferenceEqualityComparer.Instance);
        ulong UniqueUid(ulong uid)
        {
            while (uid == 0 || !uids.Add(uid)) uid = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
            return uid;
        }
        for (var index = 0; index < output.Segments.Count; index++)
        {
            var segment = output.Segments[index];
            var next = index + 1 < output.Segments.Count ? output.Segments[index + 1].Offset : output.Duration;
            var source = metadata[segment.Source.RelativePath];
            var ordered = source.Chapters.OrderBy(chapter => chapter.Position).ToArray();
            foreach (var chapter in ordered)
            {
                if (chapter.IsMoment)
                {
                    if (chapter.Position < segment.Start || chapter.Position >= segment.End) continue;
                    var point = segment.ToOutput(chapter.Position);
                    if (point < next) chapters.Add(chapter with { Uid = UniqueUid(chapter.Uid), Position = point, End = point });
                }
                else
                {
                    var start = chapter.Position > segment.Start ? chapter.Position : segment.Start;
                    var end = chapter.End < segment.End ? chapter.End : segment.End;
                    var position = segment.ToOutput(start);
                    var mappedEnd = TimeSpan.FromTicks(Math.Min(segment.ToOutput(end).Ticks, next.Ticks));
                    if (end <= start || mappedEnd <= position) continue;
                    // A chapter with its middle removed stays one chapter.
                    if (!output.IsMerge && continuing.TryGetValue(chapter, out var earlier))
                    {
                        chapters[earlier] = chapters[earlier] with { End = mappedEnd };
                        continue;
                    }
                    continuing[chapter] = chapters.Count;
                    chapters.Add(chapter with { Uid = UniqueUid(chapter.Uid), Position = position, End = mappedEnd });
                }
            }
            if (output.IsMerge && !chapters.Any(c => !c.IsMoment && c.Position == segment.Offset))
            {
                var end = chapters.Where(c => !c.IsMoment && c.Position > segment.Offset && c.Position < next)
                    .Select(c => c.Position).DefaultIfEmpty(next).Min();
                if (end > segment.Offset) chapters.Add(new VideoChapter(UniqueUid(0), segment.Offset,
                    source.Title.Length > 0 ? source.Title : segment.Source.DisplayName, "", []) { End = end });
            }
            thumbnailsBySegment.Add(new Queue<VideoThumbnail>(source.Thumbnails.OrderBy(thumbnail => thumbnail.Position)
                .Where(thumbnail => thumbnail.Position >= segment.Start && thumbnail.Position < segment.End && segment.ToOutput(thumbnail.Position) < next)
                .Select(thumbnail => thumbnail with { Id = Guid.NewGuid(), Position = segment.ToOutput(thumbnail.Position) })));
        }
        var thumbnails = new List<VideoThumbnail>();
        while (thumbnails.Count < MaxThumbnails && thumbnailsBySegment.Any(queue => queue.Count > 0))
            foreach (var queue in thumbnailsBySegment.Where(queue => queue.Count > 0))
                if (thumbnails.Count < MaxThumbnails) thumbnails.Add(queue.Dequeue());

        var contents = output.Segments.Select(segment => metadata[segment.Source.RelativePath]).DistinctBy(content => content).ToArray();
        var firstSegment = output.Segments[0];
        var first = metadata[firstSegment.Source.RelativePath];
        var shift = firstSegment.Start - firstSegment.Origin;
        DateTimeOffset? recordedAt = null;
        var recordedAtText = "";
        if (first.RecordedAtText.Trim().Length > 0 && first.RecordedAt is { } recorded)
            (recordedAt, recordedAtText) = shift > TimeSpan.Zero && RecordedDate.HasTimeOfDay(first.RecordedAtText)
                ? (recorded + shift, "") : (recorded, first.RecordedAtText);
        return new VideoMetadata(output.Title,
            string.Join("\n", contents.Select(content => content.Description).Where(description => description.Length > 0)),
            MetadataText.NormalizeTags(contents.SelectMany(content => content.Tags)), recordedAt,
            chapters.OrderBy(chapter => chapter.Position).ToArray(), thumbnails.OrderBy(thumbnail => thumbnail.Position).ToArray())
        {
            RecordedAtText = recordedAtText,
        };
    }

    private async Task<EditSource> ProbeAsync(LibraryVideo source, CancellationToken cancellationToken) =>
        await _probe.ProbeAsync(_catalog.GetVideoPath(source.RelativePath), cancellationToken);

    private static void EnsureFreeSpace(string scratch, EditSource source, TimeSpan length, double factor)
    {
        var bytes = new FileInfo(source.Path).Length * Math.Min(1, length.Ticks / (double)Math.Max(1, source.VideoEnd.Ticks));
        ScratchFiles.EnsureFreeSpace(scratch, (long)(bytes * factor));
    }

    /// <summary>The output's start, which shows the source from <paramref name="sourceStart"/>.</summary>
    private static EditBoundary Start(string sourcePath, TimeSpan sourceStart) =>
        new(TimeSpan.Zero, [new DecodeWindow(sourcePath, sourceStart, MediaValidator.BoundaryRadius)]);

    /// <summary>The output's end at <paramref name="length"/>, which shows the source up to <paramref name="sourceEnd"/>.</summary>
    private static EditBoundary End(TimeSpan length, string sourcePath, TimeSpan sourceEnd) =>
        new(length, [new DecodeWindow(sourcePath, sourceEnd - MediaValidator.BoundaryRadius, MediaValidator.BoundaryRadius)]);

    private static string TitleOrDefault(string title, string fallback) => string.IsNullOrWhiteSpace(title) ? fallback : title.Trim();

    /// <summary>What new clips are named after when no title is given: the source's title, or its file name.</summary>
    private static string BaseName(LibraryVideo source) => string.IsNullOrWhiteSpace(source.Title) ? source.DisplayName : source.Title.Trim();

    /// <summary>A source range [Start, End) placed at <paramref name="Offset"/> in the output. Times are absolute source
    /// timestamps; <paramref name="Origin"/> is where the source's timeline starts.</summary>
    private sealed record Segment(LibraryVideo Source, TimeSpan Origin, TimeSpan Start, TimeSpan End, TimeSpan Offset)
    {
        public TimeSpan ToOutput(TimeSpan sourceTime) => Offset + (sourceTime <= Start ? TimeSpan.Zero : sourceTime - Start);
    }

    /// <param name="Duration">The planned length of the output's video.</param>
    /// <param name="Fallback">Renders the same output with keyframe cuts when this one fails validation.</param>
    private sealed record RenderedOutput(string Title, string StagedPath, IReadOnlyList<Segment> Segments, TimeSpan Duration,
        IReadOnlyList<ExpectedTrack> Tracks, IReadOnlyList<EditBoundary> Boundaries, bool IsMerge)
    {
        public const string FallbackWarning = "A frame-accurate cut was not possible; the cuts snap to keyframes instead.";
        public Func<Task<RenderedOutput>>? Fallback { get; init; }
    }

    /// <summary>Weighted overall progress plus warnings, reported to the caller as they happen.</summary>
    private sealed class EditProgress
    {
        private readonly IProgress<ClipEditProgress>? _sink;
        private readonly WeightedProgress _weighted;
        private string _stage = "";
        private double? _last;

        public EditProgress(IProgress<ClipEditProgress>? sink, double totalWeight)
        {
            _sink = sink;
            _weighted = new WeightedProgress(totalWeight, (stage, fraction) =>
            {
                _last = fraction;
                sink?.Report(new ClipEditProgress(stage, fraction));
            });
        }

        public void Begin(string stage, double weight, bool determinate = true)
        {
            _stage = stage;
            _weighted.Begin(stage, weight, determinate);
        }

        public void Report(double local) => _weighted.Report(local);
        public void Complete(string stage) => _weighted.Complete(stage);
        public void Warn(string warning) => _sink?.Report(new ClipEditProgress(_stage, _last, warning));
    }
}
