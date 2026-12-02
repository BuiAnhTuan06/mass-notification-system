using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MassNotification.CampaignApi.Data.Configurations;

/// <summary>
/// Cấu hình Fluent API cho bảng outbox_messages.
/// </summary>
public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages");

        builder.HasKey(o => o.Id);

        builder.Property(o => o.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(o => o.AggregateType)
            .HasColumnName("aggregate_type")
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(o => o.AggregateId)
            .HasColumnName("aggregate_id")
            .IsRequired();

        builder.Property(o => o.MessageType)
            .HasColumnName("message_type")
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(o => o.Payload)
            .HasColumnName("payload")
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(o => o.CorrelationId)
            .HasColumnName("correlation_id")
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(o => o.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .IsRequired();

        builder.Property(o => o.ProcessedAtUtc)
            .HasColumnName("processed_at_utc");

        builder.Property(o => o.PublishAttempts)
            .HasColumnName("publish_attempts")
            .HasDefaultValue(0)
            .IsRequired();

        builder.Property(o => o.LastError)
            .HasColumnName("last_error")
            .HasMaxLength(1000);

        builder.HasIndex(o => o.CreatedAtUtc)
            .HasFilter("processed_at_utc IS NULL")
            .HasDatabaseName("ix_outbox_unprocessed");
    }
}
