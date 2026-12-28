using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Admin.Client.Configuration;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Common;
using Shared.Contracts.Constants;
using Shared.Contracts.Enums;

namespace Admin.Client.Services;

/// <summary>
/// Cài đặt typed HttpClient gọi Campaign.Api, tự gắn X-Api-Key và X-Correlation-Id.
/// </summary>
public sealed class CampaignAdminApiClient(
    HttpClient httpClient,
    IOptions<ApiClientOptions> optionsAccessor) : ICampaignAdminApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiClientOptions _options = optionsAccessor.Value;

    public async Task<ApiCallResult<string>> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, "/health/live");
        return await SendTextAsync(request, cancellationToken);
    }

    public Task<ApiCallResult<CreateCampaignResponse>> CreateCampaignAsync(
        CreateCampaignRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        HttpRequestMessage httpRequest = CreateRequest(HttpMethod.Post, "/campaigns");
        httpRequest.Content = JsonContent.Create(request, options: JsonOptions);
        return SendJsonAsync<CreateCampaignResponse>(httpRequest, cancellationToken);
    }

    public Task<ApiCallResult<PagedResponse<CampaignSummaryResponse>>> GetCampaignsAsync(
        CampaignStatus? status = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        string url = $"/campaigns?page={page}&pageSize={pageSize}";
        if (status.HasValue)
        {
            url += $"&status={status.Value}";
        }

        HttpRequestMessage request = CreateRequest(HttpMethod.Get, url);
        return SendJsonAsync<PagedResponse<CampaignSummaryResponse>>(request, cancellationToken);
    }

    public Task<ApiCallResult<CampaignDetailResponse>> GetCampaignByIdAsync(
        Guid campaignId,
        CancellationToken cancellationToken = default)
    {
        HttpRequestMessage request = CreateRequest(HttpMethod.Get, $"/campaigns/{campaignId}");
        return SendJsonAsync<CampaignDetailResponse>(request, cancellationToken);
    }

    public Task<ApiCallResult<StartCampaignResponse>> StartCampaignAsync(
        Guid campaignId,
        CancellationToken cancellationToken = default)
    {
        HttpRequestMessage request = CreateRequest(HttpMethod.Post, $"/campaigns/{campaignId}/start");
        return SendJsonAsync<StartCampaignResponse>(request, cancellationToken);
    }

    public Task<ApiCallResult<PagedResponse<CampaignDeliveryItemResponse>>> GetDeliveriesAsync(
        Guid campaignId,
        DeliveryStatus? status = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        string url = $"/campaigns/{campaignId}/deliveries?page={page}&pageSize={pageSize}";
        if (status.HasValue)
        {
            url += $"&status={status.Value}";
        }

        HttpRequestMessage request = CreateRequest(HttpMethod.Get, url);
        return SendJsonAsync<PagedResponse<CampaignDeliveryItemResponse>>(request, cancellationToken);
    }

    public Task<ApiCallResult<RetryFailedDeliveriesResponse>> RetryFailedAsync(
        Guid campaignId,
        CancellationToken cancellationToken = default)
    {
        HttpRequestMessage request = CreateRequest(HttpMethod.Post, $"/campaigns/{campaignId}/retry-failed");
        return SendJsonAsync<RetryFailedDeliveriesResponse>(request, cancellationToken);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativeUrl)
    {
        HttpRequestMessage request = new(method, relativeUrl);
        request.Headers.TryAddWithoutValidation(
            MessagingConstants.CorrelationIdHeader,
            $"cli-{Guid.CreateVersion7():N}");

        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            request.Headers.TryAddWithoutValidation(
                MessagingConstants.ApiKeyHeader,
                _options.ApiKey.Trim());
        }

        return request;
    }

    private async Task<ApiCallResult<string>> SendTextAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return ApiCallResult<string>.Success(response.StatusCode, string.IsNullOrWhiteSpace(body) ? "Healthy" : body.Trim());
            }

            return ApiCallResult<string>.Failure(response.StatusCode, ExtractErrorMessage(response.StatusCode, body));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ApiCallResult<string>.Failure(HttpStatusCode.ServiceUnavailable, $"Không thể kết nối tới API: {ex.Message}");
        }
    }

    private async Task<ApiCallResult<T>> SendJsonAsync<T>(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using (request)
        {
            try
            {
                using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    T? data = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
                    if (data is null)
                    {
                        return ApiCallResult<T>.Failure(response.StatusCode, "API trả về dữ liệu rỗng.");
                    }

                    return ApiCallResult<T>.Success(response.StatusCode, data);
                }

                string rawError = await response.Content.ReadAsStringAsync(cancellationToken);
                return ApiCallResult<T>.Failure(response.StatusCode, ExtractErrorMessage(response.StatusCode, rawError));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ApiCallResult<T>.Failure(HttpStatusCode.ServiceUnavailable, $"Không thể kết nối tới API: {ex.Message}");
            }
        }
    }

    private static string ExtractErrorMessage(HttpStatusCode statusCode, string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return $"HTTP {(int)statusCode} ({statusCode})";
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawBody);
            JsonElement root = doc.RootElement;

            List<string> parts = [];

            if (root.TryGetProperty("title", out JsonElement titleProp) && titleProp.ValueKind == JsonValueKind.String)
            {
                parts.Add(titleProp.GetString()!);
            }

            if (root.TryGetProperty("detail", out JsonElement detailProp) && detailProp.ValueKind == JsonValueKind.String)
            {
                parts.Add(detailProp.GetString()!);
            }

            if (root.TryGetProperty("errors", out JsonElement errorsProp) && errorsProp.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty field in errorsProp.EnumerateObject())
                {
                    if (field.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in field.Value.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String)
                            {
                                parts.Add($"{field.Name}: {item.GetString()}");
                            }
                        }
                    }
                }
            }

            if (parts.Count > 0)
            {
                return string.Join(" | ", parts);
            }
        }
        catch (JsonException)
        {
            // Fallback về nội dung text thô nếu phản hồi không phải JSON ProblemDetails.
        }

        return $"HTTP {(int)statusCode}: {rawBody.Trim()}";
    }
}
