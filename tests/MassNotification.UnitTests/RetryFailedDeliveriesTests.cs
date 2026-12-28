using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Client.Configuration;
using Admin.Client.Services;
using Admin.Client.UI;
using Admin.Client.Workflows;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using MassNotification.UnitTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Common;
using Shared.Contracts.Constants;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.UnitTests;

public class RetryFailedDeliveriesTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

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

    private sealed class StubRetryApiClient(ApiCallResult<RetryFailedDeliveriesResponse> retryResult) : ICampaignAdminApiClient
    {
        public Guid? RetriedCampaignId { get; private set; }

        public Task<ApiCallResult<string>> CheckHealthAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(ApiCallResult<string>.Success(HttpStatusCode.OK, "Healthy"));

        public Task<ApiCallResult<CreateCampaignResponse>> CreateCampaignAsync(
            CreateCampaignRequest request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<PagedResponse<CampaignSummaryResponse>>> GetCampaignsAsync(
            CampaignStatus? status = null, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<CampaignDetailResponse>> GetCampaignByIdAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<StartCampaignResponse>> StartCampaignAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<PagedResponse<CampaignDeliveryItemResponse>>> GetDeliveriesAsync(
            Guid campaignId, DeliveryStatus? status = null, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<RetryFailedDeliveriesResponse>> RetryFailedAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
        {
            RetriedCampaignId = campaignId;
            return Task.FromResult(retryResult);
        }
    }

    [Fact]
    public async Task RetryFailed_CompletedCampaign_RetriesEligibleFailuresAndSkipsMaxRetries()
    {
        await using CampaignApiTestFactory factory = new(batchSize: 10);
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest createRequest = new(
            Name: "Kiểm thử chạy lại thông báo lỗi",
            Channel: NotificationChannel.Email,
            Subject: "Thông báo quan trọng",
            Body: "Nội dung kiểm thử retry failed.",
            Recipients:
            [
                new CreateRecipientInput("sent@ictu.edu.vn", "Đã gửi"),
                new CreateRecipientInput("retry-ok@ictu.edu.vn", "Sẽ chạy lại"),
                new CreateRecipientInput("max-retry@ictu.edu.vn", "Chạm giới hạn")
            ]
        );

        HttpResponseMessage createResponse = await client.PostAsJsonAsync("/campaigns", createRequest, JsonOptions);
        createResponse.EnsureSuccessStatusCode();
        CreateCampaignResponse? created = await createResponse.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(created);

        HttpResponseMessage startResponse = await client.PostAsync($"/campaigns/{created.Id}/start", null);
        Assert.Equal(HttpStatusCode.Accepted, startResponse.StatusCode);

        await factory.Publisher.WaitForCountAsync(3);

        await using (AsyncServiceScope setupScope = factory.Services.CreateAsyncScope())
        {
            NotificationDbContext db = setupScope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            Campaign campaign = await db.Campaigns.SingleAsync(c => c.Id == created.Id);
            campaign.Status = CampaignStatus.Completed;
            campaign.CompletedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);

            List<Delivery> deliveries = await db.Deliveries
                .Include(d => d.Recipient)
                .Where(d => d.CampaignId == created.Id)
                .ToListAsync();

            foreach (Delivery delivery in deliveries)
            {
                if (delivery.Recipient.Address == "sent@ictu.edu.vn")
                {
                    delivery.Status = DeliveryStatus.Sent;
                    delivery.AttemptCount = 1;
                    delivery.SentAtUtc = DateTimeOffset.UtcNow;
                }
                else if (delivery.Recipient.Address == "retry-ok@ictu.edu.vn")
                {
                    delivery.Status = DeliveryStatus.Failed;
                    delivery.AttemptCount = 3;
                    delivery.ManualRetryCount = 0;
                    delivery.LastError = "SMTP 421 temporary failure";
                }
                else
                {
                    delivery.Status = DeliveryStatus.Failed;
                    delivery.AttemptCount = 6;
                    delivery.ManualRetryCount = 3;
                    delivery.LastError = "Permanent mailbox unavailable";
                }
            }

            await db.SaveChangesAsync();
        }

        using HttpRequestMessage retryRequest = new(HttpMethod.Post, $"/campaigns/{created.Id}/retry-failed");
        retryRequest.Headers.Add(MessagingConstants.CorrelationIdHeader, "corr-manual-retry-01");

        HttpResponseMessage retryResponse = await client.SendAsync(retryRequest);
        Assert.Equal(HttpStatusCode.Accepted, retryResponse.StatusCode);

        RetryFailedDeliveriesResponse? retryPayload =
            await retryResponse.Content.ReadFromJsonAsync<RetryFailedDeliveriesResponse>(JsonOptions);
        Assert.NotNull(retryPayload);
        Assert.Equal(created.Id, retryPayload.CampaignId);
        Assert.Equal("Running", retryPayload.Status);
        Assert.Equal(1, retryPayload.RetriedCount);
        Assert.Equal(1, retryPayload.SkippedMaxRetriesCount);
        Assert.Equal(3, retryPayload.MaxManualRetries);

        await factory.Publisher.WaitForCountAsync(4);

        await using (AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope())
        {
            NotificationDbContext db = verifyScope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            Campaign campaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == created.Id);
            Assert.Equal(CampaignStatus.Running, campaign.Status);
            Assert.Null(campaign.CompletedAtUtc);

            Delivery retriedDelivery = await db.Deliveries
                .AsNoTracking()
                .Include(d => d.Recipient)
                .SingleAsync(d => d.CampaignId == created.Id && d.Recipient.Address == "retry-ok@ictu.edu.vn");

            Assert.Equal(DeliveryStatus.Pending, retriedDelivery.Status);
            Assert.Equal(1, retriedDelivery.ManualRetryCount);
            Assert.Null(retriedDelivery.LastError);

            Delivery skippedDelivery = await db.Deliveries
                .AsNoTracking()
                .Include(d => d.Recipient)
                .SingleAsync(d => d.CampaignId == created.Id && d.Recipient.Address == "max-retry@ictu.edu.vn");

            Assert.Equal(DeliveryStatus.Failed, skippedDelivery.Status);
            Assert.Equal(3, skippedDelivery.ManualRetryCount);
        }

        NotificationJobMessage retriedMessage = factory.Publisher.PublishedMessages.Last();
        Assert.Equal("retry-ok@ictu.edu.vn", retriedMessage.RecipientAddress);
        Assert.Equal(0, retriedMessage.RetryAttempt);
        Assert.Equal(1, retriedMessage.ManualRetryGeneration);
        Assert.Equal("corr-manual-retry-01", retriedMessage.CorrelationId);
    }

    [Fact]
    public async Task RetryFailed_DraftCampaign_ReturnsConflict409()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest createRequest = new(
            Name: "Chiến dịch nháp",
            Channel: NotificationChannel.Sms,
            Subject: null,
            Body: "Tin nhắn thử",
            Recipients: [new CreateRecipientInput("+84912345678", "Test")]
        );

        HttpResponseMessage createResponse = await client.PostAsJsonAsync("/campaigns", createRequest, JsonOptions);
        createResponse.EnsureSuccessStatusCode();
        CreateCampaignResponse? created = await createResponse.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(created);

        HttpResponseMessage retryResponse = await client.PostAsync($"/campaigns/{created.Id}/retry-failed", null);
        Assert.Equal(HttpStatusCode.Conflict, retryResponse.StatusCode);
    }

    [Fact]
    public async Task RetryFailed_WhenNoEligibleFailuresRemain_ReturnsOkWithZeroCount()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest createRequest = new(
            Name: "Chiến dịch không có lỗi",
            Channel: NotificationChannel.Sms,
            Subject: null,
            Body: "Tin nhắn hoàn tất",
            Recipients: [new CreateRecipientInput("+84912345678", "Test")]
        );

        HttpResponseMessage createResponse = await client.PostAsJsonAsync("/campaigns", createRequest, JsonOptions);
        createResponse.EnsureSuccessStatusCode();
        CreateCampaignResponse? created = await createResponse.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(created);

        await client.PostAsync($"/campaigns/{created.Id}/start", null);

        await using (AsyncServiceScope setupScope = factory.Services.CreateAsyncScope())
        {
            NotificationDbContext db = setupScope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            Campaign campaign = await db.Campaigns.SingleAsync(c => c.Id == created.Id);
            campaign.Status = CampaignStatus.Completed;
            campaign.CompletedAtUtc = DateTimeOffset.UtcNow;

            Delivery delivery = await db.Deliveries.SingleAsync(d => d.CampaignId == created.Id);
            delivery.Status = DeliveryStatus.Sent;
            await db.SaveChangesAsync();
        }

        HttpResponseMessage retryResponse = await client.PostAsync($"/campaigns/{created.Id}/retry-failed", null);
        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);

        RetryFailedDeliveriesResponse? payload =
            await retryResponse.Content.ReadFromJsonAsync<RetryFailedDeliveriesResponse>(JsonOptions);
        Assert.NotNull(payload);
        Assert.Equal(0, payload.RetriedCount);
        Assert.Equal("Completed", payload.Status);
    }

    [Fact]
    public async Task RetryFailed_NonExistentCampaign_ReturnsNotFound404()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage retryResponse = await client.PostAsync($"/campaigns/{Guid.CreateVersion7()}/retry-failed", null);
        Assert.Equal(HttpStatusCode.NotFound, retryResponse.StatusCode);
    }

    [Fact]
    public async Task AdminConsoleOption6_ShouldInvokeRetryFailedWorkflow()
    {
        Guid campaignId = Guid.CreateVersion7();
        StubRetryApiClient apiClient = new(ApiCallResult<RetryFailedDeliveriesResponse>.Success(
            HttpStatusCode.Accepted,
            new RetryFailedDeliveriesResponse(campaignId, "Running", 2, 1, 3, DateTimeOffset.UtcNow)));

        FakeConsoleIo console = new("6", campaignId.ToString(), "0");
        IOptions<ApiClientOptions> options = Options.Create(new ApiClientOptions { BaseUrl = "http://localhost:5080" });
        CreateCampaignWorkflow createWorkflow = new(apiClient, console);
        CampaignMonitorWorkflow monitorWorkflow = new(apiClient, console, options);
        AdminConsoleApp app = new(apiClient, createWorkflow, monitorWorkflow, console, options);

        await app.RunAsync();

        Assert.Equal(campaignId, apiClient.RetriedCampaignId);
        Assert.Contains(console.Lines, l => l.Contains("đưa 2 job trở lại hàng đợi", StringComparison.Ordinal)
            && l.Contains("giới hạn 3 lần=1", StringComparison.Ordinal));
    }
}
