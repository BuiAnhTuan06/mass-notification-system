using System.Net;
using System.Net.Http.Json;
using System.Text;
using Admin.Client.Services;
using MassNotification.CampaignApi.Extensions;
using MassNotification.CampaignApi.Messaging;
using Notification.Worker.Messaging;
using Polly;

namespace MassNotification.UnitTests;

public class ResiliencePoliciesTests
{
    private sealed class SequenceHttpHandler(Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public List<string?> CapturedBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            string? body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            CapturedBodies.Add(body);

            return await responder(CallCount, request, cancellationToken);
        }
    }

    [Fact]
    public async Task CreateMigrationRetryPipeline_ShouldRecoverAfterTransientFailures()
    {
        ResiliencePipeline pipeline = DatabaseExtensions.CreateMigrationRetryPipeline(
            baseDelay: TimeSpan.FromMilliseconds(5),
            maxRetryAttempts: 3);

        int attempts = 0;
        await pipeline.ExecuteAsync(ct =>
        {
            attempts++;
            if (attempts < 3)
            {
                throw new TimeoutException("PostgreSQL is still booting.");
            }

            return ValueTask.CompletedTask;
        });

        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task CreateBrokerRetryPipeline_ShouldRecoverAfterTransientBrokerExceptions()
    {
        ResiliencePipeline pipeline = RabbitMqNotificationPublisher.CreateBrokerRetryPipeline(
            baseDelay: TimeSpan.FromMilliseconds(5),
            maxRetryAttempts: 3);

        int attempts = 0;
        await pipeline.ExecuteAsync(ct =>
        {
            attempts++;
            if (attempts == 1)
            {
                throw new InvalidOperationException("Simulated AMQP channel closed.");
            }

            return ValueTask.CompletedTask;
        });

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task ResilientApiHttpHandler_ShouldRetryTransient503AndHttpRequestExceptionIncludingPostBody()
    {
        using SequenceHttpHandler inner = new((attempt, _, _) => attempt switch
        {
            1 => Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused")),
            2 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("Service temporarily unavailable", Encoding.UTF8, "text/plain")
            }),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent("""{"status":"Running"}""", Encoding.UTF8, "application/json")
            })
        });

        using ResilientApiHttpHandler handler = new(
            baseDelay: TimeSpan.FromMilliseconds(5),
            maxRetryAttempts: 3)
        {
            InnerHandler = inner
        };

        using HttpClient client = new(handler)
        {
            BaseAddress = new Uri("http://localhost:5080")
        };

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/campaigns",
            new { Name = "PollyRetryCampaign" });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(3, inner.CallCount);
        Assert.All(inner.CapturedBodies, body => Assert.Contains("PollyRetryCampaign", body, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task ResilientApiHttpHandler_ShouldNotRetryNonTransientClientErrors(HttpStatusCode statusCode)
    {
        using SequenceHttpHandler inner = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)));

        using ResilientApiHttpHandler handler = new(
            baseDelay: TimeSpan.FromMilliseconds(5),
            maxRetryAttempts: 3)
        {
            InnerHandler = inner
        };

        using HttpClient client = new(handler)
        {
            BaseAddress = new Uri("http://localhost:5080")
        };

        HttpResponseMessage response = await client.GetAsync("/campaigns/123");

        Assert.Equal(statusCode, response.StatusCode);
        Assert.Equal(1, inner.CallCount);
    }

    [Fact]
    public void WorkerHeartbeatProbe_ShouldCreateUpdateAndDeleteHeartbeatFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"worker-hb-{Guid.NewGuid():N}");
        string heartbeatPath = Path.Combine(tempDir, "worker-healthy");

        try
        {
            DateTimeOffset firstBeat = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
            WorkerHeartbeatProbe.Touch(heartbeatPath, firstBeat);

            Assert.True(File.Exists(heartbeatPath));
            Assert.Equal(firstBeat.ToString("O"), File.ReadAllText(heartbeatPath));

            WorkerHeartbeatProbe.Clear(heartbeatPath);
            Assert.False(File.Exists(heartbeatPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
