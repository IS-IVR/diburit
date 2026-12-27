using System.Globalization;

namespace Diburit.Core.Hfp;

/// <summary>
/// Parses individual CR/LF-delimited lines received from an HFP Audio Gateway.
/// Framing and RFCOMM transport are deliberately kept outside this parser.
/// </summary>
public static class HfpAtParser
{
    public static HfpAtMessage ParseLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        var value = line.Trim('\\r', '\\n', ' ', '\\t');
        if (value.Length == 0)
        {
            return new HfpAtMessage(HfpAtMessageKind.Unknown, value);
        }

        if (value.Equals("OK", StringComparison.OrdinalIgnoreCase))
            return new HfpAtMessage(HfpAtMessageKind.Ok, value);

        if (value.Equals("ERROR", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("+CME ERROR:", StringComparison.OrdinalIgnoreCase))
            return new HfpAtMessage(HfpAtMessageKind.Error, value);

        if (value.Equals("RING", StringComparison.OrdinalIgnoreCase))
            return new HfpAtMessage(HfpAtMessageKind.Ring, value);

        if (value.StartsWith("+CIEV:", StringComparison.OrdinalIgnoreCase))
        {
            var payload = value[(value.IndexOf(':') + 1)..].Trim();
            var parts = payload.Split(',', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 &&
                int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var indicatorValue))
            {
                return new HfpAtMessage(HfpAtMessageKind.IndicatorUpdate, value, index, indicatorValue);
            }

            return new HfpAtMessage(HfpAtMessageKind.Unknown, value);
        }

        if (value.StartsWith("+CIND:", StringComparison.OrdinalIgnoreCase))
            return new HfpAtMessage(HfpAtMessageKind.IndicatorDefinition, value, Argument: value[(value.IndexOf(':') + 1)..].Trim());

        if (value.StartsWith("+CLIP:", StringComparison.OrdinalIgnoreCase))
            return new HfpAtMessage(HfpAtMessageKind.CallerId, value, Argument: ExtractFirstQuotedValue(value));

        if (value.StartsWith("+BCS:", StringComparison.OrdinalIgnoreCase))
            return new HfpAtMessage(HfpAtMessageKind.CodecSelection, value, Argument: value[(value.IndexOf(':') + 1)..].Trim());

        if (value.StartsWith("+BRSF:", StringComparison.OrdinalIgnoreCase))
            return new HfpAtMessage(HfpAtMessageKind.ServiceLevelResult, value, Argument: value[(value.IndexOf(':') + 1)..].Trim());

        return new HfpAtMessage(HfpAtMessageKind.Unknown, value);
    }

    private static string? ExtractFirstQuotedValue(string value)
    {
        var firstQuote = value.IndexOf('"');
        if (firstQuote < 0)
            return null;

        var secondQuote = value.IndexOf('"', firstQuote + 1);
        return secondQuote > firstQuote
            ? value[(firstQuote + 1)..secondQuote]
            : null;
    }
}