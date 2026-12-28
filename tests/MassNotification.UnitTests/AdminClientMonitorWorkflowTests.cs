using System.Net;
using Admin.Client.Configuration;
using Admin.Client.Services;
using Admin.Client.UI;
using Admin.Client.Workflows;
using Microsoft.Extensions.Options;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Common;
using Shared.Contracts.Enums;

namespace MassNotification.UnitTests;

public class AdminClientMonitorWorkflowTests
{
    private sealed class FakeConsoleIo(params string[] inputs) : IConsoleIo
    {
        private readonly Queue<string> _inputs = new(inputs);
        public List<string> Lines { get; } = [];

        public void Write(string text)
        {
        }

        public void WriteLine(string text = "") => Lines.Add(text);

        public string? ReadLine() => _inputs.Count > 0 ? _inputs.Dequeue() : string.Empty;
    }

    private sealed class StubMonitorApiClient : ICampaignAdminApiClient
    {
        private int _detailCallCount;
        public Guid SampleCampaignId { get; } = Guid.CreateVersion7();

        public Task<ApiCallResult<string>> CheckHealthAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(ApiCallResult<string>.Success(HttpStatusCode.OK, "Healthy"));

        public Task<ApiCallResult<CreateCampaignResponse>> CreateCampaignAsync(
            CreateCampaignRequest request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<PagedResponse<CampaignSummaryResponse>>> GetCampaignsAsync(
            CampaignStatus? status = null, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
        {
            CampaignSummaryResponse item = new(
                SampleCampaignId,
                "Thông báo tuyển sinh",
                NotificationChannel.Email,
                "Thông báo",
                CampaignStatus.Running,
                10,
                3,
                6,
                1,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                null);

            return Task.FromResult(ApiCallResult<PagedResponse<CampaignSummaryResponse>>.Success(
                HttpStatusCode.OK,
                new PagedResponse<CampaignSummaryResponse>([item], 1, page, pageSize, 1)));
        }

        public Task<ApiCallResult<CampaignDetailResponse>> GetCampaignByIdAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
        {
            _detailCallCount++;
            CampaignDetailResponse detail = _detailCallCount switch
            {
                1 => new CampaignDetailResponse(
                    campaignId, "Chiến dịch Polling", NotificationChannel.Email, "Subject", "Body",
                    CampaignStatus.Running, 4, 2, 2, 0,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow),
                _ => new CampaignDetailResponse(
                    campaignId, "Chiến dịch Polling", NotificationChannel.Email, "Subject", "Body",
                    CampaignStatus.Completed, 4, 0, 3, 1,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            };

            return Task.FromResult(ApiCallResult<CampaignDetailResponse>.Success(HttpStatusCode.OK, detail));
        }

        public Task<ApiCallResult<StartCampaignResponse>> StartCampaignAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<PagedResponse<CampaignDeliveryItemResponse>>> GetDeliveriesAsync(
            Guid campaignId, DeliveryStatus? status = null, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
        {
            CampaignDeliveryItemResponse item = new(
                Guid.CreateVersion7(),
                Guid.CreateVersion7(),
                "sv03@ictu.edu.vn",
                "Lê Văn C",
                DeliveryStatus.Failed,
                1,
                0,
                "SMTP timeout",
                DateTimeOffset.UtcNow,
                null,
                "worker-2",
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);

            return Task.FromResult(ApiCallResult<PagedResponse<CampaignDeliveryItemResponse>>.Success(
                HttpStatusCode.OK,
                new PagedResponse<CampaignDeliveryItemResponse>([item], 1, page, pageSize, 1)));
        }

        public Task<ApiCallResult<RetryFailedDeliveriesResponse>> RetryFailedAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
            => Task.FromResult(ApiCallResult<RetryFailedDeliveriesResponse>.Success(
                HttpStatusCode.Accepted,
                new RetryFailedDeliveriesResponse(campaignId, "Running", 1, 0, 3, DateTimeOffset.UtcNow)));
    }

    [Fact]
    public async Task PollProgressAsync_ShouldPollUntilCompletedAndPrintProgressBar()
    {
        StubMonitorApiClient apiClient = new();
        FakeConsoleIo console = new(apiClient.SampleCampaignId.ToString());
        IOptions<ApiClientOptions> options = Options.Create(new ApiClientOptions { PollingIntervalMs = 10 });

        CampaignMonitorWorkflow workflow = new(apiClient, console, options);
        await workflow.PollProgressAsync();

        Assert.Contains(console.Lines, l => l.Contains("50.0%", StringComparison.Ordinal) && l.Contains("Pending=2", StringComparison.Ordinal));
        Assert.Contains(console.Lines, l => l.Contains("100.0%", StringComparison.Ordinal) && l.Contains("Sent=3, Failed=1", StringComparison.Ordinal));
        Assert.Contains(console.Lines, l => l.Contains("[HOÀN TẤT]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ListCampaignsAndViewDeliveries_ShouldDisplayFormattedTables()
    {
        StubMonitorApiClient apiClient = new();
        FakeConsoleIo console = new(
            "3",
            "1",
            apiClient.SampleCampaignId.ToString(),
            "4",
            "1");
        IOptions<ApiClientOptions> options = Options.Create(new ApiClientOptions());

        CampaignMonitorWorkflow workflow = new(apiClient, console, options);
        await workflow.ListCampaignsAsync();
        await workflow.ViewDeliveriesAsync();

        Assert.Contains(console.Lines, l => l.Contains("Thông báo tuyển sinh", StringComparison.Ordinal) && l.Contains("P:3 / S:6 / F:1", StringComparison.Ordinal));
        Assert.Contains(console.Lines, l => l.Contains("sv03@ictu.edu.vn", StringComparison.Ordinal) && l.Contains("SMTP timeout", StringComparison.Ordinal) && l.Contains("worker-2", StringComparison.Ordinal));
    }
}
