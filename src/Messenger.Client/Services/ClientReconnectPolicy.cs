namespace Messenger.Client.Services;

internal static class ClientReconnectPolicy
{
    public const int BaseDelayMilliseconds = 250;
    public const int MaximumDelayMilliseconds = 5000;

    public static TimeSpan CalculateDelay(int failedAttempt)
    {
        int shift = Math.Clamp(failedAttempt - 1, 0, 30);
        long delay = (long)BaseDelayMilliseconds << shift;
        return TimeSpan.FromMilliseconds(
            Math.Min(MaximumDelayMilliseconds, delay));
    }
}
