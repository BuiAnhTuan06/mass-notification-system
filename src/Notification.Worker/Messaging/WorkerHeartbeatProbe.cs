namespace Notification.Worker.Messaging;

/// <summary>
/// Ghi và xóa tệp heartbeat giúp Docker healthcheck đánh giá trạng thái sống/kết nối của Worker.
/// </summary>
public static class WorkerHeartbeatProbe
{
    public static void Touch(string? heartbeatFilePath, DateTimeOffset? utcNow = null, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(heartbeatFilePath))
        {
            return;
        }

        string normalizedPath = heartbeatFilePath.Trim();

        try
        {
            string? directory = Path.GetDirectoryName(normalizedPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            DateTimeOffset timestamp = utcNow ?? DateTimeOffset.UtcNow;
            File.WriteAllText(normalizedPath, timestamp.ToString("O"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogDebug(ex, "Không thể cập nhật tệp heartbeat '{HeartbeatFilePath}'.", normalizedPath);
        }
    }

    public static void Clear(string? heartbeatFilePath, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(heartbeatFilePath))
        {
            return;
        }

        string normalizedPath = heartbeatFilePath.Trim();

        try
        {
            if (File.Exists(normalizedPath))
            {
                File.Delete(normalizedPath);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogDebug(ex, "Không thể xóa tệp heartbeat '{HeartbeatFilePath}'.", normalizedPath);
        }
    }
}
