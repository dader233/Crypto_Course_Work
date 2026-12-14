using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Messenger.Contracts.Auth;

namespace Messenger.Client.Services;

internal sealed class ApiTransport
{
    private static readonly JsonSerializerOptions JsonOptions =
        CreateJsonOptions();
    private readonly HttpClient _httpClient;
    private readonly Uri _serverAddress;

    public ApiTransport(HttpClient httpClient, Uri? serverAddress)
    {
        _httpClient = httpClient;
        Uri address = serverAddress ?? new Uri("http://localhost:5080/");
        _serverAddress = new Uri(
            address.AbsoluteUri.TrimEnd('/') + "/",
            UriKind.Absolute);
    }

    public Task<T> GetAsync<T>(
        string path,
        string token,
        CancellationToken cancellationToken)
    {
        return SendAsync<T>(
            HttpMethod.Get,
            path,
            token,
            body: null,
            cancellationToken);
    }

    public Task<T> PostAsync<T>(
        string path,
        string token,
        object? body,
        CancellationToken cancellationToken)
    {
        return SendAsync<T>(
            HttpMethod.Post,
            path,
            token,
            body,
            cancellationToken);
    }

    public Task PostAsync(
        string path,
        string token,
        object? body,
        CancellationToken cancellationToken)
    {
        return SendTextAsync(
            HttpMethod.Post,
            path,
            token,
            body,
            cancellationToken);
    }

    public Task DeleteAsync(
        string path,
        string token,
        CancellationToken cancellationToken)
    {
        return SendTextAsync(
            HttpMethod.Delete,
            path,
            token,
            body: null,
            cancellationToken);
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
            throw new ApiException(
                statusCode: null,
                "Сервер не ответил вовремя. Повторите попытку.",
                exception);
        }
        catch (HttpRequestException exception)
        {
            throw new ApiException(
                statusCode: null,
                "Не удалось подключиться к серверу.",
                exception);
        }
    }

    private static ApiException CreateError(
        HttpStatusCode statusCode,
        string content)
    {
        string message = statusCode switch
        {
            HttpStatusCode.Unauthorized =>
                "Сессия недействительна или введены неверные учётные данные.",
            HttpStatusCode.Conflict =>
                "Операция конфликтует с текущим состоянием данных.",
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

        return new ApiException(statusCode, message);
    }

    private static ApiException InvalidResponse(Exception? innerException = null)
    {
        return new ApiException(
            statusCode: null,
            "Сервер вернул некорректный ответ.",
            innerException);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
