using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Shared.Contracts.Enums;

namespace Notification.Worker.Sending;

/// <summary>
/// Bộ giả lập gửi thông báo qua kênh SMS.
/// </summary>
public sealed class SimulatedSmsSender(
    IOptions<WorkerOptions> optionsAccessor,
    ISimulationRandom simulationRandom,
    ILogger<SimulatedSmsSender> logger)
    : SimulatedSenderBase(optionsAccessor, simulationRandom, logger)
{
    public override NotificationChannel Channel => NotificationChannel.Sms;

    protected override string ChannelDisplayName => "SMS";

    protected override string SimulatedFailureMessage => "SMS gateway simulated failure (504 Gateway timeout)";
}
