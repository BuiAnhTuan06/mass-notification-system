using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MassNotification.CampaignApi.Data.Configurations;

/// <summary>
/// Cấu hình Fluent API cho bảng recipients.
/// </summary>
public sealed class RecipientConfiguration : IEntityTypeConfiguration<Recipient>
{
    public void Configure(EntityTypeBuilder<Recipient> builder)
    {
        builder.ToTable("recipients");

        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(r => r.CampaignId)
            .HasColumnName("campaign_id")
            .IsRequired();

        builder.Property(r => r.Address)
            .HasColumnName("address")
            .HasMaxLength(320)
            .IsRequired();

        builder.Property(r => r.NormalizedAddress)
            .HasColumnName("normalized_address")
            .HasMaxLength(320)
            .IsRequired();

        builder.Property(r => r.DisplayName)
            .HasColumnName("display_name")
            .HasMaxLength(150);

        builder.Property(r => r.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .IsRequired();

        builder.HasOne(r => r.Campaign)
            .WithMany(c => c.Recipients)
            .HasForeignKey(r => r.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(r => new { r.CampaignId, r.NormalizedAddress })
            .IsUnique()
            .HasDatabaseName("ux_recipients_campaign_address");
    }
}
