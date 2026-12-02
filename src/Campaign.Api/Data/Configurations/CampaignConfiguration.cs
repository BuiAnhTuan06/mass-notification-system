using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Data.Configurations;

/// <summary>
/// Cấu hình Fluent API cho bảng campaigns.
/// </summary>
public sealed class CampaignConfiguration : IEntityTypeConfiguration<Campaign>
{
    public void Configure(EntityTypeBuilder<Campaign> builder)
    {
        builder.ToTable("campaigns");

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(c => c.Name)
            .HasColumnName("name")
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(c => c.Channel)
            .HasColumnName("channel")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(c => c.Subject)
            .HasColumnName("subject")
            .HasMaxLength(250);

        builder.Property(c => c.Body)
            .HasColumnName("body")
            .HasColumnType("text")
            .IsRequired();

        builder.Property(c => c.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(CampaignStatus.Draft)
            .IsRequired();

        builder.Property(c => c.TotalRecipients)
            .HasColumnName("total_recipients")
            .HasDefaultValue(0)
            .IsRequired();

        builder.Property(c => c.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .IsRequired();

        builder.Property(c => c.StartedAtUtc)
            .HasColumnName("started_at_utc");

        builder.Property(c => c.CompletedAtUtc)
            .HasColumnName("completed_at_utc");

        builder.Property(c => c.UpdatedAtUtc)
            .HasColumnName("updated_at_utc")
            .IsRequired();

        builder.HasIndex(c => new { c.Status, c.CreatedAtUtc })
            .IsDescending(false, true)
            .HasDatabaseName("ix_campaigns_status_created");
    }
}
