namespace DiveClear.Core;

public static class BurstTiming
{
    public static bool AreNeighbors(DateTime left, bool leftUtc, DateTime right, bool rightUtc)
        => leftUtc == rightUtc && (right - left).Duration() <= TimeSpan.FromSeconds(5);
}
