namespace Diburit.Core.Transfer;

/// <summary>
/// Published experimental Titanium modem parameters. These constants are not a
/// complete wire-format specification and must not be treated as proof of
/// encoder/decoder compatibility.
/// </summary>
public static class TitaniumProfile
{
    public const int SampleRateHz = 8_000;
    public const int BaudRate = 40;
    public const int MarkFrequencyHz = 900;
    public const int SpaceFrequencyHz = 1_700;
    public const int ReedSolomonEccSymbols = 20;
    public const int InterleaveStep = 40;
    public const double SyncChirpDurationSeconds = 0.8;
    public const byte MagicByte = (byte)'B';

    public const string SpecificationStatus =
        "Published parameters only; complete frame format and golden test vectors are not yet available.";
}