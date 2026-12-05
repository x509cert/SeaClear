using DiveClear.Core;

static void Require(bool ok, string reason)
{
    if (!ok)
        throw new InvalidOperationException(reason);
}

DateTime time = new(2025, 8, 1, 12, 0, 0);
Require(BurstTiming.AreNeighbors(time, true, time.AddSeconds(-5), true), "Inclusive burst boundary");
Require(!BurstTiming.AreNeighbors(time, true, time.AddSeconds(5).AddTicks(1), true), "Separate bursts");
Require(!BurstTiming.AreNeighbors(time, false, time, true), "Unknown UTC offset must not be treated as UTC");

byte[] pixels = [255, 120, 0, 0, 40, 80, 120, 128, 20, 180, 80, 255];
var fit = ColorProcessor.AutoFitRgb(pixels, 3, 1, CorrectionSettings.Neutral);
byte[] corrected = new byte[pixels.Length];
ColorProcessor.ProcessInto(pixels, corrected, 3, 1, fit);
Require(corrected[3] == 0 && corrected[7] == 128 && corrected[11] == 255, "Correction changed alpha");
var parade = RgbParade.Calculate(corrected, 3, 1);
Require(parade.SampleCount == 2 && parade[0, 32, corrected[6]] == 1 && parade[2, 64, corrected[8]] == 1,
    "Parade included hidden pixels or swapped red and blue");
byte[] raster = new byte[ParadeRaster.Width * ParadeRaster.Height * 4];
ParadeRaster.Draw(parade, raster);
int red = ((255 - corrected[6]) * ParadeRaster.Width + 32) * 4;
Require(raster[red + 2] == 255 && raster[red + 3] == 255 && raster[red] < 255, "Red trace is misplaced");

Require(PictureFade.Factor(0, 0.8, 1, 1) == 0 && PictureFade.Factor(0.8, 0, 1, 1) == 0
    && PictureFade.Factor(0.25, 0.55, 1, 1) == 0.25 && PictureFade.Factor(0.55, 0.25, 1, 1) == 0.25,
    "Short clip fades must not overshoot or skip black endpoints");
byte[] half = [201, 100, 75, 73];
PictureFade.Apply(half, 0.5);
Require(half.AsSpan().SequenceEqual(new byte[] { 100, 50, 37, 73 }), "Fade rounding or alpha changed");
byte[] flat = Enumerable.Repeat((byte)128, 48 * 48 * 4).ToArray();
Require(PhotoBlurDetector.Analyze(flat, 48, 48).SharpnessScore == 0, "Flat frame must have no edges");
Console.WriteLine("Pocket processing checks passed.");
