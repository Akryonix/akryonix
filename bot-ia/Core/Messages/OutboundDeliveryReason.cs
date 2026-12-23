namespace Akryonix.BotIa.Core.Messages;

/// <summary>
/// Códigos fijos y sin datos sensibles que explican el resultado de una entrega saliente.
/// </summary>
public static class OutboundDeliveryReason
{
    public const string ConversationHumanAttending = "conversation_human_attending";
    public const string ConversationClosed = "conversation_closed";
    public const string ChannelInactive = "channel_inactive";
    public const string MissingCredentials = "missing_credentials";
    public const string InvalidCredentials = "invalid_credentials";
    public const string RetryableRejection = "retryable_rejection";
    public const string RetryAttemptsExhausted = "retry_attempts_exhausted";
    public const string PermanentRejection = "permanent_rejection";
    public const string AmbiguousResponse = "ambiguous_response";
    public const string TransportTimeout = "transport_timeout";
    public const string TransportError = "transport_error";
    public const string InterruptedSendingReservation = "interrupted_sending_reservation";
    public const string ConfirmationFailed = "confirmation_failed";
    public const string InvalidMessageState = "invalid_message_state";
}
