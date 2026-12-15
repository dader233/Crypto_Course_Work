using Messenger.Contracts.Rooms;
using Messenger.Server.Broker;
using Messenger.Server.Persistence;
using Messenger.Server.Rooms;
using Messenger.Server.WebSockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Messenger.Server.Tests.Rooms;

public sealed class RoomServiceValidationTests
{
    private const string TestConnectionString =
        "Host=localhost;Port=5432;Database=messenger;Username=messenger";

    [Fact]
    public async Task CreateAsync_RejectsInvalidPublicKeyBeforeDatabaseAccess()
    {
        await using MessengerDbContext database = CreateContext();
        await using RabbitMqPublisher publisher = CreatePublisher();
        var service = new RoomService(
            database,
            publisher,
            new WebSocketConnectionHub(),
            NullLogger<RoomService>.Instance);

        RoomResult<RoomResponse> result = await service.CreateAsync(
            Guid.NewGuid(),
            new CreateRoomRequest(
                Guid.NewGuid(),
                new byte[10],
                RoomAlgorithm.Rc5,
                RoomCipherMode.Cbc,
                RoomPadding.Pkcs7),
            CancellationToken.None);

        Assert.Equal(RoomResultStatus.InvalidInput, result.Status);
    }

    [Fact]
    public async Task JoinAsync_RejectsInvalidPublicKeyBeforeDatabaseAccess()
    {
        await using MessengerDbContext database = CreateContext();
        await using RabbitMqPublisher publisher = CreatePublisher();
        var service = new RoomService(
            database,
            publisher,
            new WebSocketConnectionHub(),
            NullLogger<RoomService>.Instance);

        RoomResult<RoomResponse> result = await service.JoinAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new JoinRoomRequest(new byte[10]),
            CancellationToken.None);

        Assert.Equal(RoomResultStatus.InvalidInput, result.Status);
    }

    [Fact]
    public async Task CreateAsync_RejectsUnsupportedKeyParametersBeforeDatabaseAccess()
    {
        await using MessengerDbContext database = CreateContext();
        await using RabbitMqPublisher publisher = CreatePublisher();
        var service = new RoomService(
            database,
            publisher,
            new WebSocketConnectionHub(),
            NullLogger<RoomService>.Instance);

        RoomResult<RoomResponse> result = await service.CreateAsync(
            Guid.NewGuid(),
            new CreateRoomRequest(
                Guid.NewGuid(),
                Enumerable.Repeat((byte)0x20, Room.PublicKeySizeBytes).ToArray(),
                RoomAlgorithm.Rc5,
                RoomCipherMode.Cbc,
                RoomPadding.Pkcs7,
                KeySizeBytes: 8,
                Rounds: 12),
            CancellationToken.None);

        Assert.Equal(RoomResultStatus.InvalidInput, result.Status);
    }

    private static MessengerDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<MessengerDbContext>()
            .UseNpgsql(TestConnectionString)
            .Options;
        return new MessengerDbContext(options);
    }

    private static RabbitMqPublisher CreatePublisher()
    {
        return new RabbitMqPublisher(
            Options.Create(new RabbitMqOptions()),
            NullLogger<RabbitMqPublisher>.Instance);
    }
}
