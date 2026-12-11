using System.Text.Json.Serialization;
using MassNotification.CampaignApi.Campaigns;
using MassNotification.CampaignApi.Endpoints;
using MassNotification.CampaignApi.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddDatabase(builder.Configuration);
builder.Services.AddRabbitMqMessaging(builder.Configuration);
builder.Services.AddScoped<CampaignStateCoordinator>();
builder.Services.AddScoped<CampaignJobGenerator>();
builder.Services.AddHealthChecks();

var app = builder.Build();

await app.ApplyDatabaseMigrationsAsync();

app.MapGet("/", () => Results.Ok(new
{
    service = "Campaign.Api",
    status = "Running",
    timestampUtc = DateTimeOffset.UtcNow
}));

app.MapHealthChecks("/health/live");
app.MapCampaignEndpoints();

await app.RunAsync();

public partial class Program
{
}
