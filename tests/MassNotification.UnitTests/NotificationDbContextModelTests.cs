using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace MassNotification.UnitTests;

public class NotificationDbContextModelTests
{
    private static NotificationDbContext CreateModelOnlyContext()
    {
        DbContextOptions<NotificationDbContext> options = new DbContextOptionsBuilder<NotificationDbContext>()
            .UseNpgsql("Host=localhost;Database=verify_model")
            .Options;

        return new NotificationDbContext(options);
    }

    [Fact]
    public void DbContext_ShouldMapTablesToSnakeCaseNames()
    {
        using NotificationDbContext db = CreateModelOnlyContext();

        IEntityType? campaign = db.Model.FindEntityType(typeof(Campaign));
        IEntityType? recipient = db.Model.FindEntityType(typeof(Recipient));
        IEntityType? delivery = db.Model.FindEntityType(typeof(Delivery));
        IEntityType? outbox = db.Model.FindEntityType(typeof(OutboxMessage));
        IEntityType? consumed = db.Model.FindEntityType(typeof(ConsumedMessage));

        Assert.Equal("campaigns", campaign?.GetTableName());
        Assert.Equal("recipients", recipient?.GetTableName());
        Assert.Equal("deliveries", delivery?.GetTableName());
        Assert.Equal("outbox_messages", outbox?.GetTableName());
        Assert.Equal("consumed_messages", consumed?.GetTableName());
    }

    [Fact]
    public void DbContext_ShouldConfigureExpectedIndexesAndUniqueConstraints()
    {
        using NotificationDbContext db = CreateModelOnlyContext();

        IEntityType recipient = db.Model.FindEntityType(typeof(Recipient))!;
        IEntityType delivery = db.Model.FindEntityType(typeof(Delivery))!;
        IEntityType outbox = db.Model.FindEntityType(typeof(OutboxMessage))!;
        IEntityType consumed = db.Model.FindEntityType(typeof(ConsumedMessage))!;

        IIndex? recipientUnique = recipient.GetIndexes()
            .FirstOrDefault(i => i.GetDatabaseName() == "ux_recipients_campaign_address");
        Assert.NotNull(recipientUnique);
        Assert.True(recipientUnique.IsUnique);

        IIndex? deliveryUnique = delivery.GetIndexes()
            .FirstOrDefault(i => i.GetDatabaseName() == "ux_deliveries_campaign_recipient");
        Assert.NotNull(deliveryUnique);
        Assert.True(deliveryUnique.IsUnique);

        IIndex? deliveryStatusIdx = delivery.GetIndexes()
            .FirstOrDefault(i => i.GetDatabaseName() == "ix_deliveries_campaign_status");
        Assert.NotNull(deliveryStatusIdx);

        IIndex? outboxPartialIdx = outbox.GetIndexes()
            .FirstOrDefault(i => i.GetDatabaseName() == "ix_outbox_unprocessed");
        Assert.NotNull(outboxPartialIdx);
        Assert.Equal("processed_at_utc IS NULL", outboxPartialIdx.GetFilter());

        IIndex? consumedDeliveryIdx = consumed.GetIndexes()
            .FirstOrDefault(i => i.GetDatabaseName() == "ix_consumed_messages_delivery_id");
        Assert.NotNull(consumedDeliveryIdx);
    }
}
