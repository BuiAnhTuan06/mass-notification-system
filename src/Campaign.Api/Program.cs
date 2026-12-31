using System.Text.Json.Serialization;
using MassNotification.CampaignApi.Campaigns;
using MassNotification.CampaignApi.Endpoints;
using MassNotification.CampaignApi.Extensions;
using MassNotification.CampaignApi.Middleware;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddDatabase(builder.Configuration);
builder.Services.AddRabbitMqMessaging(builder.Configuration);
builder.Services.AddScoped<CampaignStateCoordinator>();
builder.Services.AddScoped<CampaignJobGenerator>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();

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
