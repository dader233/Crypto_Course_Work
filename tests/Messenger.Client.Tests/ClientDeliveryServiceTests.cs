using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using Messenger.Client.LocalStorage;
using Messenger.Client.Services;
using Messenger.Client.Tests.Fakes;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Tests;

public sealed class ClientDeliveryServiceTests
{
    [Fact]
    public async Task ProcessEnvelope_DecryptsStoresAndDeduplicatesText()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            const string text = "Входящее сообщение 19";
            EncryptedPayload encrypted = fixture.PartnerCrypto.EncryptText(
                fixture.RoomId,
                fixture.Parameters.Algorithm,
                fixture.Parameters.Mode,
                fixture.Parameters.Padding,
                text,
                fixture.Parameters.Rounds);
            EncryptedEnvelope envelope = Envelope(
                fixture,
                EncryptedPayloadKind.Text,
                encrypted,
                transferId: null,
                index: 0,
                count: 1);
            var stored = new List<LocalMessageRecord>();
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto);
            delivery.MessageStored += stored.Add;

            await delivery.ProcessEnvelopeAsync(envelope);
            await delivery.ProcessEnvelopeAsync(envelope);

            LocalMessageRecord message = Assert.Single(stored);
            Assert.Equal(text, message.Text);
            Assert.False(message.IsOutgoing);
            IReadOnlyList<LocalMessageRecord> history =
                await fixture.History.GetRoomMessagesAsync(fixture.RoomId);
            Assert.Equal(text, Assert.Single(history).Text);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => delivery.ProcessEnvelopeAsync(
                    envelope with { RecipientId = Guid.NewGuid() }));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ProcessEnvelope_ReassemblesFileAndRaisesProgress()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            Guid transferId = Guid.NewGuid();
            byte[] first = Enumerable.Repeat(
                    (byte)0x31,
                    FileChunkFormat.PlaintextChunkSizeBytes)
                .ToArray();
            byte[] second = Enumerable.Repeat((byte)0x42, 25).ToArray();
            long originalSize = first.Length + second.Length;
            var progress = new List<IncomingFileProgress>();
            var stored = new List<LocalMessageRecord>();
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto);
            delivery.FileProgress += progress.Add;
            delivery.MessageStored += stored.Add;

            EncryptedEnvelope envelope1 = FileEnvelope(
                fixture,
                transferId,
                first,
                index: 0,
                count: 2,
                originalSize,
                "picture.png");
            EncryptedEnvelope envelope2 = FileEnvelope(
                fixture,
                transferId,
                second,
                index: 1,
                count: 2,
                originalSize,
                "picture.png");

            await delivery.ProcessEnvelopeAsync(envelope1);
            Assert.Equal(1, Assert.Single(progress).ReceivedChunks);
            Assert.Empty(stored);

            await delivery.ProcessEnvelopeAsync(envelope2);
            LocalMessageRecord message = Assert.Single(stored);
            Assert.Equal("picture.png", message.FileName);
            Assert.Equal("image/png", message.ContentType);
            Assert.Equal(originalSize, message.FileSize);
            Assert.Equal(
                first.Concat(second).ToArray(),
                await File.ReadAllBytesAsync(message.LocalPath!));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ProcessEnvelope_PreparesCreatorContextBeforeDecryption()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture =
                await CreateFixtureAsync(directory, syncCreator: false);
            EncryptedPayload encrypted = fixture.PartnerCrypto.EncryptText(
                fixture.RoomId,
                fixture.Parameters.Algorithm,
                fixture.Parameters.Mode,
                fixture.Parameters.Padding,
                "Сообщение до обновления списка комнат",
                fixture.Parameters.Rounds);
            EncryptedEnvelope envelope = Envelope(
                fixture,
                EncryptedPayloadKind.Text,
                encrypted,
                transferId: null,
                index: 0,
                count: 1);
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api);

            await delivery.ProcessEnvelopeAsync(envelope);

            Assert.Contains("active", fixture.Api.Calls);
            Assert.True(fixture.CreatorCrypto.HasSessionKey(fixture.RoomId));
            IReadOnlyList<LocalMessageRecord> history =
                await fixture.History.GetRoomMessagesAsync(fixture.RoomId);
            Assert.Equal(
                "Сообщение до обновления списка комнат",
                Assert.Single(history).Text);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ProcessEnvelope_ReportsPermanentDecryptionFailureAsInvalidData()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            EncryptedEnvelope damaged = Envelope(
                fixture,
                EncryptedPayloadKind.Text,
                new EncryptedPayload([1], null, [1]),
                transferId: null,
                index: 0,
                count: 1);
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => delivery.ProcessEnvelopeAsync(damaged));
            Assert.Empty(await fixture.History.GetRoomMessagesAsync(
                fixture.RoomId));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ProcessEnvelope_ReportsMissingSessionKeySeparately()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var emptyCrypto = new RoomCryptoService(fixture.Api);
            try
            {
                await using var delivery = new ClientDeliveryService(
                    "token",
                    fixture.CreatorId,
                    fixture.History,
                    emptyCrypto);
                EncryptedEnvelope envelope = Envelope(
                    fixture,
                    EncryptedPayloadKind.Text,
                    new EncryptedPayload([1], null, [1]),
                    transferId: null,
                    index: 0,
                    count: 1);

                await Assert.ThrowsAsync<SessionKeyUnavailableException>(
                    () => delivery.ProcessEnvelopeAsync(envelope));
            }
            finally
            {
                emptyCrypto.Dispose();
            }
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task Start_SendsExplicitReadyRoomsBeforeReceivingDeliveries()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var transport = new ScriptedDeliveryTransport();
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => transport);

            await delivery.StartAsync([fixture.RoomId]);
            byte[] readyFrame = await transport.WaitForSentAsync(
                1,
                TimeSpan.FromSeconds(2));

            Assert.True(DeliveryFrameCodec.TryReadReady(
                readyFrame,
                out DeliveryReady? ready,
                out string error),
                error);
            Assert.NotNull(ready);
            Assert.Equal([fixture.RoomId], ready.RoomIds);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ReceiveLoop_RejectsDamagedPaddingAndProcessesNextMessage()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            EncryptedPayload validFirst = fixture.PartnerCrypto.EncryptText(
                fixture.RoomId,
                fixture.Parameters.Algorithm,
                fixture.Parameters.Mode,
                fixture.Parameters.Padding,
                "Повреждённое сообщение",
                fixture.Parameters.Rounds);
            EncryptedPayload damaged = new(
                validFirst.InitializationVector,
                validFirst.Delta,
                CorruptPadding(fixture, validFirst.Ciphertext));
            EncryptedEnvelope poison = Envelope(
                fixture,
                EncryptedPayloadKind.Text,
                damaged,
                transferId: null,
                index: 0,
                count: 1);
            EncryptedPayload validSecond = fixture.PartnerCrypto.EncryptText(
                fixture.RoomId,
                fixture.Parameters.Algorithm,
                fixture.Parameters.Mode,
                fixture.Parameters.Padding,
                "Следующее сообщение",
                fixture.Parameters.Rounds);
            EncryptedEnvelope next = Envelope(
                fixture,
                EncryptedPayloadKind.Text,
                validSecond,
                transferId: null,
                index: 0,
                count: 1);
            var transport = new ScriptedDeliveryTransport();
            transport.Enqueue(DeliveryFrameCodec.SerializeDelivery(poison));
            transport.Enqueue(DeliveryFrameCodec.SerializeDelivery(next));
            var stored = new TaskCompletionSource<LocalMessageRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var failures = new ConcurrentQueue<string>();
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => transport);
            delivery.MessageStored += record => stored.TrySetResult(record);
            delivery.Failed += failures.Enqueue;

            await delivery.StartAsync([fixture.RoomId]);
            LocalMessageRecord received =
                await stored.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await transport.WaitForSentAsync(
                3,
                TimeSpan.FromSeconds(2));
            byte[][] sent = transport.SentFrames.ToArray();

            Assert.Equal("Следующее сообщение", received.Text);
            Assert.All(
                failures,
                status => Assert.Contains("активно", status));
            Assert.True(DeliveryFrameCodec.TryReadReject(
                sent[1],
                out DeliveryReject? rejection,
                out _));
            Assert.Equal(poison.MessageId, rejection?.MessageId);
            Assert.True(DeliveryFrameCodec.TryReadAck(
                sent[2],
                out DeliveryAck? ack,
                out _));
            Assert.Equal(next.MessageId, ack?.MessageId);
            Assert.Single(await fixture.History.GetRoomMessagesAsync(
                fixture.RoomId));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ReceiveLoop_LeavesTransientFailureUnacknowledged()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            EncryptedPayload encrypted = fixture.PartnerCrypto.EncryptText(
                fixture.RoomId,
                fixture.Parameters.Algorithm,
                fixture.Parameters.Mode,
                fixture.Parameters.Padding,
                "Без ключа",
                fixture.Parameters.Rounds);
            EncryptedEnvelope envelope = Envelope(
                fixture,
                EncryptedPayloadKind.Text,
                encrypted,
                transferId: null,
                index: 0,
                count: 1);
            var transport = new ScriptedDeliveryTransport();
            transport.Enqueue(DeliveryFrameCodec.SerializeDelivery(envelope));
            var emptyCrypto = new RoomCryptoService(fixture.Api);
            var failed = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await using var delivery = new ClientDeliveryService(
                    "token",
                    fixture.CreatorId,
                    fixture.History,
                    emptyCrypto,
                    api: null,
                    _ => transport,
                    HoldReconnectAsync);
                delivery.Failed += message =>
                {
                    if (message.Contains("не подтверждён", StringComparison.Ordinal))
                    {
                        failed.TrySetResult(message);
                    }
                };

                await delivery.StartAsync([fixture.RoomId]);
                await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await transport.WaitForSentAsync(
                    1,
                    TimeSpan.FromSeconds(2));
                byte[] readyFrame = transport.SentFrames.ToArray()[0];

                Assert.Single(transport.SentFrames);
                Assert.True(DeliveryFrameCodec.TryReadReady(
                    readyFrame,
                    out _,
                    out _));
                Assert.False(transport.IsOpen);
            }
            finally
            {
                emptyCrypto.Dispose();
            }
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task UpdateReadyRooms_SendsNewGenerationToServer()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var transport = new ScriptedDeliveryTransport();
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => transport);

            await delivery.StartAsync([]);
            await transport.WaitForSentAsync(1, TimeSpan.FromSeconds(2));
            await delivery.UpdateReadyRoomsAsync([fixture.RoomId]);
            byte[] updated = await transport.WaitForSentAsync(
                2,
                TimeSpan.FromSeconds(2));

            Assert.True(DeliveryFrameCodec.TryReadReady(
                updated,
                out DeliveryReady? ready,
                out string error),
                error);
            Assert.NotNull(ready);
            Assert.Equal([fixture.RoomId], ready.RoomIds);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task InitialConnectFailure_RetriesAndBecomesActive()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var first = new ScriptedDeliveryTransport
            {
                ConnectFailure = new WebSocketException(
                    "Временный отказ WebSocket.")
            };
            var second = new ScriptedDeliveryTransport();
            int transportIndex = 0;
            int delayCalls = 0;
            var statuses = new ConcurrentQueue<string>();
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => Interlocked.Increment(ref transportIndex) == 1
                    ? first
                    : second,
                (_, _) =>
                {
                    Interlocked.Increment(ref delayCalls);
                    return Task.CompletedTask;
                });
            delivery.Failed += statuses.Enqueue;

            await delivery.StartAsync([fixture.RoomId]);
            byte[] readyFrame = await second.WaitForSentAsync(
                1,
                TimeSpan.FromSeconds(2));
            await WaitUntilAsync(
                () => statuses.Any(status => status.Contains(
                    "активно",
                    StringComparison.Ordinal)),
                TimeSpan.FromSeconds(2));

            Assert.Equal(1, first.ConnectAttempts);
            Assert.Equal(1, second.ConnectAttempts);
            Assert.True(first.Disposed);
            Assert.Equal(1, Volatile.Read(ref delayCalls));
            Assert.True(DeliveryFrameCodec.TryReadReady(
                readyFrame,
                out DeliveryReady? ready,
                out string error),
                error);
            Assert.NotNull(ready);
            Assert.Equal([fixture.RoomId], ready.RoomIds);
            Assert.Contains(
                statuses,
                status => status.Contains(
                    "восстанавливается",
                    StringComparison.Ordinal));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task UnauthorizedConnect_StopsReconnectWithSessionStatus()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var transport = new ScriptedDeliveryTransport
            {
                ConnectFailure = new WebSocketException(
                    "Unauthorized",
                    new HttpRequestException(
                        "Unauthorized",
                        inner: null,
                        statusCode: HttpStatusCode.Unauthorized))
            };
            int transportsCreated = 0;
            int delayCalls = 0;
            var statuses = new ConcurrentQueue<string>();
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ =>
                {
                    Interlocked.Increment(ref transportsCreated);
                    return transport;
                },
                (_, _) =>
                {
                    Interlocked.Increment(ref delayCalls);
                    return Task.CompletedTask;
                });
            delivery.Failed += statuses.Enqueue;

            await delivery.StartAsync([fixture.RoomId]);

            Assert.Equal(1, Volatile.Read(ref transportsCreated));
            Assert.Equal(0, Volatile.Read(ref delayCalls));
            Assert.Contains(
                statuses,
                status => status.Contains(
                    "Сессия истекла",
                    StringComparison.Ordinal));
            Assert.True(transport.Disposed);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ThrowingStatusSubscriber_DoesNotStopReconnect()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var first = new ScriptedDeliveryTransport
            {
                ConnectFailure = new WebSocketException(
                    "Временный отказ.")
            };
            var second = new ScriptedDeliveryTransport();
            int transportIndex = 0;
            var activeStatus = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => Interlocked.Increment(ref transportIndex) == 1
                    ? first
                    : second,
                (_, _) => Task.CompletedTask);
            delivery.Failed += _ => throw new InvalidOperationException(
                "Ошибка внешнего подписчика.");
            delivery.Failed += status =>
            {
                if (status.Contains("активно", StringComparison.Ordinal))
                {
                    activeStatus.TrySetResult();
                }
            };

            await delivery.StartAsync([fixture.RoomId]);
            await second.WaitForSentAsync(1, TimeSpan.FromSeconds(2));
            await activeStatus.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(2, transportIndex);
            Assert.True(second.IsOpen);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ServerClose_ReconnectsAndRestoresLatestReadyRooms()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            Guid secondRoomId = Guid.NewGuid();
            var first = new ScriptedDeliveryTransport();
            first.EnqueueClose();
            var second = new ScriptedDeliveryTransport();
            int transportIndex = 0;
            IDeliveryTransport NextTransport()
            {
                return Interlocked.Increment(ref transportIndex) == 1
                    ? first
                    : second;
            }

            var delayReached = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseDelay = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var statuses = new ConcurrentQueue<string>();
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => NextTransport(),
                (_, cancellationToken) =>
                {
                    delayReached.TrySetResult();
                    return releaseDelay.Task.WaitAsync(cancellationToken);
                });
            delivery.Failed += statuses.Enqueue;

            await delivery.StartAsync([fixture.RoomId]);
            await first.WaitForSentAsync(1, TimeSpan.FromSeconds(2));
            await delayReached.Task.WaitAsync(
                TimeSpan.FromSeconds(5));
            await delivery.UpdateReadyRoomsAsync([secondRoomId]);
            releaseDelay.TrySetResult();
            byte[] restoredReady = await second.WaitForSentAsync(
                1,
                TimeSpan.FromSeconds(2));

            Assert.True(DeliveryFrameCodec.TryReadReady(
                restoredReady,
                out DeliveryReady? ready,
                out string error),
                error);
            Assert.NotNull(ready);
            Assert.Equal([secondRoomId], ready.RoomIds);
            await WaitUntilAsync(
                () => statuses.Count(
                    status => status.Contains(
                        "активно",
                        StringComparison.Ordinal)) >= 2,
                TimeSpan.FromSeconds(2));
            Assert.True(first.Disposed);
            Assert.Contains(
                statuses,
                status => status.Contains(
                    "закрыто сервером",
                    StringComparison.Ordinal));
            await delivery.StopAsync();
            Assert.True(second.Disposed);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task Stop_CancelsStartWhileTransportConnects()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var transport = new ScriptedDeliveryTransport
            {
                BlockConnect = true
            };
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => transport);

            Task start = delivery.StartAsync([fixture.RoomId]);
            await transport.ConnectStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(2));
            await delivery.UpdateReadyRoomsAsync([fixture.RoomId]);
            Assert.False(start.IsCompleted);
            Assert.False(transport.Aborted);
            await delivery.StopAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => start.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.False(transport.IsOpen);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task Stop_DuringReconnectBackoff_DoesNotOpenAnotherTransport()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var transport = new ScriptedDeliveryTransport();
            transport.EnqueueClose();
            int transportsCreated = 0;
            var backoffStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ =>
                {
                    Interlocked.Increment(ref transportsCreated);
                    return transport;
                },
                (_, cancellationToken) =>
                {
                    backoffStarted.TrySetResult();
                    return Task.Delay(
                        Timeout.InfiniteTimeSpan,
                        cancellationToken);
                });

            await delivery.StartAsync([fixture.RoomId]);
            await backoffStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5));
            await delivery.StopAsync();

            Assert.Equal(1, Volatile.Read(ref transportsCreated));
            Assert.True(transport.Disposed);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task FileWriteDenied_LeavesFragmentUnconfirmedAndReportsFailure()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            Guid transferId = Guid.NewGuid();
            byte[] data = [1, 2, 3, 4, 5];
            EncryptedEnvelope envelope = FileEnvelope(
                fixture,
                transferId,
                data,
                index: 0,
                count: 1,
                originalSize: data.Length,
                fileName: "blocked.bin");
            string stagingPath = Path.Combine(
                directory,
                "incoming",
                $"{transferId:N}.bin");
            Directory.CreateDirectory(stagingPath);
            var transport = new ScriptedDeliveryTransport();
            transport.Enqueue(DeliveryFrameCodec.SerializeDelivery(envelope));
            var failed = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => transport,
                HoldReconnectAsync);
            delivery.Failed += message =>
            {
                if (message.Contains("не подтверждён", StringComparison.Ordinal))
                {
                    failed.TrySetResult(message);
                }
            };

            await delivery.StartAsync([fixture.RoomId]);
            string status = await failed.Task.WaitAsync(
                TimeSpan.FromSeconds(5));
            await transport.WaitForSentAsync(1, TimeSpan.FromSeconds(2));

            Assert.Contains("не подтверждён", status);
            Assert.Single(transport.SentFrames);
            Assert.True(DeliveryFrameCodec.TryReadReady(
                transport.SentFrames.ToArray()[0],
                out _,
                out _));
            Assert.False(transport.IsOpen);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task UnexpectedReceiveFailure_ReportsReconnectStatus()
    {
        string directory = CreateTempDirectory();
        try
        {
            await using Fixture fixture = await CreateFixtureAsync(directory);
            var transport = new ScriptedDeliveryTransport();
            transport.EnqueueFailure(
                new InvalidOperationException("Тестовый сбой приёма."));
            var failed = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await using var delivery = new ClientDeliveryService(
                "token",
                fixture.CreatorId,
                fixture.History,
                fixture.CreatorCrypto,
                fixture.Api,
                _ => transport,
                HoldReconnectAsync);
            delivery.Failed += message =>
            {
                if (message.Contains("Переподключение", StringComparison.Ordinal))
                {
                    failed.TrySetResult(message);
                }
            };

            await delivery.StartAsync([fixture.RoomId]);
            string status = await failed.Task.WaitAsync(
                TimeSpan.FromSeconds(5));

            Assert.Contains("внутренней ошибкой", status);
            Assert.False(transport.IsOpen);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    private static async Task<Fixture> CreateFixtureAsync(
        string directory,
        bool syncCreator = true)
    {
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        RoomResponse? created = null;
        var api = new FakeMessengerApiClient
        {
            CreateRoomHandler = (_, request) =>
            {
                created = RoomResponseFor(request, creatorId);
                return Task.FromResult(created);
            },
            JoinRoomHandler = (_, _, request) =>
                Task.FromResult(created! with
                {
                    PartnerPublicKey = request.PartnerPublicKey.ToArray(),
                    Status = RoomStatus.Active,
                    PartnerConnected = true
                })
        };
        var creatorCrypto = new RoomCryptoService(api);
        var partnerCrypto = new RoomCryptoService(api);
        RoomResponse pending = await creatorCrypto.CreateRoomAsync(
            "creator",
            partnerId,
            RoomAlgorithm.Magenta,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            keySizeBytes: 24,
            rounds: null);
        RoomResponse active = await partnerCrypto.JoinRoomAsync("partner", pending);
        api.ActiveRooms.Add(active);
        if (syncCreator)
        {
            creatorCrypto.TrySyncActiveRoom(active);
            Assert.True(creatorCrypto.HasSessionKey(pending.RoomId));
        }

        var parameters = new RoomCryptoParameters(
            active.Algorithm,
            active.Mode,
            active.Padding,
            active.Rounds);
        var history = new LocalHistoryStore(
            Path.Combine(directory, "history.db"));
        await history.InitializeAsync();
        return new Fixture(
            creatorId,
            partnerId,
            pending.RoomId,
            parameters,
            api,
            creatorCrypto,
            partnerCrypto,
            history);
    }

    private static EncryptedEnvelope Envelope(
        Fixture fixture,
        EncryptedPayloadKind kind,
        EncryptedPayload encrypted,
        Guid? transferId,
        int index,
        int count)
    {
        return new EncryptedEnvelope(
            "1",
            Guid.NewGuid(),
            fixture.RoomId,
            fixture.PartnerId,
            fixture.CreatorId,
            kind,
            transferId,
            index,
            count,
            encrypted.InitializationVector,
            encrypted.Delta,
            encrypted.Ciphertext);
    }

    private static EncryptedEnvelope FileEnvelope(
        Fixture fixture,
        Guid transferId,
        byte[] data,
        int index,
        int count,
        long originalSize,
        string fileName)
    {
        EncryptedPayload encrypted = fixture.PartnerCrypto.EncryptFileChunk(
            fixture.RoomId,
            fixture.Parameters.Algorithm,
            fixture.Parameters.Mode,
            fixture.Parameters.Padding,
            fixture.Parameters.Rounds,
            transferId,
            fileName,
            "image/png",
            originalSize,
            index,
            count,
            data);
        return Envelope(
            fixture,
            EncryptedPayloadKind.FileChunk,
            encrypted,
            transferId,
            index,
            count);
    }

    private static byte[] CorruptPadding(
        Fixture fixture,
        byte[] ciphertext)
    {
        for (int value = 1; value <= byte.MaxValue; value++)
        {
            byte[] candidate = ciphertext.ToArray();
            candidate[^1] ^= (byte)value;
            try
            {
                fixture.CreatorCrypto.DecryptText(
                    fixture.RoomId,
                    fixture.Parameters.Algorithm,
                    fixture.Parameters.Mode,
                    fixture.Parameters.Padding,
                    new byte[fixture.Parameters.Algorithm == RoomAlgorithm.Rc5
                        ? 8
                        : 16],
                    [],
                    candidate,
                    fixture.Parameters.Rounds);
            }
            catch (Exception exception) when (
                exception is ArgumentException
                    or InvalidDataException
                    or System.Security.Cryptography.CryptographicException)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            "Не удалось подготовить повреждённую набивку.");
    }

    private static RoomResponse RoomResponseFor(
        CreateRoomRequest request,
        Guid creatorId)
    {
        return new RoomResponse(
            Guid.NewGuid(),
            creatorId,
            request.PartnerId,
            request.CreatorPublicKey.ToArray(),
            null,
            request.Algorithm,
            request.Mode,
            request.Padding,
            RoomStatus.Pending,
            CreatorConnected: true,
            PartnerConnected: false,
            DateTimeOffset.UtcNow,
            null,
            null,
            request.KeySizeBytes,
            request.Rounds);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"messenger-delivery-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static Task HoldReconnectAsync(
        TimeSpan _,
        CancellationToken cancellationToken)
    {
        return Task.Delay(
            Timeout.InfiniteTimeSpan,
            cancellationToken);
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        while (!condition())
        {
            await Task.Delay(10, cancellation.Token);
        }
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed record Fixture(
        Guid CreatorId,
        Guid PartnerId,
        Guid RoomId,
        RoomCryptoParameters Parameters,
        FakeMessengerApiClient Api,
        RoomCryptoService CreatorCrypto,
        RoomCryptoService PartnerCrypto,
        LocalHistoryStore History) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await History.DisposeAsync();
            CreatorCrypto.Dispose();
            PartnerCrypto.Dispose();
        }
    }

    private sealed class ScriptedDeliveryTransport : IDeliveryTransport
    {
        private readonly ConcurrentQueue<ScriptedFrame> _incoming = new();
        private readonly SemaphoreSlim _received = new(0);
        private readonly CancellationTokenSource _closed = new();
        private int _open;
        private int _aborted;
        private int _disposed;
        private int _connectAttempts;

        public ConcurrentQueue<byte[]> SentFrames { get; } = new();

        public bool BlockConnect { get; init; }

        public Exception? ConnectFailure { get; init; }

        public TaskCompletionSource ConnectStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int ConnectAttempts => Volatile.Read(ref _connectAttempts);

        public bool Disposed => Volatile.Read(ref _disposed) == 1;

        public bool IsOpen => Volatile.Read(ref _open) == 1
            && !_closed.IsCancellationRequested;

        public bool Aborted => Volatile.Read(ref _aborted) == 1;

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _connectAttempts);
            ConnectStarted.TrySetResult();
            if (ConnectFailure is not null)
            {
                throw ConnectFailure;
            }

            if (BlockConnect)
            {
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            Volatile.Write(ref _open, 1);
        }

        public Task SendTextAsync(
            ReadOnlyMemory<byte> payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsOpen)
            {
                throw new WebSocketException(
                    "Тестовое соединение закрыто.");
            }

            SentFrames.Enqueue(payload.ToArray());
            return Task.CompletedTask;
        }

        public async Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer,
            CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _closed.Token);
            await _received.WaitAsync(linked.Token);
            if (!_incoming.TryDequeue(out ScriptedFrame? frame))
            {
                throw new IOException("Очередь тестового транспорта пуста.");
            }

            if (frame.Failure is not null)
            {
                throw frame.Failure;
            }

            if (!frame.IsText)
            {
                return new WebSocketReceiveResult(
                    0,
                    WebSocketMessageType.Close,
                    endOfMessage: true);
            }

            if (frame.Payload.Length > buffer.Count)
            {
                throw new InvalidOperationException(
                    "Тестовый кадр не помещается в буфер.");
            }

            frame.Payload.CopyTo(buffer.Array!, buffer.Offset);
            return new WebSocketReceiveResult(
                frame.Payload.Length,
                WebSocketMessageType.Text,
                endOfMessage: true);
        }

        public void Abort()
        {
            Volatile.Write(ref _aborted, 1);
            Volatile.Write(ref _open, 0);
            _closed.Cancel();
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            Abort();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public void Enqueue(byte[] payload)
        {
            _incoming.Enqueue(new ScriptedFrame(
                payload,
                IsText: true,
                Failure: null));
            _received.Release();
        }

        public void EnqueueClose()
        {
            _incoming.Enqueue(new ScriptedFrame(
                [],
                IsText: false,
                Failure: null));
            _received.Release();
        }

        public void EnqueueFailure(Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            _incoming.Enqueue(new ScriptedFrame(
                [],
                IsText: true,
                Failure: exception));
            _received.Release();
        }

        public async Task<byte[]> WaitForSentAsync(
            int count,
            TimeSpan timeout)
        {
            using var cancellation = new CancellationTokenSource(timeout);
            while (SentFrames.Count < count)
            {
                await Task.Delay(10, cancellation.Token);
            }

            return SentFrames.ElementAt(count - 1);
        }

        private sealed record ScriptedFrame(
            byte[] Payload,
            bool IsText,
            Exception? Failure);
    }
}
