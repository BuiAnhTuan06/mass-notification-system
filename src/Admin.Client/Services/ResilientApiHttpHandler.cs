using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace Admin.Client.Services;

/// <summary>
/// DelegatingHandler áp dụng Polly retry cho lỗi mạng tạm thời, 408/429 và 5xx khi gọi Campaign.Api.
/// </summary>
public sealed class ResilientApiHttpHandler : DelegatingHandler
{
    private readonly ResiliencePipeline<HttpResponseMessage> _pipeline;

    public ResilientApiHttpHandler(
        ILogger<ResilientApiHttpHandler>? logger = null,
        TimeSpan? baseDelay = null,
        int maxRetryAttempts = 3)
    {
        _pipeline = CreateHttpRetryPipeline(logger, baseDelay, maxRetryAttempts);
    }

    public static ResiliencePipeline<HttpResponseMessage> CreateHttpRetryPipeline(
        ILogger? logger = null,
        TimeSpan? baseDelay = null,
        int maxRetryAttempts = 3)
    {
        TimeSpan delay = baseDelay ?? TimeSpan.FromMilliseconds(300);
        int retries = maxRetryAttempts > 0 ? maxRetryAttempts : 1;

        return new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = retries,
                Delay = delay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<TaskCanceledException>()
                    .HandleResult(ShouldRetryStatusCode),
                OnRetry = args =>
                {
                    int? statusCode = (int?)args.Outcome.Result?.StatusCode;
                    args.Outcome.Result?.Dispose();

                    string reason = args.Outcome.Exception?.Message
                        ?? $"HTTP {statusCode}";

                    logger?.LogWarning(
                        "Tạm gián đoạn khi gọi Campaign.Api ({Reason}); tự động thử lại lần {Attempt}/{MaxRetries} sau {DelayMs}ms.",
                        reason,
                        args.AttemptNumber + 1,
                        retries,
                        (int)args.RetryDelay.TotalMilliseconds);

                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        byte[]? contentBytes = request.Content is not null
            ? await request.Content.ReadAsByteArrayAsync(cancellationToken)
            : null;

        return await _pipeline.ExecuteAsync(
            async ct =>
            {
                using HttpRequestMessage attemptRequest = CloneRequest(request, contentBytes);
                return await base.SendAsync(attemptRequest, ct);
            },
            cancellationToken);
    }

    private static bool ShouldRetryStatusCode(HttpResponseMessage response)
    {
        int code = (int)response.StatusCode;
        return response.StatusCode == HttpStatusCode.RequestTimeout
            || response.StatusCode == HttpStatusCode.TooManyRequests
            || code >= 500;
    }

    private static HttpRequestMessage CloneRequest(HttpRequestMessage source, byte[]? contentBytes)
    {
        HttpRequestMessage clone = new(source.Method, source.RequestUri)
        {
            Version = source.Version,
            VersionPolicy = source.VersionPolicy
        };

        foreach (KeyValuePair<string, IEnumerable<string>> header in source.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (contentBytes is not null && source.Content is not null)
        {
            ByteArrayContent cloneContent = new(contentBytes);
            foreach (KeyValuePair<string, IEnumerable<string>> header in source.Content.Headers)
            {
                cloneContent.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            clone.Content = cloneContent;
        }

        foreach (KeyValuePair<string, object?> option in source.Options)
        {
            clone.Options.TryAdd(option.Key, option.Value);
        }

        return clone;
    }
}
