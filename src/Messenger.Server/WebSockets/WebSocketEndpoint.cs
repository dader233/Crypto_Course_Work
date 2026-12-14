using System.Globalization;
using System.Net.WebSockets;
using System.Security.Claims;
using Messenger.Contracts.Delivery;
using Messenger.Server.Broker;
using Messenger.Server.Security;

namespace Messenger.Server.WebSockets;

public static class WebSocketEndpoint
{
    public static IEndpointRouteBuilder MapWebSocketEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.Map("/api/ws", HandleAsync).RequireAuthorization();
        return endpoints;
    }

    private static async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(
                new { error = "Ожидается WebSocket-подключение." },
                context.RequestAborted);
            return;
        }

        if (!TryGetIds(
                context.User,
                out Guid userId,
                out Guid sessionId,
                out DateTimeOffset expiresAtUtc))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        TimeSpan remaining = expiresAtUtc - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        WebSocketConnectionHub hub =
            context.RequestServices.GetRequiredService<WebSocketConnectionHub>();
        RabbitMqDeliveryConsumer consumer =
            context.RequestServices.GetRequiredService<RabbitMqDeliveryConsumer>();
        ILogger logger = context.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("Messenger.Server.WebSockets");

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        var connection = new WebSocketConnection(
            userId,
            sessionId,
            socket,
            expiresAtUtc);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted);
        lifetime.CancelAfter(remaining);
        hub.AddConnection(connection);
        try
        {
            await consumer.ConnectionOpenedAsync(userId);
            await ReceiveAcksAsync(socket, connection, logger, lifetime.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException exception)
        {
            logger.LogDebug(exception, "Сервер завершает WebSocket-соединение.");
        }
        catch (WebSocketException exception)
        {
            logger.LogDebug(exception, "WebSocket-соединение пользователя прервано.");
        }
        finally
        {
            hub.RemoveConnection(connection);
            await CloseOutputAsync(socket, logger);
            await consumer.ConnectionClosedAsync(userId);
        }
    }

    private static async Task ReceiveAcksAsync(
        WebSocket socket,
        WebSocketConnection connection,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[4096];
        while (socket.State == WebSocketState.Open)
        {
            using var frame = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                if (result.MessageType != WebSocketMessageType.Text
                    || frame.Length + result.Count > DeliveryFrameCodec.MaximumAckFrameBytes)
                {
                    await CloseForProtocolViolationAsync(socket, cancellationToken);
                    return;
                }

                frame.Write(buffer.AsSpan(0, result.Count));
            }
            while (!result.EndOfMessage);

            if (!DeliveryFrameCodec.TryReadAck(
                    frame.GetBuffer().AsSpan(0, checked((int)frame.Length)),
                    out DeliveryAck? ack,
                    out _)
                || ack is null)
            {
                logger.LogWarning(
                    "Пользователь {UserId} отправил некорректный кадр подтверждения.",
                    connection.UserId);
                await CloseForProtocolViolationAsync(socket, cancellationToken);
                return;
            }

            if (!connection.TryAcknowledge(ack))
            {
                logger.LogDebug(
                    "Подтверждение пользователя {UserId} не совпало с ожидаемым фрагментом.",
                    connection.UserId);
            }
        }
    }

    private static async Task CloseForProtocolViolationAsync(
        WebSocket socket,
        CancellationToken cancellationToken)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            await socket.CloseOutputAsync(
                WebSocketCloseStatus.PolicyViolation,
                "Ожидалось подтверждение доставленного фрагмента.",
                cancellationToken);
        }
    }

    private static async Task CloseOutputAsync(WebSocket socket, ILogger logger)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseOutputAsync(
                WebSocketCloseStatus.NormalClosure,
                "Соединение закрыто.",
                timeout.Token);
        }
        catch (Exception exception) when (
            exception is WebSocketException
                or OperationCanceledException
                or ObjectDisposedException)
        {
            logger.LogDebug(exception, "Не удалось штатно закрыть WebSocket.");
        }
    }

    private static bool TryGetIds(
        ClaimsPrincipal user,
        out Guid userId,
        out Guid sessionId,
        out DateTimeOffset expiresAtUtc)
    {
        if (!Guid.TryParse(
                user.FindFirstValue(ClaimTypes.NameIdentifier),
                out userId))
        {
            sessionId = Guid.Empty;
            expiresAtUtc = default;
            return false;
        }

        if (!Guid.TryParse(
                user.FindFirstValue(SessionAuthenticationDefaults.SessionIdClaim),
                out sessionId)
            || !DateTimeOffset.TryParse(
                user.FindFirstValue(SessionAuthenticationDefaults.ExpiresAtUtcClaim),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out expiresAtUtc))
        {
            sessionId = Guid.Empty;
            expiresAtUtc = default;
            return false;
        }

        return true;
    }
}
