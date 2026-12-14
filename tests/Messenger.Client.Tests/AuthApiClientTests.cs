using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Messenger.Client.Services;
using Messenger.Contracts.Auth;

namespace Messenger.Client.Tests;

public sealed class AuthApiClientTests
{
    [Fact]
    public async Task LoginAsync_PostsToDefaultAddressAndParsesSession()
    {
        var session = new AuthResponse(
            "session-token",
            DateTimeOffset.UtcNow.AddHours(8),
            new AuthUserResponse(Guid.NewGuid(), "alice"));
        var handler = new RecordingHandler((_, _) =>
            JsonResponse(HttpStatusCode.OK, session));
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);

        AuthResponse result = await client.LoginAsync("alice", "StrongPassword1");

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "http://localhost:5080/api/auth/login",
            request.Uri.ToString());
        Assert.Null(request.Authorization);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.Equal("alice", body.RootElement.GetProperty("login").GetString());
        Assert.Equal(
            "StrongPassword1",
            body.RootElement.GetProperty("password").GetString());
        Assert.Equal(session.Token, result.Token);
        Assert.Equal("alice", result.User.Login);
    }

    [Fact]
    public async Task RegisterAsync_Conflict_UsesServerError()
    {
        var handler = new RecordingHandler((_, _) =>
            JsonResponse(
                HttpStatusCode.Conflict,
                new ApiErrorResponse("Пользователь с таким логином уже существует.")));
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);

        AuthApiException exception = await Assert.ThrowsAsync<AuthApiException>(
            () => client.RegisterAsync("alice", "StrongPassword1"));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Equal(
            "Пользователь с таким логином уже существует.",
            exception.Message);
    }

    [Fact]
    public async Task GetCurrentUserAsync_SendsBearerToken()
    {
        var user = new AuthUserResponse(Guid.NewGuid(), "alice");
        var handler = new RecordingHandler((_, _) =>
            JsonResponse(HttpStatusCode.OK, user));
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);

        AuthUserResponse result = await client.GetCurrentUserAsync("secret-token");

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://localhost:5080/api/auth/me", request.Uri.ToString());
        Assert.Equal("Bearer", request.Authorization?.Scheme);
        Assert.Equal("secret-token", request.Authorization?.Parameter);
        Assert.Equal(user, result);
    }

    [Fact]
    public async Task LogoutAsync_NoContent_SendsBearerToken()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);

        await client.LogoutAsync("secret-token");

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "http://localhost:5080/api/auth/logout",
            request.Uri.ToString());
        Assert.Equal("secret-token", request.Authorization?.Parameter);
    }

    [Fact]
    public async Task NetworkFailure_IsWrappedWithoutInternalDetails()
    {
        var handler = new RecordingHandler((_, _) =>
            throw new HttpRequestException("internal-host-secret"));
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);

        AuthApiException exception = await Assert.ThrowsAsync<AuthApiException>(
            () => client.LoginAsync("alice", "StrongPassword1"));

        Assert.Null(exception.StatusCode);
        Assert.DoesNotContain("internal-host-secret", exception.Message);
        Assert.Contains("Не удалось подключиться", exception.Message);
    }

    [Fact]
    public async Task TimeoutWithoutCallerCancellation_IsWrappedAsUnavailable()
    {
        var handler = new RecordingHandler((_, _) =>
            throw new TaskCanceledException("timeout"));
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);

        AuthApiException exception = await Assert.ThrowsAsync<AuthApiException>(
            () => client.LoginAsync("alice", "StrongPassword1"));

        Assert.Null(exception.StatusCode);
        Assert.Contains("не ответил вовремя", exception.Message);
    }

    [Fact]
    public async Task CallerCancellation_IsNotConvertedToApiError()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new RecordingHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.LoginAsync(
                "alice",
                "StrongPassword1",
                cancellation.Token));
    }

    [Fact]
    public async Task MalformedSuccessResponse_IsSafeApiError()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{broken",
                    Encoding.UTF8,
                    "application/json")
            }));
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);

        AuthApiException exception = await Assert.ThrowsAsync<AuthApiException>(
            () => client.LoginAsync("alice", "StrongPassword1"));

        Assert.Null(exception.StatusCode);
        Assert.Equal("Сервер вернул некорректный ответ.", exception.Message);
    }

    [Fact]
    public async Task UnauthorizedWithoutBody_UsesNeutralFallback()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(string.Empty)
            }));
        using var httpClient = new HttpClient(handler);
        var client = new AuthApiClient(httpClient);

        AuthApiException exception = await Assert.ThrowsAsync<AuthApiException>(
            () => client.GetCurrentUserAsync("expired-token"));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Contains("Сессия недействительна", exception.Message);
        Assert.DoesNotContain("Неверный логин или пароль", exception.Message);
    }

    private static Task<HttpResponseMessage> JsonResponse<T>(
        HttpStatusCode statusCode,
        T value)
    {
        string json = JsonSerializer.Serialize(
            value,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
    }

    private sealed class RecordingHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization,
                body));
            return await responder(request, cancellationToken);
        }
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        Uri Uri,
        System.Net.Http.Headers.AuthenticationHeaderValue? Authorization,
        string? Body);
}
