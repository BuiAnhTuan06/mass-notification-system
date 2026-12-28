using System.Text;
using Admin.Client.Configuration;
using Admin.Client.Services;
using Admin.Client.UI;
using Admin.Client.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<ApiClientOptions>(
    builder.Configuration.GetSection(ApiClientOptions.SectionName));

builder.Services.AddTransient<ResilientApiHttpHandler>();

builder.Services.AddHttpClient<ICampaignAdminApiClient, CampaignAdminApiClient>((sp, client) =>
{
    ApiClientOptions options = sp.GetRequiredService<IOptions<ApiClientOptions>>().Value;
    string baseUrl = string.IsNullOrWhiteSpace(options.BaseUrl)
        ? "http://localhost:5080"
        : options.BaseUrl.Trim();

    client.BaseAddress = new Uri(baseUrl, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds > 0 ? options.RequestTimeoutSeconds : 30);
})
.AddHttpMessageHandler<ResilientApiHttpHandler>();

builder.Services.AddSingleton<IConsoleIo, SystemConsoleIo>();
builder.Services.AddScoped<CreateCampaignWorkflow>();
builder.Services.AddScoped<CampaignMonitorWorkflow>();
builder.Services.AddSingleton<AdminConsoleApp>();

using IHost host = builder.Build();

AdminConsoleApp app = host.Services.GetRequiredService<AdminConsoleApp>();
await app.RunAsync();
