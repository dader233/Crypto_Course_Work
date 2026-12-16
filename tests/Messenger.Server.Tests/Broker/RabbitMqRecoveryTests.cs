using Messenger.Server.Broker;

namespace Messenger.Server.Tests.Broker;

public sealed class RabbitMqRecoveryTests
{
    [Fact]
    public void CalculateDelay_UsesExponentialBackoffWithCap()
    {
        var options = new RabbitMqOptions
        {
            RetryBaseDelayMilliseconds = 200,
            RetryMaximumDelayMilliseconds = 1000
        };

        Assert.Equal(
            TimeSpan.FromMilliseconds(200),
            RabbitMqRecovery.CalculateDelay(1, options));
        Assert.Equal(
            TimeSpan.FromMilliseconds(400),
            RabbitMqRecovery.CalculateDelay(2, options));
        Assert.Equal(
            TimeSpan.FromMilliseconds(800),
            RabbitMqRecovery.CalculateDelay(3, options));
        Assert.Equal(
            TimeSpan.FromMilliseconds(1000),
            RabbitMqRecovery.CalculateDelay(20, options));
    }

    [Fact]
    public async Task ExecuteFinite_RetriesTransientFailureThenSucceeds()
    {
        var options = new RabbitMqOptions
        {
            RetryBaseDelayMilliseconds = 10,
            RetryMaximumDelayMilliseconds = 40
        };
        int calls = 0;
        var delays = new List<TimeSpan>();
        var failedAttempts = new List<int>();

        await RabbitMqRecovery.ExecuteFiniteAsync(
            maximumAttempts: 3,
            operation: _ =>
            {
                calls++;
                if (calls < 3)
                {
                    throw new TimeoutException();
                }

                return Task.CompletedTask;
            },
            RabbitMqPublisher.IsBrokerFailure,
            (attempt, _, _) =>
            {
                failedAttempts.Add(attempt);
                return Task.CompletedTask;
            },
            attempt => RabbitMqRecovery.CalculateDelay(attempt, options),
            CancellationToken.None,
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

        Assert.Equal(3, calls);
        Assert.Equal([1, 2], failedAttempts);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20)],
            delays);
    }

    [Fact]
    public async Task ExecuteFinite_DoesNotRetryProgrammingError()
    {
        int calls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => RabbitMqRecovery.ExecuteFiniteAsync(
                maximumAttempts: 3,
                operation: _ =>
                {
                    calls++;
                    throw new InvalidOperationException("Локальная ошибка.");
                },
                RabbitMqPublisher.IsBrokerFailure,
                (_, _, _) => Task.CompletedTask,
                _ => TimeSpan.FromMilliseconds(10),
                CancellationToken.None,
                (_, _) => Task.CompletedTask));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteFinite_StopsAfterMaximumAttempts()
    {
        int calls = 0;
        var failedAttempts = new List<int>();

        await Assert.ThrowsAsync<TimeoutException>(
            () => RabbitMqRecovery.ExecuteFiniteAsync(
                maximumAttempts: 2,
                operation: _ =>
                {
                    calls++;
                    throw new TimeoutException();
                },
                RabbitMqPublisher.IsBrokerFailure,
                (attempt, _, _) =>
                {
                    failedAttempts.Add(attempt);
                    return Task.CompletedTask;
                },
                _ => TimeSpan.FromMilliseconds(10),
                CancellationToken.None,
                (_, _) => Task.CompletedTask));

        Assert.Equal(2, calls);
        Assert.Equal([1, 2], failedAttempts);
    }

    [Fact]
    public async Task ExecuteFinite_CancellationDuringBackoffIsObserved()
    {
        using var cancellation = new CancellationTokenSource();
        int calls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => RabbitMqRecovery.ExecuteFiniteAsync(
                maximumAttempts: 3,
                operation: _ =>
                {
                    calls++;
                    throw new TimeoutException();
                },
                RabbitMqPublisher.IsBrokerFailure,
                (_, _, _) => Task.CompletedTask,
                _ => TimeSpan.FromSeconds(1),
                cancellation.Token,
                (_, token) =>
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RecoveryLoop_ReconnectsAfterTransientEstablishFailures()
    {
        var options = new RabbitMqOptions
        {
            RetryBaseDelayMilliseconds = 10,
            RetryMaximumDelayMilliseconds = 40
        };
        int establishes = 0;
        int runs = 0;
        var delays = new List<TimeSpan>();

        await RabbitMqRecovery.RunRecoveryLoopAsync(
            establish: _ =>
            {
                establishes++;
                if (establishes < 3)
                {
                    throw new TimeoutException();
                }

                return Task.CompletedTask;
            },
            run: _ =>
            {
                runs++;
                return Task.CompletedTask;
            },
            RabbitMqPublisher.IsBrokerFailure,
            (_, _, _) => Task.CompletedTask,
            attempt => RabbitMqRecovery.CalculateDelay(attempt, options),
            CancellationToken.None,
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

        Assert.Equal(3, establishes);
        Assert.Equal(1, runs);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20)],
            delays);
    }

    [Fact]
    public async Task RecoveryLoop_RestoresRunAfterLaterBrokerFailure()
    {
        var options = new RabbitMqOptions
        {
            RetryBaseDelayMilliseconds = 10,
            RetryMaximumDelayMilliseconds = 40
        };
        int establishes = 0;
        int runs = 0;
        int cleanups = 0;
        var delays = new List<TimeSpan>();

        await RabbitMqRecovery.RunRecoveryLoopAsync(
            establish: _ =>
            {
                establishes++;
                return Task.CompletedTask;
            },
            run: _ =>
            {
                runs++;
                if (runs == 1)
                {
                    throw new TimeoutException();
                }

                return Task.CompletedTask;
            },
            RabbitMqPublisher.IsBrokerFailure,
            (_, _, _) =>
            {
                cleanups++;
                return Task.CompletedTask;
            },
            attempt => RabbitMqRecovery.CalculateDelay(attempt, options),
            CancellationToken.None,
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

        Assert.Equal(2, establishes);
        Assert.Equal(2, runs);
        Assert.Equal(1, cleanups);
        Assert.Equal([TimeSpan.FromMilliseconds(10)], delays);
    }

    [Fact]
    public async Task RecoveryLoop_GrowsBackoffAcrossRepeatedShortLivedConnections()
    {
        var options = new RabbitMqOptions
        {
            RetryBaseDelayMilliseconds = 10,
            RetryMaximumDelayMilliseconds = 40
        };
        int establishes = 0;
        var delays = new List<TimeSpan>();
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => RabbitMqRecovery.RunRecoveryLoopAsync(
                establish: _ =>
                {
                    establishes++;
                    return Task.CompletedTask;
                },
                run: _ => throw new TimeoutException(),
                RabbitMqPublisher.IsBrokerFailure,
                (_, _, _) => Task.CompletedTask,
                attempt => RabbitMqRecovery.CalculateDelay(attempt, options),
                cancellation.Token,
                (delay, _) =>
                {
                    delays.Add(delay);
                    if (delays.Count == 3)
                    {
                        cancellation.Cancel();
                        return Task.FromCanceled(cancellation.Token);
                    }

                    return Task.CompletedTask;
                }));

        Assert.Equal(3, establishes);
        Assert.Equal(
            [
                TimeSpan.FromMilliseconds(10),
                TimeSpan.FromMilliseconds(20),
                TimeSpan.FromMilliseconds(40)
            ],
            delays);
    }

    [Fact]
    public async Task RecoveryLoop_DoesNotRetryProgrammingError()
    {
        int establishes = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => RabbitMqRecovery.RunRecoveryLoopAsync(
                establish: _ =>
                {
                    establishes++;
                    throw new InvalidOperationException("Локальная ошибка.");
                },
                run: _ => Task.CompletedTask,
                RabbitMqPublisher.IsBrokerFailure,
                (_, _, _) => Task.CompletedTask,
                _ => TimeSpan.FromMilliseconds(10),
                CancellationToken.None,
                (_, _) => Task.CompletedTask));

        Assert.Equal(1, establishes);
    }

    [Fact]
    public async Task RecoveryLoop_CancellationDuringBackoffStopsReconnect()
    {
        using var cancellation = new CancellationTokenSource();
        int establishes = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => RabbitMqRecovery.RunRecoveryLoopAsync(
                establish: _ =>
                {
                    establishes++;
                    throw new TimeoutException();
                },
                run: _ => Task.CompletedTask,
                RabbitMqPublisher.IsBrokerFailure,
                (_, _, _) => Task.CompletedTask,
                _ => TimeSpan.FromSeconds(1),
                cancellation.Token,
                (_, token) =>
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }));

        Assert.Equal(1, establishes);
    }
}
