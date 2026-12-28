using Shared.Contracts.Campaigns;
using Shared.Contracts.Common;
using Shared.Contracts.Enums;

namespace Admin.Client.Services;

/// <summary>
/// Typed HTTP Client làm việc với các endpoint quản trị chiến dịch của Campaign.Api.
/// </summary>
public interface ICampaignAdminApiClient
{
    Task<ApiCallResult<string>> CheckHealthAsync(CancellationToken cancellationToken = default);

    Task<ApiCallResult<CreateCampaignResponse>> CreateCampaignAsync(
        CreateCampaignRequest request,
        CancellationToken cancellationToken = default);

    Task<ApiCallResult<PagedResponse<CampaignSummaryResponse>>> GetCampaignsAsync(
        CampaignStatus? status = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default);

    Task<ApiCallResult<CampaignDetailResponse>> GetCampaignByIdAsync(
        Guid campaignId,
        CancellationToken cancellationToken = default);

    Task<ApiCallResult<StartCampaignResponse>> StartCampaignAsync(
        Guid campaignId,
        CancellationToken cancellationToken = default);

    Task<ApiCallResult<PagedResponse<CampaignDeliveryItemResponse>>> GetDeliveriesAsync(
        Guid campaignId,
        DeliveryStatus? status = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default);

    Task<ApiCallResult<RetryFailedDeliveriesResponse>> RetryFailedAsync(
        Guid campaignId,
        CancellationToken cancellationToken = default);
}
