using System.Net;
using System.Text;
using Admin.Client.Configuration;
using Admin.Client.Services;
using Admin.Client.UI;
using Admin.Client.Workflows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Constants;
using Shared.Contracts.Enums;

namespace MassNotification.UnitTests;

public class AdminClientApiTests
{
    private sealed class CapturingHttpMessageHandler(
        Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(responder(request));
        }
    }

    private sealed class FakeConsoleIo(params string[] inputs) : IConsoleIo
    {
        private readonly Queue<string> _inputs = new(inputs);
        public List<string> Lines { get; } = [];

        public void Write(string text)
        {
        }

        public void WriteLine(string text = "") => Lines.Add(text);

        public string? ReadLine() => _inputs.Count > 0 ? _inputs.Dequeue() : "0";
    }

    [Fact]
    public void ApiClientOptions_ShouldBindBaseUrlFromEnvironmentConfiguration()
    {
        Dictionary<string, string?> values = new(StringComparer.Ordinal)
        {
            ["ApiClient:BaseUrl"] = "http://campaign-api:8080",
            ["ApiClient:ApiKey"] = "key-from-env",
            ["ApiClient:PollingIntervalMs"] = "2000",
            ["ApiClient:RequestTimeoutSeconds"] = "45"
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        ApiClientOptions options = new();
        configuration.GetSection(ApiClientOptions.SectionName).Bind(options);

        Assert.Equal("http://campaign-api:8080", options.BaseUrl);
        Assert.Equal("key-from-env", options.ApiKey);
        Assert.Equal(2000, options.PollingIntervalMs);
        Assert.Equal(45, options.RequestTimeoutSeconds);
    }

    [Fact]
    public async Task CampaignAdminApiClient_ShouldAttachHeadersAndExtractProblemDetailsErrors()
    {
        using CapturingHttpMessageHandler handler = new(request =>
        {
            if (request.RequestUri?.AbsolutePath == "/health/live")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("Healthy", Encoding.UTF8, "text/plain")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"title":"One or more validation errors occurred.","errors":{"subject":["Tiêu đề là bắt buộc."]}}""",
                    Encoding.UTF8,
                    "application/problem+json")
            };
        });

        using HttpClient httpClient = new(handler)
        {
            BaseAddress = new Uri("http://campaign-api:8080")
        };

        IOptions<ApiClientOptions> options = Options.Create(new ApiClientOptions
        {
            BaseUrl = "http://campaign-api:8080",
            ApiKey = "secret-admin-key"
        });

        CampaignAdminApiClient client = new(httpClient, options);

        ApiCallResult<string> health = await client.CheckHealthAsync();
        Assert.True(health.IsSuccess);
        Assert.Equal("Healthy", health.Data);

        CreateCampaignRequest badRequest = new(
            "Test",
            NotificationChannel.Email,
            null,
            "Body",
            [new CreateRecipientInput("sv01@ictu.edu.vn")]);

        ApiCallResult<CreateCampaignResponse> createResult = await client.CreateCampaignAsync(badRequest);
        Assert.False(createResult.IsSuccess);
        Assert.Equal(HttpStatusCode.BadRequest, createResult.StatusCode);
        Assert.Contains("subject: Tiêu đề là bắt buộc.", createResult.ErrorMessage);

        Assert.All(handler.Requests, req =>
        {
            Assert.Equal("secret-admin-key", req.Headers.GetValues(MessagingConstants.ApiKeyHeader).Single());
            Assert.False(string.IsNullOrWhiteSpace(req.Headers.GetValues(MessagingConstants.CorrelationIdHeader).Single()));
        });
    }

    [Fact]
    public async Task AdminConsoleApp_ShouldCheckHealthAndExitCleanlyOnZero()
    {
        using CapturingHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("Healthy", Encoding.UTF8, "text/plain")
        });

        using HttpClient httpClient = new(handler)
        {
            BaseAddress = new Uri("http://localhost:5080")
        };

        IOptions<ApiClientOptions> options = Options.Create(new ApiClientOptions
        {
            BaseUrl = "http://localhost:5080"
        });

        CampaignAdminApiClient apiClient = new(httpClient, options);
        FakeConsoleIo console = new("0");
        CreateCampaignWorkflow createWorkflow = new(apiClient, console);
        CampaignMonitorWorkflow monitorWorkflow = new(apiClient, console, options);
        AdminConsoleApp app = new(apiClient, createWorkflow, monitorWorkflow, console, options);

        await app.RunAsync();

        Assert.Contains(console.Lines, l => l.Contains("http://localhost:5080", StringComparison.Ordinal));
        Assert.Contains(console.Lines, l => l.Contains("Kết nối Campaign.Api thành công", StringComparison.Ordinal));
        Assert.Contains(console.Lines, l => l.Contains("Đã thoát Admin Console Client", StringComparison.Ordinal));
    }
}
