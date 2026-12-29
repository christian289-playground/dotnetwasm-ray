using System.Numerics;

/// <summary>Per-sample choices: where on the sun to aim, how to split glass, and how deep to go.</summary>
internal readonly record struct PathSample(Vector3 Light, float Choice, int MaxBounces, float PixelSpread);

/// <summary>Follows one light path through <see cref="Scene"/> and counts the rays it casts.</summary>
internal sealed class Tracer
{
    private const float RefractionIndex = 1.5f;

    private static readonly Vector3 LightTile = new(0.64f, 0.5f, 0.38f);
    private static readonly Vector3 DarkTile = new(0.022f, 0.048f, 0.105f);
    private static readonly Vector3 FloorAverage = new(0.2f, 0.16f, 0.15f);
    private static readonly Vector3 SkyAmbient = new(0.22f, 0.27f, 0.5f);
    private static readonly Vector3 GroundBounce = new(0.24f, 0.13f, 0.1f);

    public long Rays { get; private set; }

    public Vector3 Trace(Vector3 origin, Vector3 direction, in PathSample sample)
    {
        var color = Vector3.Zero;
        var weight = Vector3.One;

        for (var bounce = 0; ; bounce++)
        {
            Rays++;
            var id = Scene.Intersect(origin, direction, out var distance);
            if (id < 0)
            {
                return color + weight * Sky.Radiance(direction);
            }

            var point = origin + direction * distance;

            // Aerial haze melts the far floor into the horizon.
            if (distance > 13f)
            {
                var haze = 1f - MathF.Exp((13f - distance) * 0.05f);
                color += weight * haze * Sky.Haze(direction);
                weight *= 1f - haze;
            }

            if (id == Scene.FloorId)
            {
                // Geometric mean of the pixel's stretched footprint; accumulation resolves the rest.
                var footprint = sample.PixelSpread * distance / MathF.Sqrt(MathF.Max(-direction.Y, 0.04f));
                var albedo = Vector3.Lerp(DarkTile, LightTile, Checker(point.X, point.Z, footprint));
                var reflectance = 0.09f + 0.91f * Pow5(1f + direction.Y);
                var light = Illuminate(point, Vector3.UnitY, id, sample.Light, out _);
                color += weight * (1f - reflectance) * albedo * light;
                weight *= reflectance;
                direction.Y = -direction.Y;
                origin = new Vector3(point.X, Scene.Epsilon, point.Z);
            }
            else
            {
                var (finish, tint) = Scene.Surface(id);
                var normal = Scene.Normal(id, point);
                switch (finish)
                {
                    case Finish.Glass:
                        Refract(point, normal, tint, sample.Choice + bounce * 0.618034f, ref origin, ref direction, ref weight);
                        break;

                    case Finish.Metal:
                        var facing = Math.Clamp(-Vector3.Dot(direction, normal), 0f, 1f);
                        weight *= tint + (Vector3.One - tint) * Pow5(1f - facing);
                        direction = Vector3.Reflect(direction, normal);
                        origin = point + normal * Scene.Epsilon;
                        break;

                    default:
                        var cosine = Math.Clamp(-Vector3.Dot(direction, normal), 0f, 1f);
                        var fresnel = 0.045f + 0.955f * Pow5(1f - cosine);
                        var diffuse = tint * Illuminate(point, normal, id, sample.Light, out var visibility);
                        var half = Vector3.Normalize(sample.Light - direction);
                        var highlight = MathF.Max(Vector3.Dot(normal, half), 0f);
                        for (var i = 0; i < 7; i++)
                        {
                            highlight *= highlight; // exponent 128
                        }

                        color += weight * ((1f - fresnel) * diffuse + Sky.SunColor * (0.7f * highlight * visibility));
                        weight *= fresnel;
                        direction = Vector3.Reflect(direction, normal);
                        origin = point + normal * Scene.Epsilon;
                        break;
                }
            }

            if (MathF.Max(weight.X, MathF.Max(weight.Y, weight.Z)) < 0.015f)
            {
                return color;
            }

            if (bounce >= sample.MaxBounces)
            {
                // Out of bounces: approximate the rest with the environment instead of going black.
                return color + weight * (direction.Y > 0f ? Sky.Lookup(direction) : FloorAverage);
            }
        }
    }

    private Vector3 Illuminate(Vector3 point, Vector3 normal, int id, Vector3 light, out float visibility)
    {
        var facing = Vector3.Dot(normal, light);
        visibility = 0f;
        if (facing > 0f)
        {
            Rays++;
            visibility = Scene.Visibility(point + normal * Scene.Epsilon, light);
        }

        var ambient = Vector3.Lerp(GroundBounce, SkyAmbient, normal.Y * 0.5f + 0.5f);
        return Sky.SunColor * (MathF.Max(facing, 0f) * visibility) + ambient * Scene.Openness(point, normal, id);
    }

    private static void Refract(
        Vector3 point, Vector3 normal, Vector3 tint, float choice,
        ref Vector3 origin, ref Vector3 direction, ref Vector3 weight)
    {
        var inside = Vector3.Dot(direction, normal) > 0f;
        if (inside)
        {
            normal = -normal;
        }

        var ratio = inside ? RefractionIndex : 1f / RefractionIndex;
        var cosine = Math.Clamp(-Vector3.Dot(direction, normal), 0f, 1f);
        var k = 1f - ratio * ratio * (1f - cosine * cosine);
        var reflectance = k < 0f ? 1f : 0.04f + 0.96f * Pow5(1f - (inside ? MathF.Sqrt(k) : cosine));

        // Each sample takes one branch with Fresnel probability; accumulation blends the two.
        if (k < 0f || choice - MathF.Floor(choice) < reflectance)
        {
            direction = Vector3.Reflect(direction, normal);
            origin = point + normal * Scene.Epsilon;
            return;
        }

        direction = Vector3.Normalize(direction * ratio + normal * (ratio * cosine - MathF.Sqrt(k)));
        origin = point - normal * Scene.Epsilon;
        if (inside)
        {
            weight *= tint;
        }
    }

    /// <summary>Box-filtered checkerboard (after Inigo Quilez), so the horizon does not shimmer.</summary>
    private static float Checker(float x, float z, float width)
    {
        width = MathF.Max(width, 0.001f);
        var fx = (Triangle((x - 0.5f * width) * 0.5f) - Triangle((x + 0.5f * width) * 0.5f)) * 2f / width;
        var fz = (Triangle((z - 0.5f * width) * 0.5f) - Triangle((z + 0.5f * width) * 0.5f)) * 2f / width;
        return 0.5f - 0.5f * fx * fz;
    }

    private static float Triangle(float value) => MathF.Abs(value - MathF.Floor(value) - 0.5f);

    private static float Pow5(float value)
    {
        var square = value * value;
        return square * square * value;
    }
}
