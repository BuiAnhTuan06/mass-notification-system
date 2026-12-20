using Microsoft.EntityFrameworkCore;

namespace Notification.Worker.Data;

/// <summary>
/// DbContext độc lập của Notification.Worker chỉ thao tác trên bảng deliveries.
/// </summary>
public sealed class WorkerDbContext(DbContextOptions<WorkerDbContext> options) : DbContext(options)
{
    public DbSet<DeliveryRecord> Deliveries => Set<DeliveryRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DeliveryRecord>(builder =>
        {
            builder.ToTable("deliveries");
            builder.HasKey(d => d.Id);

            builder.Property(d => d.Id).HasColumnName("id").ValueGeneratedNever();
            builder.Property(d => d.CampaignId).HasColumnName("campaign_id").IsRequired();
            builder.Property(d => d.RecipientId).HasColumnName("recipient_id").IsRequired();
            builder.Property(d => d.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20).IsRequired();
            builder.Property(d => d.AttemptCount).HasColumnName("attempt_count").IsRequired();
            builder.Property(d => d.ManualRetryCount).HasColumnName("manual_retry_count").IsRequired();
            builder.Property(d => d.LastError).HasColumnName("last_error").HasMaxLength(1000);
            builder.Property(d => d.LastAttemptAtUtc).HasColumnName("last_attempt_at_utc");
            builder.Property(d => d.SentAtUtc).HasColumnName("sent_at_utc");
            builder.Property(d => d.ProcessedByWorker).HasColumnName("processed_by_worker").HasMaxLength(100);
            builder.Property(d => d.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            builder.Property(d => d.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });
    }
}
