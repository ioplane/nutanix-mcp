using System.Globalization;

namespace NutanixMcp.Core.Retrieval;

/// <summary>
/// Parses and resolves Nutanix KB identifiers across numeric (<c>9373</c>) and prefixed (<c>KB-9373</c>) forms.
/// </summary>
public static class KbIdentifierParser
{
    public static bool TryParse(string? raw, out int kbNumber)
    {
        kbNumber = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        if (span.StartsWith("KB-", StringComparison.OrdinalIgnoreCase))
        {
            span = span[3..];
        }
        else if (span.StartsWith("KB", StringComparison.OrdinalIgnoreCase))
        {
            span = span[2..];
        }

        return int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out kbNumber) && kbNumber > 0;
    }

    public static int? Resolve(int? storedKbNumber, string? documentId)
    {
        if (storedKbNumber is > 0)
        {
            return storedKbNumber;
        }

        if (!string.IsNullOrWhiteSpace(documentId)
            && documentId.Trim().StartsWith("KB-", StringComparison.OrdinalIgnoreCase)
            && TryParse(documentId, out int parsed))
        {
            return parsed;
        }

        return null;
    }
}
