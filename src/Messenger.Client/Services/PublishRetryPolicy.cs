using System.Net;

namespace Messenger.Client.Services;

internal static class PublishRetryPolicy
{
    public const int MaximumAttempts = 2;
    public const int RetryDelayMilliseconds = 200;

    public static bool IsTransient(ApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.StatusCode is null
            or HttpStatusCode.ServiceUnavailable;
    }

    public static TimeSpan GetDelay(int failedAttempt)
    {
        return TimeSpan.FromMilliseconds(
            RetryDelayMilliseconds * Math.Max(1, failedAttempt));
    }
}
