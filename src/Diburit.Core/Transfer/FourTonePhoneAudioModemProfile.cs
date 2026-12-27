namespace Diburit.Core.Transfer;

/// <summary>
/// Experimental 4-FSK profile for voice-band testing, inspired by the public
/// STREAMER V3 parameter family but implemented independently.
/// </summary>
public static class FourTonePhoneAudioModemProfile
{
    public const int SampleRateHz = 8_000;
    public const int SymbolRate = 50;
    public const int SamplesPerSymbol = SampleRateHz / SymbolRate;

    public const int Tone0Hz = 1_000;
    public const int Tone1Hz = 1_400;
    public const int Tone2Hz = 1_800;
    public const int Tone3Hz = 2_200;

    public const double DefaultAmplitude = 0.60;
    public const int PreambleSymbolCount = 32;
    public const uint SyncWord = 0xD391C5A7;
    public const ushort TrailerWord = 0x2E71;
    public const int SearchStrideSamples = 8;
    public const int MinimumPreambleMatches = 27;
    public const double MinimumToneEnergy = 10_000_000;
    public const int DefaultMaximumSearchSeconds = 2;
    public const int DefaultTrailingSilenceMilliseconds = 100;
}
