using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using DiveClear.Core;
using DiveClear.Tests;

BenchmarkSwitcher.FromAssembly(typeof(ColorBenchmarks).Assembly).Run(args);

[MemoryDiagnoser]
[ShortRunJob]
public class ColorBenchmarks
{
    private byte[] source = [];
    private byte[] destination = [];
    private readonly CorrectionSettings settings = new();
    private int height;

    [Params(1, 31, 640, 1600)]
    public int Width { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        height = Width < 640 ? 1 : Width * 9 / 16;
        source = new byte[Width * height * 4];
        new Random(731).NextBytes(source);
        destination = new byte[source.Length];
        if (!OriginalScalar().SequenceEqual(Optimized()))
            throw new InvalidOperationException("Optimized output differs from the scalar baseline.");
    }

    [Benchmark(Baseline = true)]
    public byte[] OriginalScalar() => ScalarColorProcessor.Process(source, Width, height, settings);

    [Benchmark]
    public byte[] Optimized() => ColorProcessor.Process(source, Width, height, settings);

    [Benchmark]
    public void ReusedBuffer() => ColorProcessor.ProcessInto(source, destination, Width, height, settings);
}

[MemoryDiagnoser]
[ShortRunJob]
public class HistogramBenchmarks
{
    private byte[] source = [];

    [Params(640, 1600)]
    public int Width { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        source = new byte[Width * (Width * 9 / 16) * 4];
        new Random(927).NextBytes(source);
        var expected = ScalarRgbHistogram.Calculate(source);
        var actual = RgbHistogram.Calculate(source);
        if (!actual.Red.SequenceEqual(expected.Red) || !actual.Green.SequenceEqual(expected.Green)
            || !actual.Blue.SequenceEqual(expected.Blue))
            throw new InvalidOperationException("Optimized histogram differs from the scalar baseline.");
    }

    [Benchmark(Baseline = true)]
    public int OriginalScalar() => ScalarRgbHistogram.Calculate(source).PeakCount;

    [Benchmark]
    public int Optimized() => RgbHistogram.Calculate(source).PeakCount;
}
