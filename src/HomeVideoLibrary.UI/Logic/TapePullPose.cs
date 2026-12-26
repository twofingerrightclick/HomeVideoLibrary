using System.Numerics;
using Avalonia;
using Avalonia.Animation.Easings;

namespace HomeVideoLibrary.UI.Logic;

/// <summary>
/// One moment of taking an upright tape off a shelf: a finger hooks its top and rocks it forward on its bottom edge, then
/// it leaves the shelf, turning a quarter turn until its label reads horizontally. The cassette is a box seen in
/// perspective, so while it leans its top end shows above the spine.
/// </summary>
/// <param name="Spine">Maps the spine, laid out horizontally around the held position's center, to where it is now.
/// Identity when held.</param>
/// <param name="End">Maps the cassette's end (<see cref="EndSize"/>, around the same center) to where it is now.</param>
/// <param name="ShowsEnd">Whether the end faces the viewer.</param>
/// <param name="Dim">How far the shelf behind is dimmed, 0 to 1.</param>
public readonly record struct TapePullPose(Matrix Spine, Matrix End, bool ShowsEnd, double Dim)
{
    private const double LeanDegrees = 19;
    /// <summary>A VHS cassette is 103 mm deep and its spine 25 mm thick.</summary>
    private const double DepthToThickness = 103.0 / 25.0;
    /// <summary>The viewer's distance, in lengths of the tape as it stands on the shelf.</summary>
    private const float ViewDistance = 2f;

    private static readonly Easing EaseOut = new CubicEaseOut();
    private static readonly Easing EaseInOut = new CubicEaseInOut();

    /// <summary>The size of the cassette's end for a spine of <paramref name="spine"/> size: its thickness by its depth.</summary>
    public static Size EndSize(Size spine) => new(spine.Height, spine.Height * DepthToThickness);

    /// <param name="progress">0 standing in the slot, 1 held.</param>
    /// <param name="slot">Where the upright spine stands, relative to the center of the held position.</param>
    /// <param name="spine">The held spine's size.</param>
    public static TapePullPose At(double progress, Rect slot, Size spine)
    {
        if (progress >= 1)
        {
            return new TapePullPose(Matrix.Identity, Matrix.Identity, false, 1);
        }

        var lean = EaseOut.Ease(Phase(progress, 0, 0.36)) * (1 - EaseInOut.Ease(Phase(progress, 0.42, 0.9)));
        var travel = EaseInOut.Ease(Phase(progress, 0.24, 1));
        var turn = EaseInOut.Ease(Phase(progress, 0.32, 1));

        var uprightScale = slot.Height / spine.Width;
        var scale = (float)(uprightScale + (1 - uprightScale) * travel);
        var half = (float)spine.Width * scale / 2;
        var pose = Matrix4x4.CreateScale(scale)
            * Matrix4x4.CreateRotationZ(MathF.PI / 2)
            * Matrix4x4.CreateTranslation(0, -half, 0)
            * Matrix4x4.CreateRotationX(-float.DegreesToRadians((float)(LeanDegrees * lean)))
            * Matrix4x4.CreateTranslation(0, half, 0)
            * Matrix4x4.CreateRotationZ(-MathF.PI / 2 * (float)turn);

        var center = slot.Center * (1 - travel);
        var distance = ViewDistance * (float)slot.Height;
        var spineMatrix = Project(pose, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, center, distance);
        // The end's across axis is the tape's thickness and its down axis runs from the spine into the shelf.
        var endMatrix = Project(pose, new Vector3((float)-spine.Width / 2, 0, (float)-EndSize(spine).Height / 2), Vector3.UnitY, -Vector3.UnitZ, center, distance);
        return new TapePullPose(spineMatrix, endMatrix, endMatrix.GetDeterminant() > 0, EaseOut.Ease(progress));
    }

    private static double Phase(double progress, double start, double end) => Math.Clamp((progress - start) / (end - start), 0, 1);

    /// <summary>The perspective map of the plane through <paramref name="origin"/> spanned by <paramref name="across"/> and
    /// <paramref name="down"/>, placed by <paramref name="pose"/> and seen from <paramref name="distance"/> in front of
    /// <paramref name="center"/>.</summary>
    private static Matrix Project(Matrix4x4 pose, Vector3 origin, Vector3 across, Vector3 down, Point center, float distance)
    {
        var o = Vector3.Transform(origin, pose);
        var u = Vector3.TransformNormal(across, pose);
        var v = Vector3.TransformNormal(down, pose);
        double wu = -u.Z / distance, wv = -v.Z / distance, wo = 1 - o.Z / distance;
        return new Matrix(
            u.X + center.X * wu, u.Y + center.Y * wu, wu,
            v.X + center.X * wv, v.Y + center.Y * wv, wv,
            o.X + center.X * wo, o.Y + center.Y * wo, wo);
    }
}
