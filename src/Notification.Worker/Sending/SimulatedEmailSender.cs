using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Shared.Contracts.Enums;

namespace Notification.Worker.Sending;

/// <summary>
/// Bộ giả lập gửi thông báo qua kênh Email.
/// </summary>
public sealed class SimulatedEmailSender(
    IOptions<WorkerOptions> optionsAccessor,
    ISimulationRandom simulationRandom,
    ILogger<SimulatedEmailSender> logger)
    : SimulatedSenderBase(optionsAccessor, simulationRandom, logger)
{
    public override NotificationChannel Channel => NotificationChannel.Email;

    protected override string ChannelDisplayName => "Email";

    protected override string SimulatedFailureMessage => "SMTP simulated failure (421 Service temporarily unavailable)";
}
