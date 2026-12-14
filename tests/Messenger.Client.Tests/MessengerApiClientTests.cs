using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Messenger.Client.Services;
using Messenger.Contracts.Contacts;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Tests;

public sealed class MessengerApiClientTests
{
    [Fact]
    public async Task GetContactsAsync_SendsBearerAndParsesList()
    {
        ContactResponse contact = new(Guid.NewGuid(), "alice");
        var handler = new Handler((_, _) => JsonResponse(
            HttpStatusCode.OK,
            new[] { contact }));
        using var httpClient = new HttpClient(handler);
        var client = new MessengerApiClient(httpClient);

        IReadOnlyList<ContactResponse> contacts =
            await client.GetContactsAsync("secret-token");

        Request request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://localhost:5080/api/contacts", request.Uri.ToString());
        Assert.Equal("secret-token", request.Authorization?.Parameter);
        Assert.Equal(contact, Assert.Single(contacts));
    }

    [Theory]
    [InlineData("incoming")]
    [InlineData("outgoing")]
    public async Task GetContactRequestsAsync_UsesExpectedEndpoint(string direction)
    {
        var handler = new Handler((_, _) => JsonResponse(
            HttpStatusCode.OK,
            Array.Empty<ContactRequestResponse>()));
        using var httpClient = new HttpClient(handler);
        var client = new MessengerApiClient(httpClient);

        if (direction == "incoming")
        {
            await client.GetIncomingContactRequestsAsync("token");
        }
        else
        {
            await client.GetOutgoingContactRequestsAsync("token");
        }

        Request request = Assert.Single(handler.Requests);
        Assert.Equal(
            $"http://localhost:5080/api/contacts/requests/{direction}",
            request.Uri.ToString());
    }

    [Fact]
    public async Task SendContactRequestAsync_PostsLogin()
    {
        var contact = new ContactResponse(Guid.NewGuid(), "alice");
        var handler = new Handler((_, _) => JsonResponse(
            HttpStatusCode.Created,
            contact));
        using var httpClient = new HttpClient(handler);
        var client = new MessengerApiClient(httpClient);

        ContactResponse result = await client.SendContactRequestAsync("token", "alice");

        Request request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "http://localhost:5080/api/contacts/requests",
            request.Uri.ToString());
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.Equal("alice", body.RootElement.GetProperty("login").GetString());
        Assert.Equal(contact, result);
    }

    [Fact]
    public async Task ContactActions_UseExpectedVerbsAndPaths()
    {
        Guid userId = Guid.NewGuid();
        var handler = new Handler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        using var httpClient = new HttpClient(handler);
        var client = new MessengerApiClient(httpClient);

        await client.AcceptContactRequestAsync("token", userId);
        await client.RejectContactRequestAsync("token", userId);
        await client.DeleteContactAsync("token", userId);

        Assert.Collection(
            handler.Requests,
            request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.EndsWith(
                    $"/api/contacts/requests/{userId:D}/accept",
                    request.Uri.ToString());
            },
            request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.EndsWith(
                    $"/api/contacts/requests/{userId:D}/reject",
                    request.Uri.ToString());
            },
            request =>
            {
                Assert.Equal(HttpMethod.Delete, request.Method);
                Assert.EndsWith(
                    $"/api/contacts/{userId:D}",
                    request.Uri.ToString());
            });
    }

    [Fact]
    public async Task RoomActions_UseExpectedVerbsPathsAndParseResponse()
    {
        Guid roomId = Guid.NewGuid();
        RoomResponse response = CreateRoom(roomId, RoomStatus.Active);
        var handler = new Handler((_, _) =>
            JsonResponse(HttpStatusCode.OK, response));
        using var httpClient = new HttpClient(handler);
        var client = new MessengerApiClient(httpClient);

        RoomResponse connected = await client.ConnectRoomAsync("token", roomId);
        await client.DisconnectRoomAsync("token", roomId);
        await client.CloseRoomAsync("token", roomId);

        Assert.Equal(roomId, connected.RoomId);
        Assert.Equal(3, handler.Requests.Count);
        Assert.EndsWith($"/api/rooms/{roomId:D}/connect", handler.Requests[0].Uri.ToString());
        Assert.EndsWith($"/api/rooms/{roomId:D}/disconnect", handler.Requests[1].Uri.ToString());
        Assert.EndsWith($"/api/rooms/{roomId:D}/close", handler.Requests[2].Uri.ToString());
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("token", request.Authorization?.Parameter);
        });
    }

    [Fact]
    public async Task GetRoomsAsync_ParsesPendingAndActiveLists()
    {
        Guid roomId = Guid.NewGuid();
        RoomResponse active = CreateRoom(roomId, RoomStatus.Active);
        var handler = new Handler((request, _) =>
            request.RequestUri!.AbsolutePath.EndsWith("/pending", StringComparison.Ordinal)
                ? JsonResponse(HttpStatusCode.OK, Array.Empty<RoomResponse>())
                : JsonResponse(HttpStatusCode.OK, new[] { active }));
        using var httpClient = new HttpClient(handler);
        var client = new MessengerApiClient(httpClient);

        IReadOnlyList<RoomResponse> pending = await client.GetPendingRoomsAsync("token");
        IReadOnlyList<RoomResponse> rooms = await client.GetActiveRoomsAsync("token");

        Assert.Empty(pending);
        Assert.Equal(roomId, Assert.Single(rooms).RoomId);
        Assert.Equal(
            "http://localhost:5080/api/rooms/pending",
            handler.Requests[0].Uri.ToString());
        Assert.Equal(
            "http://localhost:5080/api/rooms/active",
            handler.Requests[1].Uri.ToString());
    }

    [Fact]
    public async Task ServerError_IsReturnedAsSafeApiException()
    {
        var handler = new Handler((_, _) => JsonResponse(
            HttpStatusCode.Conflict,
            new Messenger.Contracts.Auth.ApiErrorResponse("Контакт уже существует.")));
        using var httpClient = new HttpClient(handler);
        var client = new MessengerApiClient(httpClient);

        ApiException exception = await Assert.ThrowsAsync<ApiException>(
            () => client.SendContactRequestAsync("token", "alice"));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal("Контакт уже существует.", exception.Message);
    }

    private static RoomResponse CreateRoom(Guid roomId, RoomStatus status)
    {
        return new RoomResponse(
            roomId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            new byte[256],
            status == RoomStatus.Pending ? null : new byte[256],
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            status,
            CreatorConnected: true,
            PartnerConnected: status == RoomStatus.Active,
            DateTimeOffset.UtcNow,
            null,
            null);
    }

    private static Task<HttpResponseMessage> JsonResponse<T>(
        HttpStatusCode statusCode,
        T value)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        string json = JsonSerializer.Serialize(value, options);
        return Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
    }

    private sealed class Handler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public List<Request> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Request(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization,
                body));
            return await responder(request, cancellationToken);
        }
    }

    private sealed record Request(
        HttpMethod Method,
        Uri Uri,
        System.Net.Http.Headers.AuthenticationHeaderValue? Authorization,
        string? Body);
}
