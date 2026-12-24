using IOScene;

namespace IOCoord;

internal static class PlacedTriangleWinding
{
    internal static bool IsMirrored(Transform3d transform)
    {
        // Positive rescaling of each column preserves determinant sign without overflowing
        // or underflowing the products for otherwise usable non-uniform placements.
        var x = ScaleAxis(transform.XAxis);
        var y = ScaleAxis(transform.YAxis);
        var z = ScaleAxis(transform.ZAxis);
        return Vector3d.Dot(Vector3d.Cross(x, y), z) < 0;

        static Vector3d ScaleAxis(Vector3d axis)
        {
            double scale = Math.Max(Math.Abs(axis.X), Math.Max(Math.Abs(axis.Y), Math.Abs(axis.Z)));
            return scale > 0 ? axis / scale : axis;
        }
    }
}
