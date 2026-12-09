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
    /// Paths are always bounded to stored segments. A shared endpoint counts if it is isolated from collinear
    /// overlaps between the same two axes. Self-intersections of one axis are ignored.</summary>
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
                var crossing = NearestCrossing(axes[i].Segments, axes[j].Segments, point);
                if (crossing is { } match && (best is null || match.Distance < best.Value.Distance))
                    best = new(axes[i].Axis, axes[j].Axis, match.Point, match.Distance);
            }
        }
        return best;
    }

    private readonly record struct AxisSegment(Vector2d Start, Vector2d End, Vector2d Direction, bool Bounded);

    private readonly record struct SegmentContact(Vector2d Start, Vector2d End)
    {
        public bool IsPoint => Start == End;

        public bool Covers(Vector2d point, AxisSegment first, AxisSegment second)
        {
            if (point == Start || point == End) return true;

            var direction = Subtract(End, Start);
            bool useX = Math.Abs(direction.X) >= Math.Abs(direction.Y);
            var coordinate = useX ? point.X : point.Y;
            var start = useX ? Start.X : Start.Y;
            var end = useX ? End.X : End.Y;
            if (coordinate < Math.Min(start, end) || coordinate > Math.Max(start, end)) return false;

            double denominator = Cross(first.Direction, second.Direction);
            if (denominator == 0) return Cross(Subtract(point, Start), direction) == 0;

            // Test the intersection on its source line before division can round it off the overlap.
            double numerator = Cross(Subtract(second.Start, first.Start), second.Direction);
            double startSide = Cross(Subtract(first.Start, Start), direction) * denominator;
            double directionSide = Cross(first.Direction, direction) * numerator;
            return double.IsFinite(startSide) && startSide == -directionSide;
        }
    }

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
            if (Dot(direction, direction) != 0) yield return new(XY(line.Start), XY(line.End), direction, segmentOnly);
            yield break;
        }

        var points = axis.Path!.Points;
        for (int i = 1; i < points.Count; i++)
        {
            var direction = XY(points[i] - points[i - 1]);
            if (Dot(direction, direction) != 0) yield return new(XY(points[i - 1]), XY(points[i]), direction, true);
        }
    }

    private static (Vector2d Point, double Distance)? NearestCrossing(AxisSegment[] first, AxisSegment[] second, Vector2d query)
    {
        (Vector2d Point, double Distance, AxisSegment Left, AxisSegment Right)? nearest = null;
        List<SegmentContact>? overlaps = null;
        foreach (var (contact, left, right) in Contacts(first, second))
        {
            if (contact.IsPoint)
                Consider(contact.Start, left, right);
            else
                (overlaps ??= []).Add(contact);
        }

        // Only rescan this pair if a shared interval covers its closest point contact.
        if (overlaps is not null && nearest is { } match && IsCovered(match.Point, match.Left, match.Right, overlaps))
        {
            nearest = null;
            foreach (var (contact, left, right) in Contacts(first, second))
            {
                if (contact.IsPoint && !IsCovered(contact.Start, left, right, overlaps))
                    Consider(contact.Start, left, right);
            }
        }
        return nearest is { } crossing ? (crossing.Point, crossing.Distance) : null;

        void Consider(Vector2d point, AxisSegment left, AxisSegment right)
        {
            double distance = Distance(query, point);
            if (nearest is null || distance < nearest.Value.Distance) nearest = (point, distance, left, right);
        }
    }

    private static bool IsCovered(Vector2d point, AxisSegment left, AxisSegment right, List<SegmentContact> overlaps)
    {
        foreach (var overlap in overlaps)
            if (overlap.Covers(point, left, right)) return true;
        return false;
    }

    private static IEnumerable<(SegmentContact Contact, AxisSegment Left, AxisSegment Right)> Contacts(
        AxisSegment[] first, AxisSegment[] second)
    {
        foreach (var left in first)
        {
            foreach (var right in second)
            {
                if (Intersection(left, right) is { } contact) yield return (contact, left, right);
            }
        }
    }

    private static SegmentContact? Intersection(AxisSegment first, AxisSegment second)
    {
        Vector2d? sharedEndpoint = null;
        if (first.Start == second.Start || first.Start == second.End) sharedEndpoint = first.Start;
        else if (first.End == second.Start || first.End == second.End) sharedEndpoint = first.End;

        Vector2d delta = Subtract(second.Start, first.Start);
        Vector2d u = first.Direction, v = second.Direction;
        double denominator = Cross(u, v);
        if (denominator != 0)
        {
            if (sharedEndpoint is { } endpoint) return new(endpoint, endpoint);
            double t = Cross(delta, v) / denominator;
            double s = Cross(delta, u) / denominator;
            if (first.Bounded && (t < 0 || t > 1) || second.Bounded && (s < 0 || s > 1)) return null;
            var point = s is 0 or 1 ? Along(second, s) : Along(first, t);
            return new(point, point);
        }

        if (sharedEndpoint is null && Cross(delta, u) != 0) return null;
        if (!first.Bounded) return second.Bounded ? new(second.Start, second.End) : null;
        if (!second.Bounded) return new(first.Start, first.End);

        // Compare stored endpoints along the dominant coordinate to keep endpoint contacts exact.
        bool useX = Math.Abs(u.X) >= Math.Abs(u.Y);
        var (firstStart, firstEnd) = OrderedEndpoints(first);
        var (secondStart, secondEnd) = OrderedEndpoints(second);
        var start = Coordinate(firstStart) >= Coordinate(secondStart) ? firstStart : secondStart;
        var end = Coordinate(firstEnd) <= Coordinate(secondEnd) ? firstEnd : secondEnd;
        int order = Coordinate(start).CompareTo(Coordinate(end));
        if (order > 0) return null;
        if (order == 0) return new(start, start);
        return new(start, end);

        double Coordinate(Vector2d point) => useX ? point.X : point.Y;

        (Vector2d Start, Vector2d End) OrderedEndpoints(AxisSegment segment) =>
            Coordinate(segment.Start) <= Coordinate(segment.End) ? (segment.Start, segment.End) : (segment.End, segment.Start);
    }

    private static Vector2d Along(AxisSegment segment, double t) =>
        t switch
        {
            0 => segment.Start,
            1 => segment.End,
            _ => new(segment.Start.X + t * segment.Direction.X, segment.Start.Y + t * segment.Direction.Y),
        };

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
