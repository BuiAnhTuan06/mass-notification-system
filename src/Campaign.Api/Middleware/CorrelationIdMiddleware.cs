using Shared.Contracts.Constants;

namespace MassNotification.CampaignApi.Middleware;

/// <summary>
/// Middleware đọc hoặc khởi tạo X-Correlation-Id, gắn vào response header và logging scope cho toàn bộ HTTP request.
/// </summary>
public sealed class CorrelationIdMiddleware(
    RequestDelegate next,
    ILogger<CorrelationIdMiddleware> logger)
{
    public const string CorrelationIdItemKey = "__CorrelationId";
    private const int MaxCorrelationIdLength = 64;

    public async Task InvokeAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        string correlationId = ResolveOrCreate(httpContext);
        httpContext.Items[CorrelationIdItemKey] = correlationId;
        httpContext.Response.Headers[MessagingConstants.CorrelationIdHeader] = correlationId;

        httpContext.Response.OnStarting(() =>
        {
            httpContext.Response.Headers[MessagingConstants.CorrelationIdHeader] = correlationId;
            return Task.CompletedTask;
        });

        using IDisposable? scope = logger.BeginScope(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["CorrelationId"] = correlationId
        });

        await next(httpContext);
    }

    public static string ResolveOrCreate(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (httpContext.Items.TryGetValue(CorrelationIdItemKey, out object? existing)
            && existing is string cached
            && !string.IsNullOrWhiteSpace(cached))
        {
            return cached;
        }

        string? raw = httpContext.Request.Headers[MessagingConstants.CorrelationIdHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return $"corr-{Guid.CreateVersion7():N}";
        }

        string trimmed = raw.Trim();
        return trimmed.Length > MaxCorrelationIdLength ? trimmed[..MaxCorrelationIdLength] : trimmed;
    }
}

/// <summary>
/// Tiện ích truy xuất CorrelationId hiện hành từ HttpContext.
/// </summary>
public static class HttpContextCorrelationExtensions
{
    public static string GetCorrelationId(this HttpContext httpContext)
        => CorrelationIdMiddleware.ResolveOrCreate(httpContext);
}
