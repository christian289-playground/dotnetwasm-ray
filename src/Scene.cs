using System.Numerics;

internal enum Finish
{
    Lacquer,
    Metal,
    Glass,
}

internal readonly record struct Sphere(Vector3 Center, float Radius, Finish Finish, Vector3 Color);

/// <summary>
/// The still life on the checker floor. Object ids: 0 is the floor, 1..N the spheres, followed by the
/// cube and the column.
/// </summary>
internal static class Scene
{
    public const float Epsilon = 0.001f;
    public const int FloorId = 0;

    private static readonly Sphere[] Spheres =
    [
        new(new(0f, 1.15f, -0.35f), 1.15f, Finish.Metal, new(0.92f, 0.93f, 0.95f)),     // chrome centrepiece
        new(new(2.2f, 0.75f, 0.45f), 0.75f, Finish.Lacquer, new(0.82f, 0.045f, 0.025f)), // vermilion
        new(new(0.95f, 0.56f, 1.75f), 0.56f, Finish.Glass, new(0.86f, 0.98f, 0.95f)),
        new(new(-2.3f, 1.62f, -0.25f), 0.34f, Finish.Metal, new(1f, 0.68f, 0.25f)),     // gold, on the cube
        new(new(-1.1f, 0.4f, 1.4f), 0.4f, Finish.Metal, new(0.95f, 0.52f, 0.36f)),      // copper
        new(new(-3.1f, 0.9f, -2.4f), 0.9f, Finish.Lacquer, new(0.012f, 0.055f, 0.55f)), // cobalt
        new(new(3.1f, 2.22f, -1.7f), 0.34f, Finish.Lacquer, new(0.95f, 0.45f, 0.012f)), // saffron, on the column
        new(new(1.85f, 0.2f, 1.9f), 0.2f, Finish.Lacquer, new(0.05f, 0.62f, 0.4f)),
        new(new(-0.2f, 0.17f, 2.3f), 0.17f, Finish.Lacquer, new(0.72f, 0.02f, 0.3f)),
        new(new(-2.35f, 0.26f, 1.5f), 0.26f, Finish.Lacquer, new(0.9f, 0.23f, 0.008f)),
        new(new(1.5f, 0.35f, -2.3f), 0.35f, Finish.Lacquer, new(0.2f, 0.05f, 0.55f)),
        new(new(-10f, 1.6f, -15f), 1.6f, Finish.Lacquer, new(0.6f, 0.06f, 0.18f)),      // distant orbs
        new(new(12f, 1.1f, -13f), 1.1f, Finish.Metal, new(0.9f, 0.55f, 0.3f)),
    ];

    private static readonly int CubeId = Spheres.Length + 1;
    private static readonly int ColumnId = Spheres.Length + 2;

    private static readonly Vector3 CubeCenter = new(-2.3f, 0.64f, -0.25f);
    private static readonly Vector3 CubeHalf = new(0.64f);
    private static readonly float CubeCos = MathF.Cos(0.56f);
    private static readonly float CubeSin = MathF.Sin(0.56f);
    private static readonly Vector3 CubeColor = new(0.004f, 0.2f, 0.23f);

    private const float ColumnX = 3.1f;
    private const float ColumnZ = -1.7f;
    private const float ColumnRadius = 0.46f;
    private const float ColumnHeight = 1.88f;
    private static readonly Vector3 ColumnColor = new(0.3f, 0.035f, 0.2f);

    // Spheres standing in for every object when estimating how much of the sky a point can see.
    private static readonly (int Id, Vector3 Center, float Radius)[] Occluders =
    [
        .. Spheres.Select((sphere, i) => (i + 1, sphere.Center, sphere.Radius)),
        (CubeId, CubeCenter, 0.68f),
        (ColumnId, new(ColumnX, 0.46f, ColumnZ), ColumnRadius),
        (ColumnId, new(ColumnX, 1.38f, ColumnZ), ColumnRadius),
    ];

    public static (Finish Finish, Vector3 Color) Surface(int id)
    {
        if (id == CubeId)
        {
            return (Finish.Lacquer, CubeColor);
        }

        if (id == ColumnId)
        {
            return (Finish.Lacquer, ColumnColor);
        }

        ref readonly var sphere = ref Spheres[id - 1];
        return (sphere.Finish, sphere.Color);
    }

    public static int Intersect(Vector3 origin, Vector3 direction, out float nearest)
    {
        var id = -1;
        nearest = float.MaxValue;
        if (direction.Y < -1e-5f)
        {
            var floor = -origin.Y / direction.Y;
            if (floor > 0f)
            {
                nearest = floor;
                id = FloorId;
            }
        }

        for (var i = 0; i < Spheres.Length; i++)
        {
            var hit = HitSphere(origin, direction, in Spheres[i]);
            if (hit < nearest)
            {
                nearest = hit;
                id = i + 1;
            }
        }

        var cube = HitCube(origin, direction);
        if (cube < nearest)
        {
            nearest = cube;
            id = CubeId;
        }

        var column = HitColumn(origin, direction);
        if (column < nearest)
        {
            nearest = column;
            id = ColumnId;
        }

        return id;
    }

    /// <summary>Fraction of sunlight reaching a point; glass lets most of it through.</summary>
    public static float Visibility(Vector3 origin, Vector3 direction)
    {
        if (HitCube(origin, direction) < float.MaxValue || HitColumn(origin, direction) < float.MaxValue)
        {
            return 0f;
        }

        var visibility = 1f;
        for (var i = 0; i < Spheres.Length; i++)
        {
            ref readonly var sphere = ref Spheres[i];
            if (HitSphere(origin, direction, in sphere) < float.MaxValue)
            {
                if (sphere.Finish != Finish.Glass)
                {
                    return 0f;
                }

                visibility *= 0.68f;
            }
        }

        return visibility;
    }

    /// <summary>Analytic ambient occlusion: darkens contacts and crevices.</summary>
    public static float Openness(Vector3 point, Vector3 normal, int self)
    {
        var open = 1f;
        foreach (var (id, center, radius) in Occluders)
        {
            if (id == self)
            {
                continue;
            }

            var offset = center - point;
            var toward = Vector3.Dot(normal, offset);
            if (toward > 0f)
            {
                var square = offset.LengthSquared();
                open *= 1f - MathF.Min(toward * radius * radius / (square * MathF.Sqrt(square)), 0.92f);
            }
        }

        return open;
    }

    public static Vector3 Normal(int id, Vector3 point)
    {
        if (id == CubeId)
        {
            var local = ToCube(point - CubeCenter);
            var size = Vector3.Abs(local);
            var face = size.X > size.Y && size.X > size.Z ? new Vector3(MathF.Sign(local.X), 0f, 0f)
                : size.Y > size.Z ? new Vector3(0f, MathF.Sign(local.Y), 0f)
                : new Vector3(0f, 0f, MathF.Sign(local.Z));
            return new Vector3(CubeCos * face.X + CubeSin * face.Z, face.Y, CubeCos * face.Z - CubeSin * face.X);
        }

        // A computed hit is not exactly on the radius. Reflecting with a non-unit normal
        // amplifies that error on each bounce, and HitSphere assumes a unit ray.
        if (id == ColumnId)
        {
            return point.Y > ColumnHeight - Epsilon
                ? Vector3.UnitY
                : Vector3.Normalize(new Vector3(point.X - ColumnX, 0f, point.Z - ColumnZ));
        }

        return Vector3.Normalize(point - Spheres[id - 1].Center);
    }

    // The hit routines return float.MaxValue for a miss.
    private static float HitSphere(Vector3 origin, Vector3 direction, in Sphere sphere)
    {
        var offset = origin - sphere.Center;
        var b = Vector3.Dot(offset, direction);
        var c = offset.LengthSquared() - sphere.Radius * sphere.Radius;
        if (c > 0f && b > 0f)
        {
            return float.MaxValue;
        }

        var discriminant = b * b - c;
        if (discriminant < 0f)
        {
            return float.MaxValue;
        }

        var root = MathF.Sqrt(discriminant);
        var near = -b - root;
        if (near > Epsilon)
        {
            return near;
        }

        var far = root - b;
        return far > Epsilon ? far : float.MaxValue;
    }

    private static Vector3 ToCube(Vector3 v) =>
        new(CubeCos * v.X - CubeSin * v.Z, v.Y, CubeSin * v.X + CubeCos * v.Z);

    private static float HitCube(Vector3 origin, Vector3 direction)
    {
        var start = ToCube(origin - CubeCenter);
        var inverse = Vector3.One / ToCube(direction);
        var first = (-CubeHalf - start) * inverse;
        var second = (CubeHalf - start) * inverse;
        var low = Vector3.Min(first, second);
        var high = Vector3.Max(first, second);
        var near = MathF.Max(low.X, MathF.Max(low.Y, low.Z));
        var far = MathF.Min(high.X, MathF.Min(high.Y, high.Z));
        return near > Epsilon && near <= far ? near : float.MaxValue;
    }

    private static float HitColumn(Vector3 origin, Vector3 direction)
    {
        var x = origin.X - ColumnX;
        var z = origin.Z - ColumnZ;
        var a = direction.X * direction.X + direction.Z * direction.Z;
        var b = x * direction.X + z * direction.Z;
        var discriminant = b * b - a * (x * x + z * z - ColumnRadius * ColumnRadius);
        if (discriminant < 0f)
        {
            return float.MaxValue;
        }

        var side = (-b - MathF.Sqrt(discriminant)) / a;
        var height = origin.Y + side * direction.Y;
        if (side > Epsilon && height >= 0f && height <= ColumnHeight)
        {
            return side;
        }

        var cap = (ColumnHeight - origin.Y) / direction.Y;
        var capX = x + cap * direction.X;
        var capZ = z + cap * direction.Z;
        return cap > Epsilon && capX * capX + capZ * capZ <= ColumnRadius * ColumnRadius ? cap : float.MaxValue;
    }
}
