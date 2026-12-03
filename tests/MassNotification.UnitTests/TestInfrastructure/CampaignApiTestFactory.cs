using MassNotification.CampaignApi.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MassNotification.UnitTests.TestInfrastructure;

/// <summary>
/// Factory khởi tạo Campaign.Api với EF Core InMemoryDatabase riêng cho từng bài test.
/// </summary>
internal sealed class CampaignApiTestFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = $"campaigns-test-{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", string.Empty);
        builder.UseSetting("Database:AutoMigrate", "false");

        builder.ConfigureServices(services =>
        {
            services.AddDbContext<NotificationDbContext>(options =>
                options.UseInMemoryDatabase(_databaseName));
        });
    }
}
