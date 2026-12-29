using System.Runtime.InteropServices.JavaScript;

/// <summary>
/// JavaScript entry points. Rendering is pulled by the page in short, time-boxed calls so the single
/// browser thread stays responsive.
/// </summary>
public static partial class RayLab
{
    // Fixed benchmark workload: identical in the interpreter and AOT builds, independent of the UI.
    private const int BenchmarkWidth = 240;
    private const int BenchmarkHeight = 150;
    private const int BenchmarkSamples = 4;

    // JavaScript sets the initial resolution with Resize before requesting any pixels.
    private static Renderer view = null!;
    private static Renderer? benchmark;
    private static bool warmedUp;

    /// <summary>Replaces the frame buffer and returns the address of its RGBA bytes.</summary>
    [JSExport]
    public static int Resize(int width, int height)
    {
        view = new Renderer(Math.Clamp(width, 16, 1920), Math.Clamp(height, 16, 1200));
        return (int)view.PixelAddress;
    }

    /// <summary>Moves the camera and restarts accumulation. Angles are in degrees, softness in 0..1.</summary>
    [JSExport]
    public static void SetView(double yaw, double pitch, double distance, int bounces, double softness) =>
        view.SetView((float)yaw, (float)pitch, (float)distance, bounces, (float)softness);

    /// <summary>Fills the whole frame at 1/scale resolution.</summary>
    [JSExport]
    public static void Preview(int scale) => view.Preview(Math.Clamp(scale, 1, 16));

    /// <summary>Adds samples until the time budget is spent; returns the number of completed samples per pixel.</summary>
    [JSExport]
    public static int Refine(double budgetMilliseconds, int maxSamples) => view.Refine(budgetMilliseconds, maxSamples);

    /// <summary>Completed fraction of the sample pass in progress.</summary>
    [JSExport]
    public static double PassProgress() => view.PassProgress;

    [JSExport]
    public static double RaysPerSecond() =>
        view.ComputeMilliseconds > 0 ? view.ComputedRays * 1000d / view.ComputeMilliseconds : 0;

    [JSExport]
    public static double RenderSeconds() => view.ComputeMilliseconds / 1000d;

    [JSExport]
    public static void StartBenchmark()
    {
        benchmark ??= new Renderer(BenchmarkWidth, BenchmarkHeight);
        benchmark.SetView(yaw: 14, pitch: 10, distance: 8, bounces: 4, softness: 0.5f);
        warmedUp = false;
    }

    /// <summary>Runs one slice of the benchmark; returns true when it is finished.</summary>
    [JSExport]
    public static bool StepBenchmark(double budgetMilliseconds)
    {
        var run = benchmark ?? throw new InvalidOperationException("The benchmark has not been started.");
        if (warmedUp)
        {
            return run.Refine(budgetMilliseconds, BenchmarkSamples) == BenchmarkSamples;
        }

        // One untimed pass lets the interpreter settle before measuring.
        if (run.Refine(budgetMilliseconds, 1) == 1)
        {
            run.Restart();
            warmedUp = true;
        }

        return false;
    }

    [JSExport]
    public static double BenchmarkMilliseconds() => benchmark?.ComputeMilliseconds ?? 0;

    [JSExport]
    public static double BenchmarkRays() => benchmark?.ComputedRays ?? 0;
}
