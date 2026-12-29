using System.Numerics;

/// <summary>
/// A dusk sky with streaked clouds, painted once into an (azimuth × √elevation) table, plus an analytic
/// sun. Azimuth uses the "diamond angle", which needs no trigonometry.
/// </summary>
internal static class Sky
{
    private const int Width = 768;
    private const int Height = 192;

    // Field order matters: the directions must exist before the table is painted.
    public static readonly Vector3 SunDirection = Vector3.Normalize(new(-0.62f, 0.56f, 0.52f));
    public static readonly Vector3 SunColor = new(2.5f, 1.85f, 1.28f);
    private static readonly Vector3 GlowDirection = Vector3.Normalize(new(0.05f, 0.02f, -1f));
    private static readonly Vector3[] Table = Paint();

    public static Vector3 Radiance(Vector3 direction)
    {
        var color = Lookup(direction);
        var sun = Vector3.Dot(direction, SunDirection);
        if (sun > 0.9f)
        {
            var halo = sun;
            for (var i = 0; i < 7; i++)
            {
                halo *= halo;
            }

            color += new Vector3(1f, 0.55f, 0.24f) * halo;
            if (sun > 0.9995f)
            {
                color += SunColor * 6f;
            }
        }

        return color;
    }

    public static Vector3 Haze(Vector3 direction) => Lookup(new Vector3(direction.X, 0.015f, direction.Z));

    /// <summary>Bilinear table lookup; only the X:Z ratio and Y of the direction matter.</summary>
    public static Vector3 Lookup(Vector3 direction)
    {
        var span = MathF.Abs(direction.X) + MathF.Abs(direction.Z);
        var p = span > 1e-6f ? direction.X / span : 0f;
        var x = (direction.Z >= 0f ? 1f - p : 3f + p) * 0.25f * Width - 0.5f;
        var y = MathF.Sqrt(Math.Clamp(direction.Y, 0f, 1f)) * (Height - 1);

        var column = (int)MathF.Floor(x);
        var row = (int)y;
        var tx = x - column;
        var left = (column + Width) % Width;
        var right = (left + 1) % Width;
        var lower = row * Width;
        var upper = Math.Min(row + 1, Height - 1) * Width;
        return Vector3.Lerp(
            Vector3.Lerp(Table[lower + left], Table[lower + right], tx),
            Vector3.Lerp(Table[upper + left], Table[upper + right], tx),
            y - row);
    }

    private static Vector3[] Paint()
    {
        var table = new Vector3[Width * Height];
        for (var row = 0; row < Height; row++)
        {
            var v = row / (float)(Height - 1);
            var elevation = v * v;
            var length = MathF.Sqrt(1f - elevation * elevation);
            for (var column = 0; column < Width; column++)
            {
                var angle = (column + 0.5f) * 4f / Width;
                var p = angle < 2f ? 1f - angle : angle - 3f;
                var q = (angle < 2f ? 1f : -1f) * (1f - MathF.Abs(p));
                var scale = length / MathF.Sqrt(p * p + q * q);
                table[row * Width + column] = Color(new Vector3(p * scale, elevation, q * scale));
            }
        }

        return table;
    }

    private static Vector3 Color(Vector3 direction)
    {
        var height = direction.Y;
        var color = Vector3.Lerp(new(0.96f, 0.29f, 0.15f), new(0.21f, 0.085f, 0.29f), Smooth(0f, 0.17f, height));
        color = Vector3.Lerp(color, new(0.018f, 0.042f, 0.17f), Smooth(0.09f, 0.6f, height));

        var glow = MathF.Max(Vector3.Dot(direction, GlowDirection), 0f);
        var focus = glow * glow * glow * glow;
        color += new Vector3(1.15f, 0.5f, 0.12f) * (focus * focus * MathF.Exp(-height * 8f));
        color += new Vector3(0.4f, 0.09f, 0.15f) * (glow * glow * MathF.Exp(-height * 11f));

        // A flat cloud deck seen in perspective, stretched into long streaks.
        var perspective = 1f / (height + 0.11f);
        var x = direction.X * perspective * 0.55f;
        var z = direction.Z * perspective * 1.5f;
        var density = Fbm(x, z, 5);
        var cover = Smooth(0.47f, 0.7f, density) * Smooth(0.012f, 0.07f, height) * (1f - Smooth(0.35f, 0.75f, height));
        if (cover > 0f)
        {
            var rim = density - Fbm(x + GlowDirection.X * 0.16f, z + GlowDirection.Z * 0.16f, 4);
            var lit = Math.Clamp(rim * 5f + 0.4f + focus * 0.5f, 0f, 1f) * (1f - 0.7f * Smooth(0.1f, 0.45f, height));
            var cloud = Vector3.Lerp(new(0.11f, 0.045f, 0.17f), new(1.35f, 0.4f, 0.3f), lit);
            color = Vector3.Lerp(color, cloud, cover * 0.92f);
        }

        return color;
    }

    private static float Smooth(float from, float to, float value)
    {
        var t = Math.Clamp((value - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Fbm(float x, float y, int octaves)
    {
        var sum = 0f;
        var amplitude = 0.5f;
        for (var i = 0; i < octaves; i++)
        {
            sum += Noise(x, y) * amplitude;
            (x, y) = (x * 1.6f + y * 1.2f, y * 1.6f - x * 1.2f);
            amplitude *= 0.5f;
        }

        return sum;
    }

    private static float Noise(float x, float y)
    {
        var ix = (int)MathF.Floor(x);
        var iy = (int)MathF.Floor(y);
        var tx = x - ix;
        var ty = y - iy;
        tx *= tx * (3f - 2f * tx);
        ty *= ty * (3f - 2f * ty);
        return float.Lerp(
            float.Lerp(Lattice(ix, iy), Lattice(ix + 1, iy), tx),
            float.Lerp(Lattice(ix, iy + 1), Lattice(ix + 1, iy + 1), tx),
            ty);
    }

    private static float Lattice(int x, int y)
    {
        var h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return (h ^ (h >> 16)) * (1f / 4294967296f);
    }
}
