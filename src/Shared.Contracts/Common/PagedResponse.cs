namespace Shared.Contracts.Common;

/// <summary>
/// Khuôn mẫu dữ liệu trả về có phân trang.
/// </summary>
public sealed record PagedResponse<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages
);
