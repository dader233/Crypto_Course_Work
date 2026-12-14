using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Messenger.Contracts.Auth;

namespace Messenger.Client.Services;

public sealed class AuthApiClient : IAuthApiClient
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly Uri _serverAddress;

    public AuthApiClient(HttpClient httpClient, Uri? serverAddress = null)
    {
        _httpClient = httpClient;
        Uri address = serverAddress ?? new Uri("http://localhost:5080/");
        _serverAddress = new Uri(
            address.AbsoluteUri.TrimEnd('/') + "/",
            UriKind.Absolute);
    }

    public async Task<AuthUserResponse> RegisterAsync(
        string login,
        string password,
        CancellationToken cancellationToken = default)
    {
        AuthUserResponse response = await SendAsync<AuthUserResponse>(
            HttpMethod.Post,
            "api/auth/register",
            token: null,
            new RegisterRequest(login, password),
            cancellationToken).ConfigureAwait(false);
        return ValidateUser(response);
    }

    public async Task<AuthResponse> LoginAsync(
        string login,
        string password,
        CancellationToken cancellationToken = default)
    {
        AuthResponse response = await SendAsync<AuthResponse>(
            HttpMethod.Post,
            "api/auth/login",
            token: null,
            new LoginRequest(login, password),
            cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(response.Token))
        {
            throw InvalidResponse();
        }

        return response with { User = ValidateUser(response.User) };
    }

    public async Task<AuthUserResponse> GetCurrentUserAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        AuthUserResponse response = await SendAsync<AuthUserResponse>(
            HttpMethod.Get,
            "api/auth/me",
            token,
            body: null,
            cancellationToken).ConfigureAwait(false);
        return ValidateUser(response);
    }

    public async Task LogoutAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        await SendTextAsync(
            HttpMethod.Post,
            "api/auth/logout",
            token,
            body: null,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> SendAsync<T>(
        HttpMethod method,
        string path,
        string? token,
        object? body,
        CancellationToken cancellationToken)
    {
        string content = await SendTextAsync(
            method,
            path,
            token,
            body,
            cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(content))
        {
            throw InvalidResponse();
        }

        try
        {
            return JsonSerializer.Deserialize<T>(content, JsonOptions)
                ?? throw InvalidResponse();
        }
        catch (JsonException exception)
        {
            throw InvalidResponse(exception);
        }
    }

    private async Task<string> SendTextAsync(
        HttpMethod method,
        string path,
        string? token,
        object? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            method,
            new Uri(_serverAddress, path));
        if (body is not null)
        {
            request.Content = new StringContent(
                JsonSerializer.Serialize(body, JsonOptions),
                Encoding.UTF8,
                "application/json");
        }

        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
        }

        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(
                request,
                cancellationToken).ConfigureAwait(false);
            string content = await response.Content.ReadAsStringAsync(
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw CreateError(response.StatusCode, content);
            }

            return content;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException exception)
        {
            throw new AuthApiException(
                statusCode: null,
                "Сервер не ответил вовремя. Повторите попытку.",
                exception);
        }
        catch (HttpRequestException exception)
        {
            throw new AuthApiException(
                statusCode: null,
                "Не удалось подключиться к серверу.",
                exception);
        }
    }

    private static AuthApiException CreateError(
        HttpStatusCode statusCode,
        string content)
    {
        string message = statusCode switch
        {
            HttpStatusCode.Unauthorized =>
                "Сессия недействительна или введены неверные учётные данные.",
            HttpStatusCode.Conflict =>
                "Пользователь с таким логином уже существует.",
            _ => $"Ошибка сервера: HTTP {(int)statusCode}."
        };

        try
        {
            ApiErrorResponse? error =
                JsonSerializer.Deserialize<ApiErrorResponse>(content, JsonOptions);
            if (!string.IsNullOrWhiteSpace(error?.Error))
            {
                message = error.Error.Trim();
            }
        }
        catch (JsonException)
        {
        }

        return new AuthApiException(statusCode, message);
    }

    private static AuthUserResponse ValidateUser(AuthUserResponse? user)
    {
        if (user is null
            || user.UserId == Guid.Empty
            || string.IsNullOrWhiteSpace(user.Login))
        {
            throw InvalidResponse();
        }

        return user;
    }

    private static AuthApiException InvalidResponse(Exception? innerException = null)
    {
        return new AuthApiException(
            statusCode: null,
            "Сервер вернул некорректный ответ.",
            innerException);
    }
}
