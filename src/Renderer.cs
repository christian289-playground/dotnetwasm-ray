using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

/// <summary>Camera, progressive accumulation and tone mapping for one frame buffer.</summary>
internal sealed class Renderer
{
    private const int TileWidth = 32;
    private const int TileHeight = 16;
    private const float TanHalfFov = 0.364f; // 40 degrees vertically
    private const float Exposure = 0.86f;

    private static readonly Vector3 Target = new(0f, 0.75f, 0f);
    private static readonly float[] Srgb = BuildSrgbTable();
    private static readonly Vector3 SunRight = Vector3.Normalize(Vector3.Cross(Sky.SunDirection, Vector3.UnitY));
    private static readonly Vector3 SunUp = Vector3.Cross(SunRight, Sky.SunDirection);

    private readonly int width;
    private readonly int height;
    private readonly uint[] pixels; // pinned; little-endian, so the bytes read as RGBA
    private readonly Vector3[] sums;
    private readonly int[] tiles;
    private readonly int tileColumns;
    private readonly Tracer tracer = new();

    private Vector3 eye;
    private Vector3 forward;
    private Vector3 right;
    private Vector3 up;
    private int bounces;
    private float lightRadius;
    private int nextTile;
    private int samples;

    public Renderer(int width, int height)
    {
        this.width = width;
        this.height = height;
        pixels = GC.AllocateArray<uint>(width * height, pinned: true);
        sums = new Vector3[width * height];
        tileColumns = (width + TileWidth - 1) / TileWidth;
        tiles = CenterOutOrder(tileColumns, (height + TileHeight - 1) / TileHeight);
    }

    public nint PixelAddress => Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0);

    public double PassProgress => (double)nextTile / tiles.Length;

    public double ComputeMilliseconds { get; private set; }

    public long ComputedRays { get; private set; }

    public void SetView(float yaw, float pitch, float distance, int bounces, float softness)
    {
        var (sinYaw, cosYaw) = MathF.SinCos(float.DegreesToRadians(yaw));
        var (sinPitch, cosPitch) = MathF.SinCos(float.DegreesToRadians(Math.Clamp(pitch, 1f, 80f)));
        eye = Target + Math.Clamp(distance, 5f, 16f) * new Vector3(sinYaw * cosPitch, sinPitch, cosYaw * cosPitch);
        forward = Vector3.Normalize(Target - eye);
        right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        up = Vector3.Cross(right, forward);
        this.bounces = Math.Clamp(bounces, 1, 8);
        lightRadius = 0.2f * Math.Clamp(softness, 0f, 1f);
        Restart();
    }

    public void Restart()
    {
        // Pass zero overwrites every sum, so no buffer clear is needed.
        nextTile = 0;
        samples = 0;
        ComputeMilliseconds = 0;
        ComputedRays = 0;
    }

    /// <summary>One hard-shadowed sample per block: quick enough to follow the pointer.</summary>
    public void Preview(int scale)
    {
        // A choice near one makes glass refract, the dominant branch.
        var sample = new PathSample(Sky.SunDirection, 0.99f, Math.Min(bounces, 2), PixelSpread * scale);
        for (var top = 0; top < height; top += scale)
        {
            var rows = Math.Min(scale, height - top);
            for (var left = 0; left < width; left += scale)
            {
                var columns = Math.Min(scale, width - left);
                var color = tracer.Trace(eye, Direction(left + columns * 0.5f, top + rows * 0.5f), sample);
                var packed = Encode(color * Shade(left, top), 0.5f);
                for (var y = top; y < top + rows; y++)
                {
                    pixels.AsSpan(y * width + left, columns).Fill(packed);
                }
            }
        }
    }

    public int Refine(double budgetMilliseconds, int maxSamples)
    {
        if (samples >= maxSamples)
        {
            return samples;
        }

        var raysBefore = tracer.Rays;
        var start = Stopwatch.GetTimestamp();
        double elapsed;
        do
        {
            RenderTile(tiles[nextTile]);
            if (++nextTile == tiles.Length)
            {
                nextTile = 0;
                samples++;
            }

            elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        while (elapsed < budgetMilliseconds && samples < maxSamples);

        ComputeMilliseconds += elapsed;
        ComputedRays += tracer.Rays - raysBefore;
        return samples;
    }

    private float PixelSpread => 2f * TanHalfFov / height;

    private void RenderTile(int tile)
    {
        var left = tile % tileColumns * TileWidth;
        var top = tile / tileColumns * TileHeight;
        var rightEdge = Math.Min(left + TileWidth, width);
        var bottom = Math.Min(top + TileHeight, height);
        var pass = samples;
        var scale = 1f / (pass + 1);

        // Sub-pixel position follows a low-discrepancy sequence; the first sample hits the pixel centre.
        var jitterX = Frac(0.5f + pass * 0.75487767f);
        var jitterY = Frac(0.5f + pass * 0.56984029f);
        var spread = PixelSpread;

        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < rightEdge; x++)
            {
                // Per-pixel offsets turn soft-shadow banding into fine grain that averages out.
                var gradient = Frac(52.9829189f * Frac(0.06711056f * x + 0.00583715f * y));
                var radius = lightRadius * MathF.Sqrt(Frac(gradient + pass * 0.61803399f));
                var (sin, cos) = MathF.SinCos(MathF.Tau * Frac(Hash(x, y) + pass * 0.41421356f));
                var light = Vector3.Normalize(Sky.SunDirection + SunRight * (radius * cos) + SunUp * (radius * sin));
                var sample = new PathSample(light, Frac(Hash(y, x) + pass * 0.73205081f), bounces, spread);

                var index = y * width + x;
                var color = tracer.Trace(eye, Direction(x + jitterX, y + jitterY), sample);
                var sum = pass == 0 ? color : sums[index] + color;
                sums[index] = sum;
                pixels[index] = Encode(sum * (scale * Shade(x, y)), gradient);
            }
        }
    }

    private Vector3 Direction(float x, float y)
    {
        var horizontal = (2f * x / width - 1f) * TanHalfFov * width / height;
        var vertical = (1f - 2f * y / height) * TanHalfFov;
        return Vector3.Normalize(forward + right * horizontal + up * vertical);
    }

    /// <summary>Exposure with a gentle vignette.</summary>
    private float Shade(int x, int y)
    {
        var u = 2f * (x + 0.5f) / width - 1f;
        var v = 2f * (y + 0.5f) / height - 1f;
        return Exposure * (1f - 0.12f * (u * u + v * v));
    }

    private static uint Encode(Vector3 color, float dither) =>
        Channel(color.X, dither) | Channel(color.Y, dither) << 8 | Channel(color.Z, dither) << 16 | 0xFF000000u;

    // Narkowicz's filmic curve, then sRGB with sub-step dithering to keep the sky free of banding.
    private static uint Channel(float x, float dither)
    {
        var mapped = x * (2.51f * x + 0.03f) / (x * (2.43f * x + 0.59f) + 0.14f);
        return (uint)(Srgb[(int)(Math.Clamp(mapped, 0f, 1f) * (Srgb.Length - 1))] + dither);
    }

    private static float[] BuildSrgbTable()
    {
        var table = new float[4096];
        for (var i = 0; i < table.Length; i++)
        {
            var linear = i / (float)(table.Length - 1);
            var encoded = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
            table[i] = Math.Min(encoded, 1f) * 255f;
        }

        return table;
    }

    private static int[] CenterOutOrder(int columns, int rows)
    {
        var order = new int[columns * rows];
        var distances = new float[order.Length];
        for (var i = 0; i < order.Length; i++)
        {
            var dx = (i % columns + 0.5f - columns * 0.5f) * TileWidth;
            var dy = (i / columns + 0.5f - rows * 0.5f) * TileHeight;
            order[i] = i;
            distances[i] = dx * dx + dy * dy;
        }

        Array.Sort(distances, order);
        return order;
    }

    private static float Frac(float value) => value - MathF.Floor(value);

    private static float Hash(int x, int y)
    {
        var h = (uint)(x * 1973 + y * 9277 + 26699);
        h = (h ^ 61u ^ (h >> 16)) * 9u;
        h = (h ^ (h >> 4)) * 0x27d4eb2du;
        return (h ^ (h >> 15)) * (1f / 4294967296f);
    }
}
