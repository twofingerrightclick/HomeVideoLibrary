using System.Globalization;
using HomeVideoLibrary.Core;

namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>A ready plan as the page shows it.</summary>
/// <param name="Summary">One line under the controls.</param>
/// <param name="Details">The info popover: what will happen and why, in plain words.</param>
/// <param name="RendersVideo">Whether the picture is really re-encoded (the button reads RENDER); the Core plan decides.</param>
/// <param name="Brief">Short secondary readout shown inline; full technical details stay in the info popover.</param>
public sealed record PlanDescription(string Summary, string Details, bool RendersVideo, string? Brief = null)
{
    public static PlanDescription Trim(ClipCutPlan plan)
    {
        var kept = plan.ActualEnd - plan.ActualStart;
        var range = $"{Timecode.Format(plan.ActualStart)} – {Timecode.Format(plan.ActualEnd)}";
        var summary = $"Keeps {range} · {(plan.IsLossless ? "lossless" : plan.RendersVideo ? "re-encoded" : "precise")}. {plan.Note}";
        var brief = plan.IsLossless
            ? (plan.Note.Contains("snap", StringComparison.OrdinalIgnoreCase) ? "Lossless copy · snaps to keyframes" : "Lossless copy")
            : plan.RendersVideo
                ? "Re-encodes selection"
                : "Exact cuts · mostly lossless";
        var details = plan.IsLossless
            ? $"Saves {range} ({Length(kept)}) as a new video by copying the picture and sound exactly. Nothing is re-encoded, so no quality is lost. {plan.Note}"
            : plan.RendersVideo
                ? $"Saves {range} ({Length(kept)}). No keyframe falls inside this range, so all of it is re-encoded: {Length(kept)} of video to render."
                : $"Saves {range} ({Length(kept)}). The {Length(plan.ReencodedDuration)} next to the cuts is re-encoded so the clip starts and ends on the exact frames; the other {Length(kept - plan.ReencodedDuration)} is copied exactly.";
        return new PlanDescription(summary, details, plan.RendersVideo, brief);
    }

    public static PlanDescription Removal(ClipRemovalPlan plan)
    {
        var range = $"{Timecode.Format(plan.RemovedStart)} – {Timecode.Format(plan.RemovedEnd)}";
        var brief = plan.IsLossless ? $"Lossless · removes {range}" : plan.RendersVideo ? "Re-encodes the new copy" : "Exact cut · mostly lossless";
        var outcome = $"Removes {range} and joins what is left into one new video ({Length(plan.KeptDuration)}).";
        var details = plan.IsLossless
            ? $"{outcome} Picture and sound are copied exactly, so no quality is lost. {plan.Note}"
            : plan.RendersVideo
                ? $"{outcome} No keyframe falls inside what is left, so all of it is re-encoded: {Length(plan.KeptDuration)} of video to render."
                : $"{outcome} The {Length(plan.ReencodedDuration)} next to the cut is re-encoded so it falls on the exact frames; the other {Length(plan.KeptDuration - plan.ReencodedDuration)} is copied exactly.";
        return new PlanDescription($"Removes {range}. {plan.Note}", details, plan.RendersVideo, brief);
    }

    public static PlanDescription Split(ClipCutPlan plan)
    {
        var at = Timecode.Format(plan.ActualStart);
        var brief = plan.Note.Contains("snap", StringComparison.OrdinalIgnoreCase)
            ? $"Lossless · snaps to {at}"
            : $"Lossless at {at}";
        return new PlanDescription($"Part 2 starts at {at} · lossless. {plan.Note}",
            $"Saves two new videos: part 1 up to {at} and part 2 from {at} to the end. Both are copied exactly; nothing is re-encoded. {plan.Note}",
            plan.RendersVideo, brief);
    }

    /// <param name="order">The sources in merge order, for naming the clips.</param>
    public static PlanDescription Merge(ClipMergePlan plan, IReadOnlyList<LibraryVideo> order)
    {
        if (plan.IsLossless)
            return new PlanDescription(plan.Note, $"Joins the clips by copying their picture and sound exactly. Nothing is re-encoded, so no quality is lost. {plan.Note}", false);
        var lines = plan.Clips.Select((clip, index) => (clip, index)).Where(item => item.clip.Reason is not null)
            .Select(item => $"Clip {item.index + 1} ({order[item.index].Label}) is re-encoded because {item.clip.Reason}.").ToList();
        var video = plan.Clips.Where(clip => clip.ReencodesVideo).Aggregate(TimeSpan.Zero, (total, clip) => total + clip.Duration);
        lines.Add(plan.RendersVideo
            ? $"That is {Length(video)} of video to render; everything else is copied exactly."
            : "Only sound is converted; every picture is copied exactly.");
        lines.Add(plan.Note);
        return new PlanDescription(plan.Note, string.Join("\n\n", lines), plan.RendersVideo);
    }

    /// <summary>A length as people say it: "1.3 s", "6 min 2 s", "1 h 4 min".</summary>
    private static string Length(TimeSpan length) => length.TotalSeconds < 60
        ? string.Create(CultureInfo.InvariantCulture, $"{length.TotalSeconds:0.#} s")
        : length.TotalHours < 1 ? $"{(int)length.TotalMinutes} min {length.Seconds} s" : $"{(int)length.TotalHours} h {length.Minutes} min";
}
