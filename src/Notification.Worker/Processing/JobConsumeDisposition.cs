namespace Notification.Worker.Processing;

/// <summary>
/// Kết quả điều phối AMQP sau khi Worker xử lý xong một bản tin job.
/// </summary>
public enum JobConsumeDisposition
{
    Ack = 0,
    DeadLetter = 1,
    Requeue = 2,
    Retry = 3
}
