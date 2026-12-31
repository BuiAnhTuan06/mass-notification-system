using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MassNotification.CampaignApi.Data.Configurations;

/// <summary>
/// Cấu hình Fluent API cho bảng consumed_messages dùng kiểm tra idempotency theo MessageId.
/// </summary>
public sealed class ConsumedMessageConfiguration : IEntityTypeConfiguration<ConsumedMessage>
{
    public void Configure(EntityTypeBuilder<ConsumedMessage> builder)
    {
        builder.ToTable("consumed_messages");

        builder.HasKey(m => m.MessageId);

        builder.Property(m => m.MessageId)
            .HasColumnName("message_id")
            .ValueGeneratedNever();

        builder.Property(m => m.DeliveryId)
            .HasColumnName("delivery_id")
            .IsRequired();

        builder.Property(m => m.CampaignId)
            .HasColumnName("campaign_id")
            .IsRequired();

        builder.Property(m => m.WorkerId)
            .HasColumnName("worker_id")
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(m => m.Outcome)
            .HasColumnName("outcome")
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(m => m.ProcessedAtUtc)
            .HasColumnName("processed_at_utc")
            .IsRequired();

        builder.HasIndex(m => m.DeliveryId)
            .HasDatabaseName("ix_consumed_messages_delivery_id");
    }
}
