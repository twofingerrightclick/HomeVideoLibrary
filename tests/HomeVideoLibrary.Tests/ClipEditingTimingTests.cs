using System.Globalization;
using HomeVideoLibrary.Core;
using HomeVideoLibrary.Infrastructure;
using Xunit;

namespace HomeVideoLibrary.Tests;

/// <summary>Sources whose tracks don't line up neatly: every edit keeps picture, sound and subtitles together.</summary>
public sealed class ClipEditingTimingTests(ClipEditingFixture fixture) : ClipEditingTestBase(fixture), IClassFixture<ClipEditingFixture>
{
    private const int Rate = 10;
    private static readonly string[] Video = ["-f", "lavfi", "-i", "testsrc2=size=160x90:rate=10:duration=10"];
    private static readonly string[] Sound = ["-f", "lavfi", "-i", "anoisesrc=sample_rate=48000:amplitude=0.2:seed=1:duration=10"]; // No two packets are alike.
    private static readonly string[] Encode = ["-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "10", "-keyint_min", "10", "-sc_threshold", "0", "-bf", "0"];

    [Fact]
    public async Task FlacSoundCanBeSplitTrimmedAndRemovedAtKeyframes()
    {
        var catalog = await CreateCatalogAsync();
        var source = await EncodeAsync(catalog, "flac", [.. Video, .. Sound, .. Encode, "-c:a", "flac"]);
        var editing = new ClipEditingService(catalog, _tools);
        var original = await PacketsAsync(catalog, source, "a:0");

        var parts = await editing.SplitAsync(source, TimeSpan.FromSeconds(5), "");
        var trim = Assert.Single(await editing.TrimAsync(source, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(7), "", mode: ClipCutMode.Fast));
        var removal = Assert.Single(await editing.RemoveAsync(source, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5), "", mode: ClipCutMode.Fast));

        await AssertTrackAsync(catalog, parts[0], "a:0", original, (0, 5, 0));
        await AssertTrackAsync(catalog, parts[1], "a:0", original, (5, 99, 0));
        await AssertTrackAsync(catalog, trim, "a:0", original, (3, 7, 0));
        await AssertTrackAsync(catalog, removal, "a:0", original, (0, 3, 0), (5, 99, 3));
        foreach (var (video, frames) in new[] { (parts[0], 50), (parts[1], 50), (trim, 40), (removal, 80) })
            await AssertEvenFramesAsync(catalog, video, frames);
    }

    [Theory]
    [InlineData(ClipCutMode.Precise, 67, 2.7)]
    [InlineData(ClipCutMode.Fast, 80, 4)]
    public async Task ASubtitleAcrossTheRemovedRangeLeavesNoHoleInThePicture(ClipCutMode mode, int frames, double subtitleLength)
    {
        var catalog = await CreateCatalogAsync();
        var source = await WithSubtitleAsync(catalog, "subtitle", 1.5, 7.5);

        var output = Assert.Single(await new ClipEditingService(catalog, _tools).RemoveAsync(source, TimeSpan.FromSeconds(2.35), TimeSpan.FromSeconds(5.65), "", mode: mode));

        await AssertEvenFramesAsync(catalog, output, frames);
        var subtitle = Assert.Single(await PacketsAsync(catalog, output, "s:0"));
        Assert.Equal((1.5, subtitleLength), (subtitle.Time, Math.Round(subtitle.Duration, 3)));
    }

    [Fact]
    public async Task ASubtitleOutlastingAClipLeavesNoHoleInAMerge()
    {
        var catalog = await CreateCatalogAsync();
        var first = await WithSubtitleAsync(catalog, "first", 8, 14);
        var second = await WithSubtitleAsync(catalog, "second", 1, 2);

        var output = Assert.Single(await new ClipEditingService(catalog, _tools).MergeAsync([first, second], "Both"));

        await AssertEvenFramesAsync(catalog, output, 200);
    }

    [Fact]
    public async Task APieceOfOneFrameBeforeAKeyframeIsKept()
    {
        var catalog = await CreateCatalogAsync();
        var source = await EncodeAsync(catalog, "one frame", [.. Video, .. Encode]);
        var editing = new ClipEditingService(catalog, _tools);

        var trim = Assert.Single(await editing.TrimAsync(source, TimeSpan.FromSeconds(2.9), TimeSpan.FromSeconds(6), ""));
        var removal = Assert.Single(await editing.RemoveAsync(source, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2.9), ""));

        await AssertEvenFramesAsync(catalog, trim, 31);
        await AssertEvenFramesAsync(catalog, removal, 86);
    }

    [Fact]
    public async Task AnUnusualSoundFormatIsNamedAndOnlyCutWholeAtKeyframes()
    {
        var catalog = await CreateCatalogAsync();
        // mkvmerge stores several ALAC packets in one block, with only the first one's time.
        var source = await RemuxAsync(catalog, "laced", await EncodeAsync(catalog, "alac", [.. Video, .. Sound, .. Encode, "-c:a", "alac"]));
        var editing = new ClipEditingService(catalog, _tools);

        var refusal = await Assert.ThrowsAsync<ClipRangeException>(() => editing.PlanRemovalAsync(source, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5)));
        var plan = await editing.PlanTrimAsync(source, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(6));
        var trim = Assert.Single(await editing.TrimAsync(source, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(6), ""));

        Assert.Contains("unusual format (ALAC sound)", refusal.Message, StringComparison.Ordinal);
        Assert.True(plan.IsLossless);
        Assert.Contains("ALAC sound", plan.Note, StringComparison.Ordinal);
        await AssertEvenFramesAsync(catalog, trim, 40);
    }

    [Fact]
    public async Task SoundThatStartsAfterTheCutStaysWithItsPicture()
    {
        var catalog = await CreateCatalogAsync();
        var source = await EncodeAsync(catalog, "late sound", [.. Video, "-itsoffset", "4", .. Sound, .. Encode, "-c:a", "aac", "-t", "10"]);
        var original = await PacketsAsync(catalog, source, "a:0");
        var editing = new ClipEditingService(catalog, _tools);

        var trim = Assert.Single(await editing.TrimAsync(source, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(9.5), ""));
        var removal = Assert.Single(await editing.RemoveAsync(source, TimeSpan.Zero, TimeSpan.FromSeconds(1.5), ""));

        await AssertTrackAsync(catalog, trim, "a:0", original, (1.5, 9.5, 0));
        await AssertTrackAsync(catalog, removal, "a:0", original, (1.5, 99, 0));
    }

    [Theory]
    [InlineData("libx264", "-x264-params", "keyint=50:min-keyint=50:open-gop=1:scenecut=0", 13)]
    [InlineData("libx265", "-x265-params", "keyint=50:min-keyint=50:open-gop=1:scenecut=0:log-level=error", 6)]
    [InlineData("mpeg2video", "-g", "50", 6)]
    public async Task ReorderedFramesStayWithTheSoundWhenCutAtKeyframes(string codec, string option, string value, int hidden)
    {
        var catalog = await CreateCatalogAsync();
        var source = await EncodeAsync(catalog, codec, ["-f", "lavfi", "-i", "testsrc2=size=160x90:rate=25:duration=10", .. Sound,
            "-c:v", codec, "-bf", "2", option, value, "-c:a", "flac"]);
        var (path, original) = (catalog.GetVideoPath(source.RelativePath), await PacketsAsync(catalog, source, "a:0"));
        var editing = new ClipEditingService(catalog, _tools);
        var (from, to) = (TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(7));

        var plan = await editing.PlanRemovalAsync(source, from, to, ClipCutMode.Fast);
        var removal = Assert.Single(await editing.RemoveAsync(source, from, to, "", mode: ClipCutMode.Fast));
        var halves = await editing.SplitAsync(source, TimeSpan.FromSeconds(6), "");
        var second = halves[1];
        Assert.Single(await editing.MergeAsync(halves, "Whole")); // Refused if frames of the two halves share a time.

        // The last frames of source and output are the same, so their distance is how far the picture moved.
        var end = (await VideoTimesAsync(path)).Max();
        foreach (var (video, start) in new[] { (removal, plan.RemovedEnd.TotalSeconds), (second, 6) })
        {
            var output = catalog.GetVideoPath(video.RelativePath);
            var pictureMoved = end - (await VideoTimesAsync(output)).Max();
            var last = (await PacketsAsync(catalog, video, "a:0"))[^1];
            Assert.Equal(original[^1].Hash, last.Hash);
            Assert.InRange(Math.Abs(original[^1].Time - last.Time - pictureMoved), 0, 0.005);
            // Every frame but the few that an open-GOP join cannot show is decoded; a video of its own loses only leading ones.
            var kept = (await VideoTimesAsync(path)).Count(time => time >= start || (video == removal && time < plan.RemovedStart.TotalSeconds));
            Assert.InRange(kept - (await DecodedFrameHashesAsync(output)).Count, -3, video == removal ? hidden : 6); // MPEG-2 keeps up to three leading frames.
        }
    }

    [Fact]
    public async Task PartsOfAVideoWithFlacSoundCanBeMergedAgain()
    {
        var catalog = await CreateCatalogAsync();
        var source = await EncodeAsync(catalog, "flac", [.. Video, .. Sound, .. Encode, "-c:a", "flac"]);
        var editing = new ClipEditingService(catalog, _tools);

        var output = Assert.Single(await editing.MergeAsync(await editing.SplitAsync(source, TimeSpan.FromSeconds(5), ""), "Whole"));

        await AssertEvenFramesAsync(catalog, output, 100);
        // No sound is lost or repeated, to within the whole milliseconds Matroska keeps.
        Assert.InRange(await SoundSamplesAsync(catalog, source) - await SoundSamplesAsync(catalog, output), -48, 48);
    }

    [Theory]
    [InlineData("aac")]
    [InlineData("libmp3lame")]
    [InlineData("ac3")]
    public async Task SoundStaysWithThePictureInEveryClipOfAMerge(string audioCodec)
    {
        var catalog = await CreateCatalogAsync();
        var clip = await WithSubtitleAsync(catalog, "clip", 8, 12, audioCodec); // Outlasts its picture, so mkvmerge's append is not used.
        var clips = Enumerable.Range(0, 5).Select(_ => clip).ToArray();
        var original = await PacketsAsync(catalog, clip, "a:0");

        var output = Assert.Single(await new ClipEditingService(catalog, _tools).MergeAsync(clips, "Five"));

        await AssertEvenFramesAsync(catalog, output, 500);
        var middle = original[original.Length / 2];
        var times = (await PacketsAsync(catalog, output, "a:0")).Where(packet => packet.Hash == middle.Hash).Select(packet => packet.Time).ToArray();
        Assert.Equal(5, times.Length);
        Assert.All(times, (time, index) => Assert.InRange(Math.Abs(time - middle.Time - index * 10), 0, 0.005));
        Assert.Equal(original[0].Hash, (await PacketsAsync(catalog, output, "a:0"))[0].Hash);
    }

    [Theory]
    [InlineData(ClipCutMode.Precise)]
    [InlineData(ClipCutMode.Fast)]
    public async Task SoundBeforeTheFirstFrameIsKept(ClipCutMode mode)
    {
        var catalog = await CreateCatalogAsync();
        var source = await EncodeAsync(catalog, "late picture", ["-itsoffset", "0.6", .. Video, .. Sound, .. Encode, "-c:a", "aac"]);

        var output = Assert.Single(await new ClipEditingService(catalog, _tools).RemoveAsync(source, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6), "", mode: mode));

        Assert.Equal(0.6, (await VideoTimesAsync(catalog.GetVideoPath(output.RelativePath))).Min(), 2);
        Assert.InRange((await PacketsAsync(catalog, output, "a:0"))[0].Time, -0.05, 0.05);
    }

    [Fact]
    public async Task AttachmentsWithTheSameNameAndASlowFrameRateSurviveAPreciseRemoval()
    {
        var catalog = await CreateCatalogAsync();
        var slow = await EncodeAsync(catalog, "slow", ["-f", "lavfi", "-i", "testsrc2=size=160x90:rate=5:duration=10", .. Encode]);
        var note = Path.Combine(_root, "note.txt");
        await File.WriteAllTextAsync(note, "a note");
        var source = await RemuxAsync(catalog, "notes", slow, "--attachment-name", "note.txt", "--attach-file", note, "--attachment-name", "note.txt", "--attach-file", note);
        var editing = new ClipEditingService(catalog, _tools);

        var middle = Assert.Single(await editing.RemoveAsync(source, TimeSpan.FromSeconds(3.1), TimeSpan.FromSeconds(6.1), ""));
        var end = Assert.Single(await editing.RemoveAsync(source, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(9.85), "")); // No frame starts after 9.8.

        Assert.Equal(2, (await IdentifyAsync(catalog.GetVideoPath(middle.RelativePath))).GetProperty("attachments").GetArrayLength());
        Assert.Equal(15, await FrameCountAsync(catalog, end));
    }

    [Fact]
    public async Task ExactCutsKeepEveryFrameWhenKeyframesAreFarApart()
    {
        var catalog = await CreateCatalogAsync();
        var source = await EncodeAsync(catalog, "one keyframe", [.. Video, "-c:v", "libx264", "-pix_fmt", "yuv420p", "-g", "100", "-sc_threshold", "0"]);
        var editing = new ClipEditingService(catalog, _tools);

        var trim = Assert.Single(await editing.TrimAsync(source, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(9), ""));
        var removal = Assert.Single(await editing.RemoveAsync(source, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(9), ""));

        await AssertEvenFramesAsync(catalog, trim, 50);
        await AssertEvenFramesAsync(catalog, removal, 50);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task ATurnedVideoStaysTurnedAndTurnsTheClipsMergedIntoIt(int degrees)
    {
        var catalog = await CreateCatalogAsync();
        // White above black, as a player shows each of them.
        var upright = await EncodeAsync(catalog, "upright", ["-f", "lavfi", "-i", "color=white:size=160x90:rate=10:duration=4,drawbox=y=45:h=45:c=black:t=fill", .. Encode]);
        var stored = degrees switch { 90 => "drawbox=x=80:w=80", 180 => "drawbox=y=0:h=45", _ => "drawbox=x=0:w=80" };
        var plain = await EncodeAsync(catalog, "plain", ["-f", "lavfi", "-i", $"color=white:size=160x90:rate=10:duration=10,{stored}:c=black:t=fill", .. Encode]);
        var turned = await AddFileAsync(catalog, "turned", path => RunFfmpegAsync(["-y", "-display_rotation", (-degrees).ToString(CultureInfo.InvariantCulture),
            "-i", catalog.GetVideoPath(plain.RelativePath), "-c", "copy", path]));
        var editing = new ClipEditingService(catalog, _tools);

        var removal = Assert.Single(await editing.RemoveAsync(turned, TimeSpan.FromSeconds(3.5), TimeSpan.FromSeconds(6.5), ""));
        var merge = Assert.Single(await editing.MergeAsync([turned, upright], "Both"));

        foreach (var (video, seconds) in new[] { (turned, 1), (removal, 1), (removal, 3.3), (removal, 5), (merge, 1), (merge, 12) })
            Assert.True(await IsWhiteAboveBlackAsync(catalog, video, seconds), $"{video.Title} at {seconds} s is not upright.");
    }

    [Fact]
    public async Task EveryFrameOfDifferentlyEncodedHevcClipsStillDecodesInAMerge()
    {
        var catalog = await CreateCatalogAsync();
        string[] Hevc(string options) => [.. Video, "-c:v", "libx265", "-pix_fmt", "yuv420p", "-x265-params", options + ":open-gop=0:log-level=error"];
        var first = await EncodeAsync(catalog, "first", Hevc("keyint=10:ref=1:ctu=16"));
        var second = await EncodeAsync(catalog, "second", Hevc("keyint=10:ref=4:ctu=64:bframes=4"));
        var editing = new ClipEditingService(catalog, _tools);

        var trim = Assert.Single(await editing.TrimAsync(second, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(7.5), ""));
        var plan = await editing.PlanMergeAsync([first, trim, second]);
        var output = Assert.Single(await editing.MergeAsync([first, trim, second], "All"));

        Assert.True(plan.IsLossless, plan.Note);
        await AssertEvenFramesAsync(catalog, output, 250);
        Assert.Equal(250, (await DecodedFrameHashesAsync(catalog.GetVideoPath(output.RelativePath))).Count);
    }

    [Theory]
    [InlineData("s16", "aac")]
    [InlineData("s32", "aac")]
    [InlineData("s16", "flac")]
    public async Task FlacSoundMergesWithOtherSoundAtAnNtscRate(string sampleFormat, string otherCodec)
    {
        var catalog = await CreateCatalogAsync();
        string[] Picture(string size) => ["-f", "lavfi", "-i", $"testsrc2=size={size}:rate=30000/1001:duration=5"];
        var flac = await EncodeAsync(catalog, "flac", [.. Picture("160x90"), .. Sound, .. Encode, "-c:a", "flac", "-sample_fmt", sampleFormat, "-frame_size", "1024", "-shortest"]);
        var other = await EncodeAsync(catalog, "other", [.. Picture("128x72"), .. Sound, .. Encode, "-c:a", otherCodec, "-ar", "44100", "-shortest"]);

        var output = Assert.Single(await new ClipEditingService(catalog, _tools).MergeAsync([flac, other], "Both"));

        Assert.Equal(300, await FrameCountAsync(catalog, output));
        Assert.InRange((await PacketsAsync(catalog, output, "a:0"))[^1].Time, 9.9, 10.1);
    }

    [Fact]
    public async Task AnExactTrimBetweenTwoFramesIsRefused()
    {
        var catalog = await CreateCatalogAsync();
        var video = await EncodeAsync(catalog, "slow", ["-f", "lavfi", "-i", "testsrc2=size=160x90:rate=5:duration=4", .. Encode]);

        await Assert.ThrowsAsync<ClipRangeException>(() => new ClipEditingService(catalog, _tools)
            .PlanTrimAsync(video, TimeSpan.FromSeconds(1.05), TimeSpan.FromSeconds(1.15)));
    }

    [Fact]
    public async Task ATrimThatStartsOneFrameBeforeAKeyframeCanBeEditedAgain()
    {
        var catalog = await CreateCatalogAsync();
        var service = new ClipEditingService(catalog, _tools);
        var video = await EncodeAsync(catalog, "video", ["-f", "lavfi", "-i", "testsrc2=size=160x90:rate=10:duration=6", .. Sound,
            "-c:v", "libx264", "-preset", "fast", "-crf", "16", "-g", "20", "-bf", "0", "-sc_threshold", "0", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest"]);
        // The keyframe at 4 s has the same picture id as the re-encoded frame before it, so only a delimiter tells them apart.
        var trim = Assert.Single(await service.TrimAsync(video, TimeSpan.FromSeconds(3.9), TimeSpan.FromSeconds(6), "Trim"));
        var other = await EncodeAsync(catalog, "other", ["-f", "lavfi", "-i", "testsrc2=size=128x72:rate=10:duration=2", .. Sound, .. Encode, "-c:a", "aac", "-shortest"]);

        var output = Assert.Single(await service.MergeAsync([trim, other], "Both"));

        Assert.Equal(41, await FrameCountAsync(catalog, output));
        Assert.Equal(41, (await DecodedFrameHashesAsync(catalog.GetVideoPath(output.RelativePath))).Count);
    }

    [Theory]
    [InlineData("libmp3lame", "44100")]
    [InlineData("libopus", "48000")]
    [InlineData("flac", "48000")]
    [InlineData("pcm_s16le", "48000")]
    public async Task ClipsWhoseSoundPacketsCrossTheJoinCanBeMerged(string audioCodec, string rate)
    {
        var catalog = await CreateCatalogAsync();
        var service = new ClipEditingService(catalog, _tools);
        // The sound runs a little past the picture and starts with a packet before zero, as in an imported video.
        Task<LibraryVideo> Clip(string name, string size, int frames) => EncodeAsync(catalog, name, ["-f", "lavfi", "-i",
            string.Create(CultureInfo.InvariantCulture, $"testsrc2=size={size}:rate=30000/1001:duration={(frames - 0.5) * 1.001 / 30}"), .. Sound, .. Encode, "-c:a", audioCodec, "-ar", rate,
            "-t", ((frames + 3) / 29.97).ToString(CultureInfo.InvariantCulture), "-avoid_negative_ts", "disabled"]);
        var last = await Clip("last", "128x72", 40);

        foreach (var frames in new[] { 67, 76, 85 })
        {
            var output = Assert.Single(await service.MergeAsync([await Clip($"clip {frames}", "160x90", frames), last], $"Both {frames}"));

            Assert.Equal(frames + 40, await FrameCountAsync(catalog, output));
            var times = (await PacketsAsync(catalog, output, "a:0")).Select(packet => packet.Time).ToArray();
            Assert.Equal(times.Order(), times);
        }
    }

    [Fact]
    public async Task PartsWithoutTheVideosSoundCanBeKept()
    {
        var catalog = await CreateCatalogAsync();
        var service = new ClipEditingService(catalog, _tools);
        var video = await EncodeAsync(catalog, "short sound", ["-f", "lavfi", "-i", "testsrc2=size=160x90:rate=10:duration=12",
            "-f", "lavfi", "-i", "anoisesrc=duration=2", .. Encode, "-c:a", "aac"]);

        var trim = Assert.Single(await service.TrimAsync(video, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(11), "Quiet"));

        Assert.Equal(40, await FrameCountAsync(catalog, trim));
        Assert.Equal(2, (await service.SplitAsync(video, TimeSpan.FromSeconds(6), "Halves")).Count);
    }

    [Fact]
    public async Task ARawDvTapeMergesWithAnotherFormatAtItsRealFrameRate()
    {
        var catalog = await CreateCatalogAsync();
        var raw = Path.Combine(_root, "tape.dv");
        Directory.CreateDirectory(_root);
        await RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc2=size=720x480:rate=30000/1001:duration=2", "-f", "lavfi", "-i", "anoisesrc=duration=2:sample_rate=48000",
            "-target", "ntsc-dv", raw]);
        var tape = await EncodeAsync(catalog, "tape", ["-i", raw, "-c:v", "copy", "-c:a", "flac"]); // As the import does.
        var phone = await EncodeAsync(catalog, "phone", ["-f", "lavfi", "-i", "testsrc2=size=160x90:rate=30:duration=1", .. Sound, .. Encode, "-c:a", "aac", "-shortest"]);

        var output = Assert.Single(await new ClipEditingService(catalog, _tools).MergeAsync([tape, phone], "Both"));

        Assert.InRange(await FrameCountAsync(catalog, output), 88, 92);
    }

    private async Task<long> SoundSamplesAsync(LibraryCatalog catalog, LibraryVideo video)
    {
        var raw = Path.Combine(_root, Guid.NewGuid() + ".s16");
        await RunFfmpegAsync(["-i", catalog.GetVideoPath(video.RelativePath), "-map", "0:a:0", "-ac", "1", "-f", "s16le", raw]);
        return new FileInfo(raw).Length / 2;
    }

    private Task<LibraryVideo> EncodeAsync(LibraryCatalog catalog, string name, string[] arguments) =>
        AddFileAsync(catalog, name, path => RunFfmpegAsync(["-y", .. arguments, path]));

    private Task<LibraryVideo> RemuxAsync(LibraryCatalog catalog, string name, LibraryVideo source, params string[] options) =>
        AddFileAsync(catalog, name, async path => Assert.Equal(0, (await new MediaProcess().RunAsync(_tools.MkvMerge,
            ["-q", "-o", path, .. options, catalog.GetVideoPath(source.RelativePath)], TimeSpan.FromSeconds(30))).ExitCode));

    private async Task<LibraryVideo> WithSubtitleAsync(LibraryCatalog catalog, string name, double start, double end, string audioCodec = "aac")
    {
        var video = await EncodeAsync(catalog, name + " video", [.. Video, .. Sound, .. Encode, "-c:a", audioCodec]);
        var subtitle = Path.Combine(_root, name + ".srt");
        static string Time(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture);
        await File.WriteAllTextAsync(subtitle, $"1\n{Time(start)} --> {Time(end)}\nHello\n\n");
        return await RemuxAsync(catalog, name, video, subtitle);
    }

    private async Task<bool> IsWhiteAboveBlackAsync(LibraryCatalog catalog, LibraryVideo video, double seconds)
    {
        var pixels = Path.Combine(_root, Guid.NewGuid() + ".gray");
        // The middle of the picture, which a clip fitted into a differently shaped one still fills.
        await RunFfmpegAsync(["-ss", seconds.ToString(CultureInfo.InvariantCulture), "-i", catalog.GetVideoPath(video.RelativePath), "-frames:v", "1",
            "-vf", "crop=8:40,scale=1:2:flags=area,format=gray", "-f", "rawvideo", pixels]);
        var shades = await File.ReadAllBytesAsync(pixels);
        return shades is [> 180, < 80];
    }

    private async Task<int> FrameCountAsync(LibraryCatalog catalog, LibraryVideo video) =>
        (await VideoTimesAsync(catalog.GetVideoPath(video.RelativePath))).Length;

    private async Task AssertEvenFramesAsync(LibraryCatalog catalog, LibraryVideo video, int frames) =>
        Assert.Equal(Enumerable.Range(0, frames).Select(frame => Math.Round(frame / (double)Rate, 2)),
            (await VideoTimesAsync(catalog.GetVideoPath(video.RelativePath))).Order().Select(time => Math.Round(time, 2)));
}
