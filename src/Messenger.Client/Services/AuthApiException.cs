using System.Net;

namespace Messenger.Client.Services;

public sealed class AuthApiException(
    HttpStatusCode? statusCode,
    string message,
    Exception? innerException = null)
    : Exception(message, innerException)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}
