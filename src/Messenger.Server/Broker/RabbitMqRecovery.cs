namespace Messenger.Server.Broker;

internal static class RabbitMqRecovery
{
    public static TimeSpan CalculateDelay(
        int failedAttempt,
        RabbitMqOptions options)
    {
        int baseDelay = Math.Clamp(
            options.RetryBaseDelayMilliseconds,
            1,
            60_000);
        int maximumDelay = Math.Max(
            baseDelay,
            Math.Clamp(
                options.RetryMaximumDelayMilliseconds,
                1,
                300_000));
        int shift = Math.Clamp(failedAttempt - 1, 0, 30);
        long scaled = (long)baseDelay << shift;
        return TimeSpan.FromMilliseconds(
            Math.Min(maximumDelay, scaled));
    }

    public static async Task ExecuteFiniteAsync(
        int maximumAttempts,
        Func<CancellationToken, Task> operation,
        Func<Exception, bool> isTransient,
        Func<int, Exception, TimeSpan, Task> onFailure,
        Func<int, TimeSpan> getDelay,
        CancellationToken cancellationToken,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(isTransient);
        ArgumentNullException.ThrowIfNull(onFailure);
        ArgumentNullException.ThrowIfNull(getDelay);
        if (maximumAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumAttempts));
        }

        delay ??= Task.Delay;
        for (int attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            try
            {
                await operation(cancellationToken);
                return;
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (isTransient(exception))
            {
                TimeSpan retryDelay = attempt < maximumAttempts
                    ? getDelay(attempt)
                    : TimeSpan.Zero;
                await onFailure(attempt, exception, retryDelay);
                if (attempt == maximumAttempts)
                {
                    throw;
                }

                await delay(retryDelay, cancellationToken);
            }
        }
    }

    public static async Task RunRecoveryLoopAsync(
        Func<CancellationToken, Task> establish,
        Func<CancellationToken, Task> run,
        Func<Exception, bool> isTransient,
        Func<int, Exception, TimeSpan, Task> onFailure,
        Func<int, TimeSpan> getDelay,
        CancellationToken cancellationToken,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(establish);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(isTransient);
        ArgumentNullException.ThrowIfNull(onFailure);
        ArgumentNullException.ThrowIfNull(getDelay);
        delay ??= Task.Delay;

        int failedAttempts = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await establish(cancellationToken);
                await run(cancellationToken);
                return;
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (isTransient(exception))
            {
                failedAttempts = Math.Min(failedAttempts + 1, 30);
                TimeSpan retryDelay = getDelay(failedAttempts);
                await onFailure(
                    failedAttempts,
                    exception,
                    retryDelay);
                await delay(retryDelay, cancellationToken);
            }
        }
    }
}
