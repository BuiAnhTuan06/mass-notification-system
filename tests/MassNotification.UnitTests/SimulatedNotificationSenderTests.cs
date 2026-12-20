using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Notification.Worker.Sending;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.UnitTests;

public class SimulatedNotificationSenderTests
{
    private sealed class FixedSimulationRandom(double nextDoubleValue, int nextIntValue = 0) : ISimulationRandom
    {
        public double NextDouble() => nextDoubleValue;

        public int NextInt(int minInclusive, int maxExclusive) => nextIntValue;
    }

    private static NotificationJobMessage CreateJob(NotificationChannel channel)
    {
        return new NotificationJobMessage(
            MessageId: Guid.CreateVersion7(),
            DeliveryId: Guid.CreateVersion7(),
            CampaignId: Guid.CreateVersion7(),
            RecipientId: Guid.CreateVersion7(),
            Channel: channel,
            RecipientAddress: channel == NotificationChannel.Email ? "sv01@ictu.edu.vn" : "+84912345678",
            RecipientName: "Nguyễn Văn A",
            Subject: channel == NotificationChannel.Email ? "Thông báo" : null,
            Body: "Nội dung kiểm thử gửi giả lập.",
            RetryAttempt: 0,
            ManualRetryGeneration: 0,
            CorrelationId: "corr-sim-01",
            EnqueuedAtUtc: DateTimeOffset.UtcNow);
    }

    [Fact]
    public void NotificationSenderResolver_ShouldResolveCorrectSenderByChannel()
    {
        IOptions<WorkerOptions> options = Options.Create(new WorkerOptions());
        ISimulationRandom random = new FixedSimulationRandom(0.9);

        INotificationSender[] senders =
        [
            new SimulatedEmailSender(options, random, NullLogger<SimulatedEmailSender>.Instance),
            new SimulatedSmsSender(options, random, NullLogger<SimulatedSmsSender>.Instance)
        ];

        NotificationSenderResolver resolver = new(senders);

        Assert.IsType<SimulatedEmailSender>(resolver.Resolve(NotificationChannel.Email));
        Assert.IsType<SimulatedSmsSender>(resolver.Resolve(NotificationChannel.Sms));
    }

    [Fact]
    public async Task SimulatedSenders_WhenFailureRateIsZero_ShouldReturnSuccess()
    {
        IOptions<WorkerOptions> options = Options.Create(new WorkerOptions
        {
            SimulatedFailureRate = 0.0,
            MinSimulatedDelayMs = 0,
            MaxSimulatedDelayMs = 0
        });
        ISimulationRandom random = new FixedSimulationRandom(0.0);

        SimulatedEmailSender emailSender = new(options, random, NullLogger<SimulatedEmailSender>.Instance);
        SimulatedSmsSender smsSender = new(options, random, NullLogger<SimulatedSmsSender>.Instance);

        NotificationSendResult emailResult = await emailSender.SendAsync(CreateJob(NotificationChannel.Email));
        NotificationSendResult smsResult = await smsSender.SendAsync(CreateJob(NotificationChannel.Sms));

        Assert.True(emailResult.IsSuccess);
        Assert.Null(emailResult.ErrorMessage);
        Assert.True(smsResult.IsSuccess);
        Assert.Null(smsResult.ErrorMessage);
    }

    [Fact]
    public async Task SimulatedSenders_WhenRandomBelowFailureRate_ShouldReturnChannelSpecificFailure()
    {
        IOptions<WorkerOptions> options = Options.Create(new WorkerOptions
        {
            SimulatedFailureRate = 0.25,
            MinSimulatedDelayMs = 0,
            MaxSimulatedDelayMs = 0
        });
        ISimulationRandom failingRandom = new FixedSimulationRandom(0.10);

        SimulatedEmailSender emailSender = new(options, failingRandom, NullLogger<SimulatedEmailSender>.Instance);
        SimulatedSmsSender smsSender = new(options, failingRandom, NullLogger<SimulatedSmsSender>.Instance);

        NotificationSendResult emailResult = await emailSender.SendAsync(CreateJob(NotificationChannel.Email));
        NotificationSendResult smsResult = await smsSender.SendAsync(CreateJob(NotificationChannel.Sms));

        Assert.False(emailResult.IsSuccess);
        Assert.Contains("SMTP", emailResult.ErrorMessage);

        Assert.False(smsResult.IsSuccess);
        Assert.Contains("SMS", smsResult.ErrorMessage);
    }
}
