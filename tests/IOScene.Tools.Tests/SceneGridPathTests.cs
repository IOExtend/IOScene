using IOCoord;

namespace IOScene.Tools.Tests;

public class SceneGridPathTests
{
    [Fact]
    public void PathOnlyNearestAndCrossingKeepAuthoredIdentity()
    {
        var a = new SceneGridPath { Name = "A", Points = [new(0, 0, 5), new(2, 0, 5), new(2, 2, 5)] };
        var b = new SceneGridPath { Name = "B", Points = [new(1, -1, 7), new(1, 1, 7)] };
        var grid = new SceneGridSystem { Paths = [a, b] };

        // Legacy line-only APIs do not change.
        Assert.Null(SceneGrid.NearestLine(grid, new(1, 0)));
        Assert.Null(SceneGrid.NearestIntersection(grid, new(1, 0)));

        var nearest = SceneGrid.NearestAxis(grid, new(2.5, 1))!.Value;
        Assert.Same(a, nearest.Axis.Path);
        Assert.Null(nearest.Axis.Line);
        Assert.Equal("A", nearest.Axis.Name);
        Assert.Equal(new Vector2d(2, 1), nearest.Point);
        Assert.Equal(0.5, nearest.Distance);

        var crossing = SceneGrid.NearestAxisIntersection(grid, new(1, 0.25))!.Value;
        Assert.Same(a, crossing.First.Path);
        Assert.Same(b, crossing.Second.Path);
        Assert.Equal(new Vector2d(1, 0), crossing.Point);
        Assert.Equal(0.25, crossing.Distance);
    }

    [Fact]
    public void LineCanExtendButPathAlwaysStopsAtItsEndpoint()
    {
        var path = new SceneGridPath { Name = "P", Points = [new(0, 0, 0), new(1, 0, 0)] };
        var line = new SceneGridLine { Name = "L", Start = new(0.5, 1, 0), End = new(0.5, 2, 0) };
        var grid = new SceneGridSystem { Lines = [line], Paths = [path] };
        var crossing = SceneGrid.NearestAxisIntersection(grid, new(0.5, 0))!.Value;
        Assert.Same(line, crossing.First.Line);
        Assert.Same(path, crossing.Second.Path);
        Assert.Equal(new Vector2d(0.5, 0), crossing.Point);
        Assert.Null(SceneGrid.NearestAxisIntersection(grid, new(0.5, 0), segmentOnly: true));
        line.Start = new(2, -1, 0);
        line.End = new(2, 1, 0);
        Assert.Null(SceneGrid.NearestAxisIntersection(grid, new(2, 0)));

        var nearest = SceneGrid.NearestAxis(new SceneGridSystem { Paths = [path] }, new(2, 0))!.Value;
        Assert.Equal(new Vector2d(1, 0), nearest.Point);
        Assert.Equal(1, nearest.Distance);
    }

    [Fact]
    public void SharedVertexDegenerateSegmentsAndSelfIntersection()
    {
        var a = new SceneGridPath { Name = "same", Points = [new(0, 0, 0), new(1, 0, 0), new(1, 0, 2), new(1, 1, 0)] };
        var b = new SceneGridPath { Name = "same", Points = [new(1, 0, 0), new(2, 0, 0)] };
        var zero = new SceneGridPath { Points = [new(1, 0, 0), new(1, 0, 3)] };
        var grid = new SceneGridSystem { Paths = [zero, a, b] };
        Assert.Null(SceneGrid.NearestAxis(new SceneGridSystem { Paths = [zero] }, new(1, 0)));
        var crossing = SceneGrid.NearestAxisIntersection(grid, new(1, 0))!.Value;
        Assert.Same(a, crossing.First.Path);
        Assert.Same(b, crossing.Second.Path);
        Assert.Equal(new Vector2d(1, 0), crossing.Point);
        Assert.Equal(0, crossing.Distance);
        Assert.Null(SceneGrid.NearestAxisIntersection(new SceneGridSystem { Paths = [a] }, new(1, 0)));
    }

    [Fact]
    public void CollinearContactIsUniqueButOverlapIsNot()
    {
        var a = new SceneGridPath { Points = [new(0, 0, 0), new(1, 0, 0)] };
        var b = new SceneGridPath { Points = [new(2, 0, 0), new(1, 0, 0)] };
        var grid = new SceneGridSystem { Paths = [a, b] };
        Assert.Equal(new Vector2d(1, 0), SceneGrid.NearestAxisIntersection(grid, new(1, 0))?.Point);
        b.Points[1] = new(0.5, 0, 0);
        Assert.Null(SceneGrid.NearestAxisIntersection(grid, new(1, 0)));
        b.Points[1] = new(1.5, 0, 0);
        Assert.Null(SceneGrid.NearestAxisIntersection(grid, new(1, 0)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedDecimalEndpointIsExactInEitherAxisOrder(bool swap)
    {
        var endpoint = new Vector3d(0.1, 0, 0);
        var a = new SceneGridPath { Points = [Vector3d.Zero, endpoint] };
        var b = new SceneGridPath { Points = [Vector3d.UnitX, endpoint] };
        var grid = new SceneGridSystem { Paths = swap ? [b, a] : [a, b] };

        var crossing = SceneGrid.NearestAxisIntersection(grid, new(0.1, 0))!.Value;

        Assert.Equal(new Vector2d(0.1, 0), crossing.Point);
        Assert.Equal(0, crossing.Distance);
    }

    [Fact]
    public void CoincidentPathsDoNotCrossAtAnInteriorVertex()
    {
        var a = new SceneGridPath { Points = [Vector3d.Zero, Vector3d.UnitX, new(2, 0, 0)] };
        var b = new SceneGridPath { Points = [.. a.Points] };
        var grid = new SceneGridSystem { Paths = [a, b] };

        Assert.Null(SceneGrid.NearestAxisIntersection(grid, new(1, 0)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverlapDoesNotHideASeparateCrossing(bool segmentOnly)
    {
        var line = new SceneGridLine { Start = Vector3d.Zero, End = new(4, 0, 0) };
        var path = new SceneGridPath { Points = [Vector3d.Zero, Vector3d.UnitX, new(2, 1, 0), new(3, -1, 0)] };
        var grid = new SceneGridSystem { Lines = [line], Paths = [path] };

        var crossing = SceneGrid.NearestAxisIntersection(grid, new(1, 0), segmentOnly)!.Value;

        Assert.Same(line, crossing.First.Line);
        Assert.Same(path, crossing.Second.Path);
        Assert.Equal(new Vector2d(2.5, 0), crossing.Point);
    }

    [Fact]
    public void IntersectionInsideAnOverlapIsNotAnIsolatedCrossing()
    {
        var line = new SceneGridLine { Start = new(0, -3, 0), End = new(0, 3, 0) };
        var path = new SceneGridPath { Points = [new(0, -2, 0), new(0, 2, 0), new(1, 2, 0), new(-1, 0, 0)] };
        var grid = new SceneGridSystem { Lines = [line], Paths = [path] };

        Assert.Null(SceneGrid.NearestAxisIntersection(grid, new(0, 1), segmentOnly: true));
    }

[Fact]
    public void RoundedIntersectionOnADiagonalOverlapIsExcluded()
    {
        var line = new SceneGridLine { Start = Vector3d.Zero, End = new(3, 7, 0) };
        var path = new SceneGridPath { Points = [Vector3d.Zero, line.End, new(1, 7, 0), new(1, 0, 0)] };
        var grid = new SceneGridSystem { Lines = [line], Paths = [path] };

        Assert.Null(SceneGrid.NearestAxisIntersection(grid, new(1, 7d / 3)));
    }

    [Fact]
    public void ClosestOfSeveralCrossingsAndLineOnlyParity()
    {
        var path = new SceneGridPath { Points = [new(0, 0, 0), new(2, 0, 0), new(2, 2, 0), new(0, 2, 0)] };
        var line = new SceneGridLine { Start = new(1, -1, 0), End = new(1, 3, 0) };
        var grid = new SceneGridSystem { Lines = [line], Paths = [path] };
        Assert.Equal(new Vector2d(1, 2), SceneGrid.NearestAxisIntersection(grid, new(1, 1.9))?.Point);
        var second = new SceneGridLine { Start = new(0, 0, 0), End = new(2, 0, 0) };
        grid = new SceneGridSystem { Lines = [line, second] };
        var old = SceneGrid.NearestIntersection(grid, new(1, 0.5))!.Value;
        var current = SceneGrid.NearestAxisIntersection(grid, new(1, 0.5))!.Value;
        Assert.Same(old.First, current.First.Line);
        Assert.Same(old.Second, current.Second.Line);
        Assert.Equal(old.Point, current.Point);
        Assert.Equal(old.Distance, current.Distance);
    }
}
