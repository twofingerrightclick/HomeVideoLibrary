using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using HomeVideoLibrary.UI.Controls;
using HomeVideoLibrary.UI.Logic;
using Xunit;

namespace HomeVideoLibrary.UI.Tests;

public sealed class VhsPullOutTests
{
    private static readonly Rect Slot = new(-300, -250, 500 / VhsSpine.AspectRatio, 500);
    private static readonly Size Held = new(700, 700 / VhsSpine.AspectRatio);

    [Fact]
    public void In_its_slot_the_tape_stands_exactly_there_with_its_left_end_up()
    {
        var pose = TapePullPose.At(0, Slot, Held);

        AssertNear(Slot.TopRight, new Point(-350, -Held.Height / 2).Transform(pose.Spine));
        AssertNear(Slot.BottomLeft, new Point(350, Held.Height / 2).Transform(pose.Spine));
        Assert.False(pose.ShowsEnd);
    }

    [Fact]
    public void Rocking_forward_shows_the_cassette_end_joined_to_the_top_of_the_spine()
    {
        var pose = TapePullPose.At(0.24, Slot, Held);
        var end = TapePullPose.EndSize(Held);

        Assert.True(pose.ShowsEnd);
        AssertNear(new Point(-350, -Held.Height / 2).Transform(pose.Spine), new Point(-end.Width / 2, -end.Height / 2).Transform(pose.End));
        AssertNear(new Point(-350, Held.Height / 2).Transform(pose.Spine), new Point(end.Width / 2, -end.Height / 2).Transform(pose.End));
        // Its foot stays on the shelf while its top comes forward.
        Assert.Equal(Slot.Bottom, new Point(350, 0).Transform(pose.Spine).Y, 0.01);
    }

    [AvaloniaFact]
    public async Task The_tape_stays_out_after_its_motion_ends_and_returns_once()
    {
        var pullOut = new VhsPullOut { Content = "tape" };
        var window = new Window { Content = pullOut, Width = 900, Height = 700 };
        window.Show();
        var returned = 0;
        pullOut.Returned += (_, _) => returned++;

        pullOut.IsOut = true;
        Assert.True(pullOut.Progress < 1);
        await RunUntilAsync(() => pullOut.Progress >= 1);
        for (var frame = 0; frame < 5; frame++) await FrameAsync();
        Assert.Equal(1, pullOut.Progress);
        Assert.Equal(0, returned);

        // Turning round midway starts from where the tape is.
        pullOut.IsOut = false;
        await RunUntilAsync(() => pullOut.Progress < 0.8);
        pullOut.IsOut = true;
        Assert.InRange(pullOut.Progress, 0.01, 0.99);
        await RunUntilAsync(() => pullOut.Progress >= 1);
        Assert.Equal(0, returned);

        pullOut.IsOut = false;
        await RunUntilAsync(() => returned > 0);
        for (var frame = 0; frame < 5; frame++) await FrameAsync();
        Assert.Equal(0, pullOut.Progress);
        Assert.Equal(1, returned);
    }

    [AvaloniaFact]
    public void A_tape_taken_from_another_slot_starts_there_before_its_motion_first_steps()
    {
        var slots = new[] { 40, 400 }.Select(left => new Border { Width = 67, Height = 500, Margin = new Thickness(left, 50, 0, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top }).ToArray();
        var pullOut = new VhsPullOut { Content = "tape" };
        new Window { Content = new Panel { Children = { slots[0], slots[1], pullOut } }, Width = 900, Height = 700 }.Show();
        var tape = pullOut.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "PART_Tape");

        foreach (var slot in slots)
        {
            pullOut.Slot = slot;

            var bounds = new Rect(tape.Bounds.Size).TransformToAABB(tape.TransformToVisual(pullOut)!.Value);
            // Layout rounds the held position to whole pixels.
            Assert.InRange(Point.Distance(slot.Bounds.Center, bounds.Center), 0, 1);
            Assert.Equal(500, bounds.Height, 0.01);
        }
    }

    [AvaloniaFact]
    public async Task Resetting_ends_a_running_motion_at_once_and_keeps_later_ones_animated()
    {
        var pullOut = new VhsPullOut { Content = "tape" };
        new Window { Content = pullOut, Width = 900, Height = 700 }.Show();
        pullOut.IsOut = true;
        await RunUntilAsync(() => pullOut.Progress > 0);

        pullOut.Reset();
        Assert.Equal(0, pullOut.Progress);

        pullOut.IsOut = true;
        Assert.True(pullOut.Progress < 1);
    }

    private static async Task RunUntilAsync(Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.Elapsed < TimeSpan.FromSeconds(10)) await FrameAsync();
        Assert.True(done());
    }

    // Awaiting, rather than RunJobs, lets the dispatcher run the timers that pace animations between visual changes.
    private static async Task FrameAsync()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        await Task.Delay(5);
    }

    private static void AssertNear(Point expected, Point actual)
    {
        Assert.Equal(expected.X, actual.X, 0.01);
        Assert.Equal(expected.Y, actual.Y, 0.01);
    }
}
