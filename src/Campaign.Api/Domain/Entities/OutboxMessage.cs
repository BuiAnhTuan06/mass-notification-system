namespace MassNotification.CampaignApi.Domain.Entities;

/// <summary>
/// Bản ghi sự kiện theo mẫu Transactional Outbox chờ phát lên RabbitMQ.
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public string AggregateType { get; set; } = string.Empty;

    public Guid AggregateId { get; set; }

    public string MessageType { get; set; } = string.Empty;

    public string Payload { get; set; } = string.Empty;

    public string CorrelationId { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? ProcessedAtUtc { get; set; }

    public int PublishAttempts { get; set; }

    public string? LastError { get; set; }
}
