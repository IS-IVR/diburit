namespace Diburit.Core.Hfp;

/// <summary>
/// Builds the HFP Hands-Free commands used by the initial service-level
/// connection and basic call control. The transport adds no extra framing.
/// </summary>
public static class HfpAtCommands
{
    public static string ReportSupportedFeatures(uint featureMask) =>
        $"AT+BRSF={featureMask}\r";

    public static string QueryIndicators() => "AT+CIND=?\r";

    public static string ReadIndicators() => "AT+CIND?\r";

    public static string EnableIndicatorReporting() => "AT+CMER=3,0,0,1\r";

    public static string EnableCallerIdNotifications() => "AT+CLIP=1\r";

    public static string AnswerCall() => "ATA\r";

    public static string HangUp() => "AT+CHUP\r";

    public static string Dial(string number)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(number);

        if (number.Length > 40 ||
            number.Any(character => !char.IsAsciiDigit(character) && character is not '+' and not '*' and not '#'))
        {
            throw new ArgumentException("The dial string may contain only digits, +, * and #.", nameof(number));
        }

        if (!number.Any(char.IsAsciiDigit))
            throw new ArgumentException("The dial string must contain at least one digit.", nameof(number));

        return $"ATD{number};\r";
    }
}