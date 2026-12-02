using System.Net.Mail;
using System.Text.RegularExpressions;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Campaigns;

/// <summary>
/// Kiểm tra tính hợp lệ và chuẩn hóa dữ liệu đầu vào khi tạo chiến dịch.
/// </summary>
public static partial class CreateCampaignValidator
{
    public const int MaxNameLength = 200;
    public const int MaxSubjectLength = 250;
    public const int MaxBodyLength = 10_000;
    public const int MaxRecipientsCount = 50_000;
    public const int MaxAddressLength = 320;
    public const int MaxDisplayNameLength = 150;

    [GeneratedRegex(@"^\+?[0-9]{8,15}$")]
    private static partial Regex PhoneRegex();

    public sealed record NormalizedRecipient(
        string Address,
        string NormalizedAddress,
        string? DisplayName
    );

    public sealed record ValidatedCampaignData(
        string Name,
        NotificationChannel Channel,
        string? Subject,
        string Body,
        IReadOnlyList<NormalizedRecipient> Recipients,
        int DuplicateRecipientsRemoved
    );

    public sealed record ValidationResult(
        bool IsValid,
        ValidatedCampaignData? Data,
        Dictionary<string, string[]> Errors
    );

    public static ValidationResult ValidateAndNormalize(CreateCampaignRequest? request)
    {
        Dictionary<string, List<string>> errorBuilder = new(StringComparer.Ordinal);

        if (request is null)
        {
            AddError(errorBuilder, "request", "Dữ liệu yêu cầu không được để trống.");
            return Fail(errorBuilder);
        }

        string name = (request.Name ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            AddError(errorBuilder, "name", "Tên chiến dịch không được để trống.");
        }
        else if (name.Length > MaxNameLength)
        {
            AddError(errorBuilder, "name", $"Tên chiến dịch không được vượt quá {MaxNameLength} ký tự.");
        }

        bool channelValid = Enum.IsDefined(request.Channel);
        if (!channelValid)
        {
            AddError(errorBuilder, "channel", "Kênh gửi không hợp lệ (chỉ hỗ trợ Email hoặc Sms).");
        }

        string? subject = string.IsNullOrWhiteSpace(request.Subject)
            ? null
            : request.Subject.Trim();

        if (channelValid && request.Channel == NotificationChannel.Email && subject is null)
        {
            AddError(errorBuilder, "subject", "Tiêu đề thông báo là bắt buộc đối với kênh Email.");
        }
        else if (subject is not null && subject.Length > MaxSubjectLength)
        {
            AddError(errorBuilder, "subject", $"Tiêu đề thông báo không được vượt quá {MaxSubjectLength} ký tự.");
        }

        string body = (request.Body ?? string.Empty).Trim();
        if (body.Length == 0)
        {
            AddError(errorBuilder, "body", "Nội dung thông báo không được để trống.");
        }
        else if (body.Length > MaxBodyLength)
        {
            AddError(errorBuilder, "body", $"Nội dung thông báo không được vượt quá {MaxBodyLength} ký tự.");
        }

        List<NormalizedRecipient> normalizedRecipients = [];
        int duplicateCount = 0;

        if (request.Recipients is null || request.Recipients.Count == 0)
        {
            AddError(errorBuilder, "recipients", "Danh sách người nhận phải có ít nhất 1 phần tử.");
        }
        else if (request.Recipients.Count > MaxRecipientsCount)
        {
            AddError(errorBuilder, "recipients", $"Danh sách người nhận không được vượt quá {MaxRecipientsCount} phần tử.");
        }
        else if (channelValid)
        {
            HashSet<string> seenAddresses = new(StringComparer.Ordinal);

            for (int i = 0; i < request.Recipients.Count; i++)
            {
                CreateRecipientInput? item = request.Recipients[i];
                string fieldKey = $"recipients[{i}].address";

                if (item is null || string.IsNullOrWhiteSpace(item.Address))
                {
                    AddError(errorBuilder, fieldKey, "Địa chỉ người nhận không được để trống.");
                    continue;
                }

                string rawAddress = item.Address.Trim();
                if (rawAddress.Length > MaxAddressLength)
                {
                    AddError(errorBuilder, fieldKey, $"Địa chỉ người nhận không được vượt quá {MaxAddressLength} ký tự.");
                    continue;
                }

                if (!TryNormalizeAddress(request.Channel, rawAddress, out string normalizedAddress, out string? addressError))
                {
                    AddError(errorBuilder, fieldKey, addressError!);
                    continue;
                }

                string? displayName = string.IsNullOrWhiteSpace(item.DisplayName)
                    ? null
                    : item.DisplayName.Trim();

                if (displayName is not null && displayName.Length > MaxDisplayNameLength)
                {
                    AddError(errorBuilder, $"recipients[{i}].displayName", $"Tên hiển thị không được vượt quá {MaxDisplayNameLength} ký tự.");
                    continue;
                }

                if (!seenAddresses.Add(normalizedAddress))
                {
                    duplicateCount++;
                    continue;
                }

                normalizedRecipients.Add(new NormalizedRecipient(rawAddress, normalizedAddress, displayName));
            }
        }

        if (errorBuilder.Count > 0)
        {
            return Fail(errorBuilder);
        }

        ValidatedCampaignData data = new(
            name,
            request.Channel,
            subject,
            body,
            normalizedRecipients,
            duplicateCount
        );

        return new ValidationResult(true, data, new Dictionary<string, string[]>(StringComparer.Ordinal));
    }

    private static bool TryNormalizeAddress(
        NotificationChannel channel,
        string rawAddress,
        out string normalizedAddress,
        out string? error)
    {
        if (channel == NotificationChannel.Email)
        {
            if (IsValidEmail(rawAddress))
            {
                normalizedAddress = rawAddress.ToLowerInvariant();
                error = null;
                return true;
            }

            normalizedAddress = string.Empty;
            error = $"Địa chỉ email không hợp lệ: '{rawAddress}'.";
            return false;
        }

        string cleanedPhone = rawAddress.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal);

        if (PhoneRegex().IsMatch(cleanedPhone))
        {
            normalizedAddress = cleanedPhone;
            error = null;
            return true;
        }

        normalizedAddress = string.Empty;
        error = $"Số điện thoại SMS không hợp lệ: '{rawAddress}'.";
        return false;
    }

    private static bool IsValidEmail(string email)
    {
        if (email.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        if (!MailAddress.TryCreate(email, out MailAddress? parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int atIndex = email.LastIndexOf('@');
        if (atIndex <= 0 || atIndex >= email.Length - 1)
        {
            return false;
        }

        string domain = email[(atIndex + 1)..];
        int dotIndex = domain.IndexOf('.', StringComparison.Ordinal);
        return dotIndex > 0 && !domain.StartsWith('.') && !domain.EndsWith('.');
    }

    private static void AddError(Dictionary<string, List<string>> errors, string key, string message)
    {
        if (!errors.TryGetValue(key, out List<string>? list))
        {
            list = [];
            errors[key] = list;
        }

        list.Add(message);
    }

    private static ValidationResult Fail(Dictionary<string, List<string>> errorBuilder)
    {
        Dictionary<string, string[]> errors = errorBuilder.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value.ToArray(),
            StringComparer.Ordinal);

        return new ValidationResult(false, null, errors);
    }
}
