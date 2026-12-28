using System.Net;

namespace Admin.Client.Services;

/// <summary>
/// Kết quả chuẩn hóa cho các lời gọi HTTP tới Campaign.Api.
/// </summary>
public sealed record ApiCallResult<T>(
    bool IsSuccess,
    HttpStatusCode StatusCode,
    T? Data,
    string? ErrorMessage)
{
    public static ApiCallResult<T> Success(HttpStatusCode statusCode, T data)
        => new(true, statusCode, data, null);

    public static ApiCallResult<T> Failure(HttpStatusCode statusCode, string errorMessage)
        => new(false, statusCode, default, errorMessage);
}
