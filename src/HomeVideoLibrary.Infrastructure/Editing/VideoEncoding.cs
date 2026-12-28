using System.Collections.Concurrent;
using System.Globalization;

namespace HomeVideoLibrary.Infrastructure.Editing;

/// <summary>Encoder arguments that reproduce a source's video and audio parameters as closely as the encoders allow.</summary>
internal static class VideoEncoding
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> Encoders = new();

    private static readonly HashSet<string> X264PixelFormats =
        ["yuv420p", "yuvj420p", "yuv422p", "yuvj422p", "yuv444p", "yuvj444p", "nv12", "nv16", "nv21", "yuv420p10le", "yuv422p10le", "yuv444p10le", "nv20le", "gray", "gray10le"];

    private static readonly HashSet<string> X265PixelFormats =
        ["yuv420p", "yuvj420p", "yuv422p", "yuvj422p", "yuv444p", "yuvj444p", "yuv420p10le", "yuv422p10le", "yuv444p10le", "gray", "gray10le"];

    /// <summary>ffmpeg's encoder list, read once per executable.</summary>
    public static Task<string> ListEncodersAsync(MediaTools tools, MediaProcess process) =>
        Encoders.GetOrAdd(tools.Ffmpeg, _ => new Lazy<Task<string>>(async () =>
            (await process.RunAsync(tools.Ffmpeg, ["-hide_banner", "-encoders"], TimeSpan.FromSeconds(30))).StandardOutput)).Value;

    public static async Task<bool> CanEncodeAsync(MediaTools tools, MediaProcess process, string codecName) =>
        (await ListEncodersAsync(tools, process)).Contains(codecName switch { "hevc" => " libx265 ", _ => " libx264 " }, StringComparison.Ordinal);

    /// <summary>A codec name as people know it, for explanations.</summary>
    public static string FriendlyCodec(string codecName) => codecName switch
    {
        "h264" => "H.264",
        "hevc" => "HEVC",
        "mpeg2video" => "MPEG-2",
        "mpeg4" => "MPEG-4",
        "dvvideo" => "DV",
        _ => codecName.ToUpperInvariant(),
    };

    /// <summary>The raw (Annex-B) bitstream filter and format for codecs whose pieces can be joined by concatenation.</summary>
    public static (string Filter, string Format)? AnnexB(string codecName) => codecName switch
    {
        // The first filter writes parameter sets before IDR frames only, and an open-GOP piece starts with another keyframe.
        // A delimiter starts every frame, because mkvmerge may take two IDR frames in a row, which an earlier edit can
        // leave, for one picture.
        "h264" => ("h264_mp4toannexb,dump_extra=freq=keyframe,h264_metadata=aud=insert", "h264"),
        "hevc" => ("hevc_mp4toannexb", "hevc"),
        _ => null,
    };

    /// <summary>The mkvmerge input that reads <paramref name="pieces"/>, raw (Annex-B) files, as one stream. An access unit
    /// delimiter goes between H.264 pieces: two IDR frames in a row may carry the same ids, and mkvmerge would take a
    /// piece of one frame and the first frame after it for one picture. HEVC pieces are kept apart by an end of sequence,
    /// without which a decoder takes an open-GOP keyframe for a continuation and discards the pictures after it.</summary>
    public static async Task<IReadOnlyList<string>> JoinRawAsync(string codecName, IReadOnlyList<string> pieces, string scratch, CancellationToken cancellationToken)
    {
        var delimiter = Path.Combine(scratch, "delimiter." + codecName);
        await File.WriteAllBytesAsync(delimiter, codecName == "h264" ? [0, 0, 0, 1, 0x09, 0xF0] : [0, 0, 0, 1, 0x48, 0x01], cancellationToken);
        return ["(", .. pieces.SelectMany((piece, index) => index == 0 ? [piece] : new[] { delimiter, piece }), ")"];
    }

    /// <summary>libx264 or libx265 arguments matching <paramref name="video"/>'s profile, level, pixel format and colour,
    /// so a re-encoded piece can sit between copied ones. Null when the profile has no encoder equivalent.</summary>
    public static IReadOnlyList<string>? MatchingVideoArguments(VideoStreamInfo video)
    {
        var arguments = new List<string>();
        if (video.CodecName == "h264")
        {
            var profile = video.Profile switch
            {
                "Baseline" or "Constrained Baseline" => "baseline",
                "Main" => "main",
                "High" => "high",
                "High 10" => "high10",
                "High 4:2:2" => "high422",
                "High 4:4:4 Predictive" => "high444",
                _ => null,
            };
            if (profile is null || !X264PixelFormats.Contains(video.PixelFormat)) return null;
            arguments.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "16", "-profile:v", profile]);
            if (video.Level > 0)
                arguments.AddRange(["-level:v", (video.Level / 10d).ToString("0.0", CultureInfo.InvariantCulture)]);
        }
        else if (video.CodecName == "hevc")
        {
            if (!X265PixelFormats.Contains(video.PixelFormat)) return null;
            arguments.AddRange(["-c:v", "libx265", "-preset", "fast", "-crf", "18", "-x265-params", "log-level=error"]);
        }
        else return null;
        // The source's reorder depth, as LosslessCut's smart cut sets it, so encoded pieces resemble the copied GOPs.
        arguments.AddRange(["-bf", video.BFrames.ToString(CultureInfo.InvariantCulture)]);
        arguments.AddRange(["-pix_fmt", video.PixelFormat]);
        arguments.AddRange(ColorArguments(video));
        return arguments;
    }

    /// <summary>libx264 arguments for normalizing a clip to <paramref name="target"/>.</summary>
    public static IReadOnlyList<string> NormalizingVideoArguments(VideoTarget target)
    {
        var arguments = new List<string> { "-vf", target.Filter, "-fps_mode", "cfr" };
        if (target.CodecName == "hevc")
            arguments.AddRange(["-c:v", "libx265", "-preset", "fast", "-crf", "18", "-x265-params", "log-level=error"]);
        else
            arguments.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "18"]);
        arguments.AddRange(["-pix_fmt", target.PixelFormat]);
        if (target.Interlaced is not null) arguments.AddRange(["-flags", "+ilme+ildct"]);
        arguments.AddRange(ColorArguments(target.Colour));
        return arguments;
    }

    public static string EncodablePixelFormat(string codecName, string pixelFormat) =>
        (codecName == "hevc" ? X265PixelFormats : X264PixelFormats).Contains(pixelFormat) ? pixelFormat : "yuv420p";

    private static IEnumerable<string> ColorArguments(VideoStreamInfo video)
    {
        (string Option, string Value)[] tags =
            [("-color_range", video.ColorRange), ("-colorspace", video.ColorSpace), ("-color_primaries", video.ColorPrimaries), ("-color_trc", video.ColorTransfer)];
        return tags.Where(tag => Known(tag.Value)).SelectMany(tag => new[] { tag.Option, tag.Value });
    }

    private static bool Known(string value) => value.Length > 0 && value != "unknown" && value != "reserved";

    /// <summary>Whether <see cref="AudioEncoder"/> writes <paramref name="track"/>'s codec again without losing anything.</summary>
    public static bool IsLosslessSound(MkvTrack track) => track.CodecId is "A_FLAC" or "A_PCM/INT/LIT" or "A_PCM/INT/BIG";

    /// <summary>The ffmpeg encoder that writes <paramref name="track"/>'s codec, or null when there is none worth using.</summary>
    public static IReadOnlyList<string>? AudioEncoder(MkvTrack track) => track.CodecId switch
    {
        // ffmpeg has no HE-AAC encoder, and plain AAC under an HE-AAC header plays late.
        "A_AAC" when track.IsHighEfficiencyAac => null,
        "A_AAC" or "A_AAC/MPEG4/LC" or "A_AAC/MPEG2/LC" => ["aac", "-b:a", "192k"],
        "A_AC3" => ["ac3", "-b:a", "384k"],
        "A_EAC3" => ["eac3", "-b:a", "384k"],
        "A_FLAC" => ["flac", .. FlacFormat(track)],
        "A_OPUS" => ["libopus", "-b:a", "160k"],
        "A_VORBIS" => ["libvorbis", "-q:a", "6"],
        "A_MPEG/L3" => ["libmp3lame", "-b:a", "256k"],
        "A_MPEG/L2" => ["mp2", "-b:a", "256k"],
        "A_PCM/INT/LIT" => [track.BitsPerSample switch { 24 => "pcm_s24le", 32 => "pcm_s32le", 8 => "pcm_u8", _ => "pcm_s16le" }],
        "A_PCM/INT/BIG" => [track.BitsPerSample switch { 24 => "pcm_s24be", 32 => "pcm_s32be", _ => "pcm_s16be" }],
        _ => null,
    };

    /// <summary>The bit depth and block size of <paramref name="track"/>'s FLAC header, which describes the whole joined track.</summary>
    private static IEnumerable<string> FlacFormat(MkvTrack track)
    {
        yield return "-sample_fmt:a";
        yield return track.BitsPerSample is > 0 and <= 16 ? "s16" : "s32";
        // "fLaC", a four-byte block header, then the smallest and largest block sizes, in hexadecimal.
        if (track.CodecPrivate.Length < 24 || !int.TryParse(track.CodecPrivate.AsSpan(20, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blockSize)) yield break;
        yield return "-frame_size:a";
        yield return blockSize.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>The video that clips which cannot be copied into a merge are re-encoded to.</summary>
/// <param name="Rotation">How players turn the joined video, in degrees; re-encoded clips are turned the other way to stay upright.</param>
internal sealed record VideoTarget(string CodecName, int Width, int Height, string SampleAspectRatio, string FrameRate,
    string PixelFormat, VideoStreamInfo Colour, TimeSpan FrameDuration, int Rotation)
{
    /// <summary>"tff" or "bff" when the copied clips are interlaced, so re-encoded clips match them; null for progressive.</summary>
    public string? Interlaced => Colour.FieldOrder switch { "tt" or "tb" => "tff", "bb" or "bt" => "bff", _ => null };

    /// <summary>Scales square-pixel-aware without upscaling, pads to the centre and forces the target frame rate.
    /// Interlaced sources are deinterlaced for a progressive target; for an interlaced target, fields are kept and the
    /// field order is set to match.</summary>
    public string Filter
    {
        get
        {
            // ffmpeg hands the filter an upright picture, which is fitted to the upright frame and then turned like the copied clips.
            var turn = Rotation switch { 90 => ",transpose=clock", 180 => ",hflip,vflip", 270 => ",transpose=cclock", _ => "" };
            var isSideways = Rotation is 90 or 270;
            var (width, height) = isSideways ? (Height, Width) : (Width, Height);
            var sar = string.Join('/', isSideways ? SampleAspectRatio.Split(':').Reverse() : SampleAspectRatio.Split(':'));
            return (Interlaced is null ? "yadif=deint=interlaced," : "") +
                $"scale=w='max(2,trunc(iw*sar/({sar})/2)*2)':h='max(2,trunc(ih/2)*2)':interl={(Interlaced is null ? 0 : 1)},setsar={sar}," +
                $"scale=w='min(iw,{width})':h='min(ih,{height})':force_original_aspect_ratio=decrease:force_divisible_by=2," +
                $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar={sar}{turn},fps={FrameRate}" +
                (Interlaced is { } order ? $",setfield={order}" : "");
        }
    }
}
