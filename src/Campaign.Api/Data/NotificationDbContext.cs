using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace MassNotification.CampaignApi.Data;

/// <summary>
/// DbContext quản lý toàn bộ trạng thái chiến dịch, người nhận, job gửi và outbox.
/// </summary>
public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<Campaign> Campaigns => Set<Campaign>();

    public DbSet<Recipient> Recipients => Set<Recipient>();

    public DbSet<Delivery> Deliveries => Set<Delivery>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<ConsumedMessage> ConsumedMessages => Set<ConsumedMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(NotificationDbContext).Assembly);
    }
}
