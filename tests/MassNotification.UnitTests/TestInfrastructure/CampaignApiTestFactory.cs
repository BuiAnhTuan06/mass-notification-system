using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MassNotification.UnitTests.TestInfrastructure;

/// <summary>
/// Factory khởi tạo Campaign.Api với EF Core InMemoryDatabase riêng và RecordingNotificationPublisher cho từng bài test.
/// </summary>
internal sealed class CampaignApiTestFactory(int? batchSize = null) : WebApplicationFactory<Program>
{
    private readonly string _databaseName = $"campaigns-test-{Guid.NewGuid():N}";

    public RecordingNotificationPublisher Publisher { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", string.Empty);
        builder.UseSetting("Database:AutoMigrate", "false");

        if (batchSize.HasValue)
        {
            builder.UseSetting("CampaignProcessing:BatchSize", batchSize.Value.ToString());
        }

        builder.ConfigureServices(services =>
        {
            services.AddDbContext<NotificationDbContext>(options =>
                options.UseInMemoryDatabase(_databaseName));

            services.RemoveAll<INotificationPublisher>();
            services.AddSingleton<INotificationPublisher>(Publisher);
        });
    }
}
