using IOScene;

namespace IOCoord;

/// <summary>A grid axis and the distance to it in the XY plane.</summary>
/// <param name="Line">The nearest axis.</param>
/// <param name="Distance">Distance in metres.</param>
public readonly record struct GridLineMatch(SceneGridLine Line, double Distance);

/// <summary>A unique intersection of two axes in the XY plane.</summary>
/// <param name="First">First axis.</param>
/// <param name="Second">Second axis.</param>
/// <param name="Point">The intersection in scene XY coordinates.</param>
/// <param name="Distance">Distance from the query in metres.</param>
public readonly record struct GridIntersection(SceneGridLine First, SceneGridLine Second, Vector2d Point, double Distance);

/// <summary>An authored axis, identified by its original line or path rather than its label or a segment.</summary>
public sealed class GridAxis
{
    internal GridAxis(SceneGridLine line) => Line = line;
    internal GridAxis(SceneGridPath path) => Path = path;

    /// <summary>The straight axis, or null for a path.</summary>
    public SceneGridLine? Line { get; }

    /// <summary>The path axis, or null for a straight line.</summary>
    public SceneGridPath? Path { get; }

    /// <summary>The label of the authored axis.</summary>
    public string Name => Line?.Name ?? Path!.Name;
}

/// <summary>The closest point on an authored axis in the XY plane.</summary>
/// <param name="Axis">The original axis.</param>
/// <param name="Point">Closest point in scene XY coordinates.</param>
/// <param name="Distance">Distance from the query in metres.</param>
public readonly record struct GridAxisMatch(GridAxis Axis, Vector2d Point, double Distance);

/// <summary>A unique intersection of distinct authored axes in the XY plane.</summary>
/// <param name="First">First axis.</param>
/// <param name="Second">Second axis.</param>
/// <param name="Point">The intersection in scene XY coordinates.</param>
/// <param name="Distance">Distance from the query in metres.</param>
public readonly record struct GridAxisIntersection(GridAxis First, GridAxis Second, Vector2d Point, double Distance);

/// <summary>Queries the projected XY axes of a scene grid.</summary>
public static class SceneGrid
{
    /// <summary>Finds the nearest axis in the XY plane, or null when the grid has no axes of nonzero length.</summary>
    /// <param name="grid">The scene grid to search.</param>
    /// <param name="point">Query point in scene metres.</param>
    /// <param name="segmentOnly">Use the stored segment lengths instead of extending axes.</param>
    public static GridLineMatch? NearestLine(SceneGridSystem grid, Vector2d point, bool segmentOnly = false)
    {
        ArgumentNullException.ThrowIfNull(grid);
        RequireFinite(point);
        GridLineMatch? best = null;
        foreach (var line in grid.Lines)
        {
            var start = XY(line.Start);
            var direction = XY(line.End - line.Start);
            double lengthSquared = Dot(direction, direction);
            if (lengthSquared == 0) continue;
            double t = Dot(new(point.X - start.X, point.Y - start.Y), direction) / lengthSquared;
            if (segmentOnly) t = Math.Clamp(t, 0, 1);
            double distance = Distance(point, new(start.X + t * direction.X, start.Y + t * direction.Y));
            if (best is null || distance < best.Value.Distance) best = new(line, distance);
        }
        return best;
    }

    /// <summary>Finds the nearest crossing of extended axes in the XY plane, or null when there is no crossing.</summary>
    /// <param name="grid">The scene grid to search.</param>
    /// <param name="point">Query point in scene metres.</param>
    public static GridIntersection? NearestIntersection(SceneGridSystem grid, Vector2d point)
    {
        ArgumentNullException.ThrowIfNull(grid);
        RequireFinite(point);
        GridIntersection? best = null;
        for (int i = 0; i < grid.Lines.Count; i++)
        {
            var first = grid.Lines[i];
            var a = XY(first.Start);
            var u = XY(first.End - first.Start);
            for (int j = i + 1; j < grid.Lines.Count; j++)
            {
                var second = grid.Lines[j];
                var b = XY(second.Start);
                var v = XY(second.End - second.Start);
                double denominator = Cross(u, v);
                if (denominator == 0) continue;
                double t = Cross(new(b.X - a.X, b.Y - a.Y), v) / denominator;
                var intersection = new Vector2d(a.X + t * u.X, a.Y + t * u.Y);
                double distance = Distance(point, intersection);
                if (best is null || distance < best.Value.Distance) best = new(first, second, intersection, distance);
            }
        }
        return best;
    }

    /// <summary>Finds the nearest authored line or path and its closest point in the XY plane, or null when
    /// no nonzero projected segment exists. Paths are always bounded to their stored segments.</summary>
    /// <param name="grid">The scene grid to search.</param>
    /// <param name="point">Query point in scene metres.</param>
    /// <param name="segmentOnly">Bound straight axes to their stored endpoints as well.</param>
    public static GridAxisMatch? NearestAxis(SceneGridSystem grid, Vector2d point, bool segmentOnly = false)
    {
        ArgumentNullException.ThrowIfNull(grid);
        RequireFinite(point);
        GridAxisMatch? best = null;
        foreach (var axis in Axes(grid))
        {
            foreach (var segment in Segments(axis, segmentOnly))
            {
                double t = Dot(Subtract(point, segment.Start), segment.Direction) / Dot(segment.Direction, segment.Direction);
                if (segment.Bounded) t = Math.Clamp(t, 0, 1);
                Vector2d closest = Along(segment, t);
                double distance = Distance(point, closest);
                if (best is null || distance < best.Value.Distance) best = new(axis, closest, distance);
            }
        }
        return best;
    }

    /// <summary>Finds the nearest unique intersection of distinct authored axes in the XY plane.
    /// Paths are always bounded to stored segments. Collinear overlaps and self-intersections of a single axis
    /// are not crossings. A single shared endpoint of two bounded collinear segments is a crossing.</summary>
    /// <param name="grid">The scene grid to search.</param>
    /// <param name="point">Query point in scene metres.</param>
    /// <param name="segmentOnly">Bound straight axes to their stored endpoints as well.</param>
    public static GridAxisIntersection? NearestAxisIntersection(SceneGridSystem grid, Vector2d point, bool segmentOnly = false)
    {
        ArgumentNullException.ThrowIfNull(grid);
        RequireFinite(point);
        var axes = Axes(grid).Select(axis => (Axis: axis, Segments: Segments(axis, segmentOnly).ToArray())).ToArray();
        GridAxisIntersection? best = null;
        for (int i = 0; i < axes.Length; i++)
        {
            for (int j = i + 1; j < axes.Length; j++)
            {
                foreach (var first in axes[i].Segments)
                {
                    foreach (var second in axes[j].Segments)
                    {
                        if (Intersection(first, second) is not Vector2d crossing) continue;
                        double distance = Distance(point, crossing);
                        if (best is null || distance < best.Value.Distance)
                            best = new(axes[i].Axis, axes[j].Axis, crossing, distance);
                    }
                }
            }
        }
        return best;
    }

    private readonly record struct AxisSegment(Vector2d Start, Vector2d Direction, bool Bounded);

    private static IEnumerable<GridAxis> Axes(SceneGridSystem grid)
    {
        foreach (var line in grid.Lines) yield return new GridAxis(line);
        if (grid.Paths is null) yield break;
        foreach (var path in grid.Paths) yield return new GridAxis(path);
    }

    private static IEnumerable<AxisSegment> Segments(GridAxis axis, bool segmentOnly)
    {
        if (axis.Line is { } line)
        {
            var direction = XY(line.End - line.Start);
            var start = XY(line.Start);
            if (Dot(direction, direction) != 0) yield return new(start, direction, segmentOnly);
            yield break;
        }

        var points = axis.Path!.Points;
        for (int i = 1; i < points.Count; i++)
        {
            var start = XY(points[i - 1]);
            var direction = XY(points[i] - points[i - 1]);
            if (Dot(direction, direction) != 0) yield return new(start, direction, true);
        }
    }

    private static Vector2d? Intersection(AxisSegment first, AxisSegment second)
    {
        Vector2d delta = Subtract(second.Start, first.Start);
        Vector2d u = first.Direction, v = second.Direction;
        double denominator = Cross(u, v);
        if (denominator != 0)
        {
            double t = Cross(delta, v) / denominator;
            double s = Cross(delta, u) / denominator;
            if (first.Bounded && (t < 0 || t > 1) || second.Bounded && (s < 0 || s > 1)) return null;
            return Along(first, t);
        }

        // Only a single contact point, not an interval of overlap, is a unique collinear intersection.
        if (!first.Bounded || !second.Bounded || Cross(delta, u) != 0) return null;
        double squared = Dot(u, u);
        double t0 = Dot(delta, u) / squared;
        double t1 = Dot(Subtract(Along(second, 1), first.Start), u) / squared;
        double min = Math.Max(0, Math.Min(t0, t1));
        double max = Math.Min(1, Math.Max(t0, t1));
        return min == max ? Along(first, min) : null;
    }

    private static Vector2d Along(AxisSegment segment, double t) =>
        new(segment.Start.X + t * segment.Direction.X, segment.Start.Y + t * segment.Direction.Y);

    private static Vector2d Subtract(Vector2d a, Vector2d b) => new(a.X - b.X, a.Y - b.Y);

    private static Vector2d XY(Vector3d point)
    {
        var xy = new Vector2d(point.X, point.Y);
        RequireFinite(xy);
        return xy;
    }

    private static void RequireFinite(Vector2d point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            throw new ArgumentException("Grid coordinates must be finite.");
    }

    private static double Distance(Vector2d a, Vector2d b) => SceneMeasure.Distance(new(a.X, a.Y, 0), new(b.X, b.Y, 0));

    private static double Dot(Vector2d a, Vector2d b) => a.X * b.X + a.Y * b.Y;

    private static double Cross(Vector2d a, Vector2d b) => a.X * b.Y - a.Y * b.X;
}
