using System.Net;
using System.Text;
using System.Text.Json;
using Admin.Client.Csv;
using Admin.Client.Services;
using Admin.Client.UI;
using Admin.Client.Workflows;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Common;
using Shared.Contracts.Enums;

namespace MassNotification.UnitTests;

public class AdminClientCreateCampaignTests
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

    private sealed class RecordingAdminApiClient : ICampaignAdminApiClient
    {
        public CreateCampaignRequest? LastCreatedRequest { get; private set; }
        public Guid? LastStartedCampaignId { get; private set; }
        public Guid CreatedId { get; } = Guid.CreateVersion7();

        public Task<ApiCallResult<string>> CheckHealthAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(ApiCallResult<string>.Success(HttpStatusCode.OK, "Healthy"));

        public Task<ApiCallResult<CreateCampaignResponse>> CreateCampaignAsync(
            CreateCampaignRequest request,
            CancellationToken cancellationToken = default)
        {
            LastCreatedRequest = request;
            CreateCampaignResponse response = new(
                CreatedId,
                request.Name,
                request.Channel,
                request.Subject,
                request.Body,
                CampaignStatus.Draft,
                request.Recipients.Count,
                0,
                DateTimeOffset.UtcNow);
            return Task.FromResult(ApiCallResult<CreateCampaignResponse>.Success(HttpStatusCode.Created, response));
        }

        public Task<ApiCallResult<PagedResponse<CampaignSummaryResponse>>> GetCampaignsAsync(
            CampaignStatus? status = null, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<CampaignDetailResponse>> GetCampaignByIdAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<StartCampaignResponse>> StartCampaignAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
        {
            LastStartedCampaignId = campaignId;
            return Task.FromResult(ApiCallResult<StartCampaignResponse>.Success(
                HttpStatusCode.Accepted,
                new StartCampaignResponse(campaignId, CampaignStatus.Running, LastCreatedRequest?.Recipients.Count ?? 0, DateTimeOffset.UtcNow)));
        }

        public Task<ApiCallResult<PagedResponse<CampaignDeliveryItemResponse>>> GetDeliveriesAsync(
            Guid campaignId, DeliveryStatus? status = null, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ApiCallResult<RetryFailedDeliveriesResponse>> RetryFailedAsync(
            Guid campaignId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    [Fact]
    public async Task RecipientCsvParser_ShouldParseHeaderQuotedFieldsAndWarnings()
    {
        const string csv = """
            # Danh sách người nhận thử nghiệm
            email,name
            "sv01@ictu.edu.vn","Nguyễn, Văn A"

            " ",Tên bị thiếu địa chỉ
            sv02@ictu.edu.vn,Trần Thị B
            """;

        using StringReader reader = new(csv);
        RecipientCsvParseResult result = await RecipientCsvParser.ParseAsync(reader);

        Assert.Equal(2, result.Recipients.Count);
        Assert.Equal("sv01@ictu.edu.vn", result.Recipients[0].Address);
        Assert.Equal("Nguyễn, Văn A", result.Recipients[0].DisplayName);
        Assert.Equal("sv02@ictu.edu.vn", result.Recipients[1].Address);
        Assert.Equal("Trần Thị B", result.Recipients[1].DisplayName);

        Assert.Single(result.Warnings);
    }

    [Fact]
    public async Task RecipientCsvParser_WithoutHeader_ShouldParseTwoColumns()
    {
        const string csv = """
            +84912345678,Sinh viên 1
            +84987654321
            """;

        using StringReader reader = new(csv);
        RecipientCsvParseResult result = await RecipientCsvParser.ParseAsync(reader);

        Assert.Equal(2, result.Recipients.Count);
        Assert.Equal("+84912345678", result.Recipients[0].Address);
        Assert.Equal("Sinh viên 1", result.Recipients[0].DisplayName);
        Assert.Equal("+84987654321", result.Recipients[1].Address);
        Assert.Null(result.Recipients[1].DisplayName);
    }

    [Fact]
    public async Task CreateCampaignWorkflow_ManualInputAndStartImmediately_CallsCreateAndStart()
    {
        RecordingAdminApiClient apiClient = new();
        FakeConsoleIo console = new(
            "Chiến dịch nhập tay",
            "1",
            "Tiêu đề Email",
            "Nội dung thông báo",
            "1",
            "sv01@ictu.edu.vn, Sinh viên 1",
            "sv02@ictu.edu.vn",
            "",
            "y");

        CreateCampaignWorkflow workflow = new(apiClient, console);
        await workflow.ExecuteAsync();

        Assert.NotNull(apiClient.LastCreatedRequest);
        Assert.Equal("Chiến dịch nhập tay", apiClient.LastCreatedRequest.Name);
        Assert.Equal(NotificationChannel.Email, apiClient.LastCreatedRequest.Channel);
        Assert.Equal(2, apiClient.LastCreatedRequest.Recipients.Count);
        Assert.Equal(apiClient.CreatedId, apiClient.LastStartedCampaignId);
    }

    [Fact]
    public async Task CreateCampaignWorkflow_CsvImport_LoadsRecipientsFromFileAndCreatesCampaign()
    {
        string tempCsvPath = Path.Combine(Path.GetTempPath(), $"recipients-test-{Guid.NewGuid():N}.csv");
        try
        {
            await File.WriteAllTextAsync(
                tempCsvPath,
                "address,displayName\nsv01@ictu.edu.vn,Nguyễn A\nsv02@ictu.edu.vn,Trần B\n",
                Encoding.UTF8);

            RecordingAdminApiClient apiClient = new();
            FakeConsoleIo console = new(
                "Chiến dịch CSV",
                "1",
                "Lịch thi HK1",
                "Chi tiết trong cổng đào tạo.",
                "2",
                tempCsvPath,
                "n");

            CreateCampaignWorkflow workflow = new(apiClient, console);
            await workflow.ExecuteAsync();

            Assert.NotNull(apiClient.LastCreatedRequest);
            Assert.Equal(2, apiClient.LastCreatedRequest.Recipients.Count);
            Assert.Null(apiClient.LastStartedCampaignId);
        }
        finally
        {
            if (File.Exists(tempCsvPath))
            {
                File.Delete(tempCsvPath);
            }
        }
    }
}
