using System.Text;
using Shared.Contracts.Campaigns;

namespace Admin.Client.Csv;

/// <summary>
/// Kết quả đọc danh sách người nhận từ tệp CSV.
/// </summary>
public sealed record RecipientCsvParseResult(
    IReadOnlyList<CreateRecipientInput> Recipients,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Phân tích tệp CSV chứa địa chỉ và tên hiển thị người nhận (hỗ trợ có/không có header, dấu ngoặc kép, UTF-8).
/// </summary>
public static class RecipientCsvParser
{
    private static readonly HashSet<string> AddressHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "address",
        "email",
        "phone",
        "recipient",
        "to"
    };

    private static readonly HashSet<string> DisplayNameHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "displayname",
        "display_name",
        "name",
        "fullname",
        "ten"
    };

    public static async Task<RecipientCsvParseResult> ParseFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Đường dẫn tệp CSV không được để trống.", nameof(filePath));
        }

        string normalizedPath = filePath.Trim().Trim('"');
        if (!File.Exists(normalizedPath))
        {
            throw new FileNotFoundException($"Không tìm thấy tệp CSV tại '{normalizedPath}'.", normalizedPath);
        }

        using StreamReader reader = new(normalizedPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await ParseAsync(reader, cancellationToken);
    }

    public static async Task<RecipientCsvParseResult> ParseAsync(
        TextReader reader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);

        List<CreateRecipientInput> recipients = [];
        List<string> warnings = [];

        bool headerEvaluated = false;
        int addressColumn = 0;
        int nameColumn = 1;
        int lineNumber = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                break;
            }

            lineNumber++;
            string trimmedLine = line.Trim();
            if (trimmedLine.Length == 0 || trimmedLine.StartsWith('#'))
            {
                continue;
            }

            List<string> fields = SplitCsvLine(line);
            if (fields.Count == 0)
            {
                continue;
            }

            if (!headerEvaluated)
            {
                headerEvaluated = true;
                if (TryDetectHeader(fields, out int detectedAddressCol, out int detectedNameCol))
                {
                    addressColumn = detectedAddressCol;
                    nameColumn = detectedNameCol;
                    continue;
                }
            }

            string address = addressColumn < fields.Count ? fields[addressColumn].Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(address))
            {
                warnings.Add($"Dòng {lineNumber}: thiếu địa chỉ người nhận, đã bỏ qua.");
                continue;
            }

            string? displayName = nameColumn >= 0 && nameColumn < fields.Count
                ? fields[nameColumn].Trim()
                : null;

            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = null;
            }

            recipients.Add(new CreateRecipientInput(address, displayName));
        }

        return new RecipientCsvParseResult(recipients, warnings);
    }

    private static bool TryDetectHeader(
        IReadOnlyList<string> fields,
        out int addressColumn,
        out int nameColumn)
    {
        addressColumn = -1;
        nameColumn = -1;

        for (int i = 0; i < fields.Count; i++)
        {
            string col = fields[i].Trim();
            if (addressColumn < 0 && AddressHeaderNames.Contains(col))
            {
                addressColumn = i;
            }
            else if (nameColumn < 0 && DisplayNameHeaderNames.Contains(col))
            {
                nameColumn = i;
            }
        }

        if (addressColumn >= 0)
        {
            return true;
        }

        addressColumn = 0;
        nameColumn = 1;
        return false;
    }

    private static List<string> SplitCsvLine(string line)
    {
        List<string> result = [];
        StringBuilder current = new();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];

            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                continue;
            }

            if (ch == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        result.Add(current.ToString());
        return result;
    }
}
