using MediatR;
using Microsoft.Extensions.Logging;

namespace SolaxHub.Application.Common;

/// <summary>
/// Runs the handlers of a notification one after the other, each inside its own try/catch, so a
/// failing output (KNX, UDP, MQTT, dashboard) never stops another one and never ends the poll cycle.
/// MediatR's default publisher stops at the first handler that throws.
/// </summary>
internal sealed class IsolatingNotificationPublisher : INotificationPublisher
{
    private readonly ILogger<IsolatingNotificationPublisher> _logger;

    public IsolatingNotificationPublisher(ILogger<IsolatingNotificationPublisher> logger)
    {
        _logger = logger;
    }

    public async Task Publish(
        IEnumerable<NotificationHandlerExecutor> handlerExecutors,
        INotification notification,
        CancellationToken cancellationToken)
    {
        foreach (var handler in handlerExecutors)
        {
            try
            {
                await handler.HandlerCallback(notification, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Shutdown: let the caller stop, do not report it as a handler failure.
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Notification handler {Handler} failed for {Notification}; the other handlers still run",
                    handler.HandlerInstance.GetType().Name, notification.GetType().Name);
            }
        }
    }
}
