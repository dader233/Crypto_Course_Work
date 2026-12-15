using System.Security.Cryptography;
using System.Text;
using Messenger.Client.Services;
using Messenger.Client.Tests.Fakes;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Tests;

public sealed class FileTransferServiceTests
{
    [Fact]
    public async Task SendFileAsync_FragmentsEncryptsAndPreservesFile()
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
        using var creatorCrypto = new RoomCryptoService(api);
        using var partnerCrypto = new RoomCryptoService(api);
        RoomResponse pending = await creatorCrypto.CreateRoomAsync(
            "creator",
            partnerId,
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            keySizeBytes: 24,
            rounds: 8);
        RoomResponse active = await partnerCrypto.JoinRoomAsync("partner", pending);
        Assert.True(creatorCrypto.TrySyncActiveRoom(active));

        string filePath = Path.Combine(
            Path.GetTempPath(),
            $"messenger-transfer-{Guid.NewGuid():N}.bin");
        int length = FileChunkFormat.PlaintextChunkSizeBytes * 9 + 123;
        byte[] original = new byte[length];
        for (int index = 0; index < original.Length; index++)
        {
            original[index] = (byte)(index * 31 + 7);
        }

        await File.WriteAllBytesAsync(filePath, original);
        try
        {
            var progress = new List<FileTransferProgress>();
            var service = new FileTransferService(api, creatorCrypto);
            var target = new FileTransferTarget(
                pending.RoomId,
                pending.Algorithm,
                pending.Mode,
                pending.Padding,
                pending.Rounds);

            await service.SendFileAsync(
                "creator",
                target,
                filePath,
                new InlineProgress<FileTransferProgress>(progress.Add),
                CancellationToken.None);

            int expectedChunks =
                (length + FileChunkFormat.PlaintextChunkSizeBytes - 1)
                / FileChunkFormat.PlaintextChunkSizeBytes;
            Assert.Equal(expectedChunks, api.PublishedChunks.Count);
            Assert.Equal(0, progress[0].SentChunks);
            Assert.Equal(expectedChunks, progress[^1].SentChunks);
            Assert.Equal(expectedChunks, progress[^1].TotalChunks);
            Assert.Equal(
                Enumerable.Range(0, expectedChunks + 1),
                progress.Select(item => item.SentChunks));

            Guid transferId = Assert.Single(
                api.PublishedChunks
                    .Select(item => item.TransferId!.Value)
                    .Distinct());
            Assert.NotEqual(Guid.Empty, transferId);
            byte[] decryptedFile = new byte[length];
            foreach (PublishEncryptedChunkRequest request in api.PublishedChunks)
            {
                Assert.Equal(EncryptedPayloadKind.FileChunk, request.Kind);
                Assert.Equal(transferId, request.TransferId);
                Assert.Equal(expectedChunks, request.FragmentCount);
                Assert.DoesNotContain(
                    Path.GetFileName(filePath),
                    Encoding.UTF8.GetString(request.Ciphertext));

                FileChunkPayload payload = partnerCrypto.DecryptFileChunk(
                    pending.RoomId,
                    pending.Algorithm,
                    pending.Mode,
                    pending.Padding,
                    pending.Rounds,
                    request.InitializationVector,
                    request.Delta ?? [],
                    request.Ciphertext);
                try
                {
                    Assert.Equal(Path.GetFileName(filePath), payload.FileName);
                    Assert.Equal("application/octet-stream", payload.ContentType);
                    Assert.Equal(length, payload.OriginalSize);
                    Assert.Equal(request.FragmentIndex, payload.FragmentIndex);
                    Assert.Equal(request.FragmentCount, payload.FragmentCount);
                    Buffer.BlockCopy(
                        payload.Data,
                        0,
                        decryptedFile,
                        request.FragmentIndex * FileChunkFormat.PlaintextChunkSizeBytes,
                        payload.Data.Length);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(payload.Data);
                }
            }

            Assert.Equal(original, decryptedFile);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public async Task SendFileAsync_EmptyFileProducesSingleChunk()
    {
        using Fixture fixture = await CreateFixtureAsync();
        string filePath = Path.Combine(
            Path.GetTempPath(),
            $"messenger-empty-{Guid.NewGuid():N}.txt");
        await File.WriteAllBytesAsync(filePath, []);
        try
        {
            var service = new FileTransferService(fixture.Api, fixture.CreatorCrypto);
            await service.SendFileAsync(
                "creator",
                fixture.Target,
                filePath,
                progress: null,
                CancellationToken.None);

            PublishEncryptedChunkRequest request =
                Assert.Single(fixture.Api.PublishedChunks);
            Assert.Equal(0, request.FragmentIndex);
            Assert.Equal(1, request.FragmentCount);
            FileChunkPayload payload = fixture.PartnerCrypto.DecryptFileChunk(
                fixture.Target.RoomId,
                fixture.Target.Algorithm,
                fixture.Target.Mode,
                fixture.Target.Padding,
                fixture.Target.Rounds,
                request.InitializationVector,
                request.Delta ?? [],
                request.Ciphertext);
            Assert.Empty(payload.Data);
            Assert.Equal(0, payload.OriginalSize);
            Assert.Equal("text/plain", payload.ContentType);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public async Task SendFileAsync_CancellationStopsRemainingChunks()
    {
        using Fixture fixture = await CreateFixtureAsync();
        using var cancellation = new CancellationTokenSource();
        fixture.Api.PublishHandler = (_, _, request, _) =>
        {
            fixture.Api.PublishedChunks.Add(request);
            if (fixture.Api.PublishedChunks.Count == 2)
            {
                cancellation.Cancel();
            }

            return Task.FromResult(new PublishEncryptedChunkResponse(
                request.MessageId,
                "queued"));
        };
        string filePath = Path.Combine(
            Path.GetTempPath(),
            $"messenger-cancel-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(
            filePath,
            new byte[FileChunkFormat.PlaintextChunkSizeBytes * 10 + 1]);
        try
        {
            var service = new FileTransferService(fixture.Api, fixture.CreatorCrypto);

            FileTransferCanceledException exception =
                await Assert.ThrowsAsync<FileTransferCanceledException>(
                    () => service.SendFileAsync(
                        "creator",
                        fixture.Target,
                        filePath,
                        progress: null,
                        cancellation.Token));

            Assert.Equal(2, exception.SentChunks);
            Assert.Equal(11, exception.TotalChunks);
            Assert.Equal(2, fixture.Api.PublishedChunks.Count);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public async Task SendFileAsync_ErrorAfterPartialSendReportsConfirmedCount()
    {
        using Fixture fixture = await CreateFixtureAsync();
        int calls = 0;
        fixture.Api.PublishHandler = (_, _, request, _) =>
        {
            calls++;
            if (calls == 3)
            {
                throw new ApiException(
                    statusCode: null,
                    "Брокер сообщений недоступен. Повторите отправку.");
            }

            fixture.Api.PublishedChunks.Add(request);
            return Task.FromResult(new PublishEncryptedChunkResponse(
                request.MessageId,
                "queued"));
        };
        string filePath = Path.Combine(
            Path.GetTempPath(),
            $"messenger-fail-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(
            filePath,
            new byte[FileChunkFormat.PlaintextChunkSizeBytes * 10 + 1]);
        try
        {
            var service = new FileTransferService(fixture.Api, fixture.CreatorCrypto);

            FileTransferFailedException exception =
                await Assert.ThrowsAsync<FileTransferFailedException>(
                    () => service.SendFileAsync(
                        "creator",
                        fixture.Target,
                        filePath,
                        progress: null,
                        CancellationToken.None));

            Assert.Equal(2, exception.SentChunks);
            Assert.Equal(11, exception.TotalChunks);
            Assert.IsType<ApiException>(exception.InnerException);
            Assert.Equal(2, fixture.Api.PublishedChunks.Count);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    private static async Task<Fixture> CreateFixtureAsync()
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
            RoomCipherMode.Ctr,
            RoomPadding.Iso10126,
            keySizeBytes: 32,
            rounds: null);
        RoomResponse active = await partnerCrypto.JoinRoomAsync("partner", pending);
        creatorCrypto.TrySyncActiveRoom(active);
        return new Fixture(
            api,
            creatorCrypto,
            partnerCrypto,
            new FileTransferTarget(
                pending.RoomId,
                pending.Algorithm,
                pending.Mode,
                pending.Padding,
                pending.Rounds));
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

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value)
        {
            report(value);
        }
    }

    private sealed record Fixture(
        FakeMessengerApiClient Api,
        RoomCryptoService CreatorCrypto,
        RoomCryptoService PartnerCrypto,
        FileTransferTarget Target) : IDisposable
    {
        public void Dispose()
        {
            CreatorCrypto.Dispose();
            PartnerCrypto.Dispose();
        }
    }
}
