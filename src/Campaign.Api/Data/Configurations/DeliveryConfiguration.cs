using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Data.Configurations;

/// <summary>
/// Cấu hình Fluent API cho bảng deliveries.
/// </summary>
public sealed class DeliveryConfiguration : IEntityTypeConfiguration<Delivery>
{
    public void Configure(EntityTypeBuilder<Delivery> builder)
    {
        builder.ToTable("deliveries");

        builder.HasKey(d => d.Id);

        builder.Property(d => d.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(d => d.CampaignId)
            .HasColumnName("campaign_id")
            .IsRequired();

        builder.Property(d => d.RecipientId)
            .HasColumnName("recipient_id")
            .IsRequired();

        builder.Property(d => d.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(DeliveryStatus.Pending)
            .IsRequired();

        builder.Property(d => d.AttemptCount)
            .HasColumnName("attempt_count")
            .HasDefaultValue(0)
            .IsRequired();

        builder.Property(d => d.ManualRetryCount)
            .HasColumnName("manual_retry_count")
            .HasDefaultValue(0)
            .IsRequired();

        builder.Property(d => d.LastError)
            .HasColumnName("last_error")
            .HasMaxLength(1000);

        builder.Property(d => d.LastAttemptAtUtc)
            .HasColumnName("last_attempt_at_utc");

        builder.Property(d => d.SentAtUtc)
            .HasColumnName("sent_at_utc");

        builder.Property(d => d.ProcessedByWorker)
            .HasColumnName("processed_by_worker")
            .HasMaxLength(100);

        builder.Property(d => d.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .IsRequired();

        builder.Property(d => d.UpdatedAtUtc)
            .HasColumnName("updated_at_utc")
            .IsRequired();

        builder.HasOne(d => d.Campaign)
            .WithMany(c => c.Deliveries)
            .HasForeignKey(d => d.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(d => d.Recipient)
            .WithOne(r => r.Delivery)
            .HasForeignKey<Delivery>(d => d.RecipientId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(d => new { d.CampaignId, d.RecipientId })
            .IsUnique()
            .HasDatabaseName("ux_deliveries_campaign_recipient");

        builder.HasIndex(d => new { d.CampaignId, d.Status })
            .HasDatabaseName("ix_deliveries_campaign_status");
    }
}
