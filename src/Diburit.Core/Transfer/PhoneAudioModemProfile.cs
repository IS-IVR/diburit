namespace Diburit.Core.Transfer;

/// <summary>
/// Initial narrow-band binary FSK profile for experiments over voice-band audio.
/// These are project-specific settings, not a claim of Titanium wire compatibility.
/// </summary>
public static class PhoneAudioModemProfile
{
    public const int SampleRateHz = 8_000;
    public const int SymbolRate = 40;
    public const int SamplesPerSymbol = SampleRateHz / SymbolRate;
    public const int MarkFrequencyHz = 900;
    public const int SpaceFrequencyHz = 1_700;
    public const double DefaultAmplitude = 0.60;

    public const int PreambleBitCount = 32;
    public const uint SyncWord = 0xD391C5A7;
    public const ushort TrailerWord = 0x2E71;
    public const int LengthFieldBits = 16;
    public const int ComplementFieldBits = 16;
    public const int TrailerBits = 16;

    public const int SearchStrideSamples = 8;
    public const int MinimumPreambleMatches = 29;
    public const double MinimumToneEnergy = 10_000_000;

    public const int DefaultMaximumSearchSeconds = 2;
    public const int DefaultTrailingSilenceMilliseconds = 100;
}
