namespace Notification.Worker.Sending;

/// <summary>
/// Nguồn sinh số ngẫu nhiên phục vụ mô phỏng độ trễ và tỉ lệ lỗi gửi.
/// </summary>
public interface ISimulationRandom
{
    double NextDouble();

    int NextInt(int minInclusive, int maxExclusive);
}

public sealed class SystemSimulationRandom : ISimulationRandom
{
    public double NextDouble() => Random.Shared.NextDouble();

    public int NextInt(int minInclusive, int maxExclusive) => Random.Shared.Next(minInclusive, maxExclusive);
}
