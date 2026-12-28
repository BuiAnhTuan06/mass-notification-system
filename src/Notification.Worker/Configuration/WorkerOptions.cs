namespace Notification.Worker.Configuration;

/// <summary>
/// Cấu hình hành vi xử lý job và giả lập gửi thông báo của Notification.Worker.
/// </summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";
    private const ushort DefaultPrefetchCount = 10;
    private const ushort MaxPrefetchCount = 250;

    public string WorkerId { get; set; } = string.Empty;

    public int PrefetchCount { get; set; } = DefaultPrefetchCount;

    public double SimulatedFailureRate { get; set; } = 0.15;

    public int MinSimulatedDelayMs { get; set; } = 50;

    public int MaxSimulatedDelayMs { get; set; } = 250;

    public int MaxAutoRetries { get; set; } = 3;

    public string HeartbeatFilePath { get; set; } = string.Empty;

    public string ResolveWorkerId()
    {
        string trimmed = (WorkerId ?? string.Empty).Trim();
        return trimmed.Length > 0
            ? trimmed
            : $"{Environment.MachineName}-{Environment.ProcessId}";
    }

    public ushort GetEffectivePrefetchCount()
    {
        if (PrefetchCount <= 0)
        {
            return DefaultPrefetchCount;
        }

        return PrefetchCount > MaxPrefetchCount
            ? MaxPrefetchCount
            : (ushort)PrefetchCount;
    }
}
