namespace Diburit.Bluetooth.Windows;

public sealed record HfpHandsFreeProbeResult(
    bool ProviderImplemented,
    string Status,
    string RequiredNextStep);

/// <summary>
/// Reports the current implementation boundary honestly. Enumerating Windows
/// audio devices is not equivalent to advertising the PC as an HFP HF device.
/// A real provider must own the HF role, RFCOMM service-level connection and
/// SCO/eSCO audio path.
/// </summary>
public sealed class WindowsHfpHandsFreeProbe
{
    public HfpHandsFreeProbeResult GetStatus() =>
        new(
            ProviderImplemented: false,
            Status: "רכיב HFP Hands-Free למחשב עדיין אינו ממומש.",
            RequiredNextStep: "נדרש מימוש ובדיקת חומרה של תפקיד HF מול טלפון המשמש כ־Audio Gateway.");
}