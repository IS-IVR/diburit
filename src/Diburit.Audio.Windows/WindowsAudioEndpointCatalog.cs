using Diburit.Core.Audio;
using NAudio.CoreAudioApi;

namespace Diburit.Audio.Windows;

/// <summary>
/// Lists active Windows audio endpoints. This is an endpoint inventory only:
/// it does not create an HFP Hands-Free Bluetooth role or open a call's SCO link.
/// </summary>
public sealed class WindowsAudioEndpointCatalog : IAudioEndpointCatalog
{
    public IReadOnlyList<AudioEndpointInfo> EnumerateActiveEndpoints()
    {
        using var enumerator = new MMDeviceEnumerator();
        var results = new List<AudioEndpointInfo>();

        AddEndpoints(enumerator, DataFlow.Capture, AudioEndpointDirection.Capture, results);
        AddEndpoints(enumerator, DataFlow.Render, AudioEndpointDirection.Render, results);

        return results
            .OrderBy(endpoint => endpoint.Direction)
            .ThenBy(endpoint => endpoint.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static void AddEndpoints(
        MMDeviceEnumerator enumerator,
        DataFlow dataFlow,
        AudioEndpointDirection direction,
        ICollection<AudioEndpointInfo> results)
    {
        var devices = enumerator.EnumerateAudioEndPoints(dataFlow, DeviceState.Active);

        foreach (var device in devices)
        {
            results.Add(new AudioEndpointInfo(
                device.ID,
                device.FriendlyName,
                direction,
                device.State.ToString()));
        }
    }
}