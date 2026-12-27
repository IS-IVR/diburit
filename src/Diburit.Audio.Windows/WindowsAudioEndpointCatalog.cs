using Diburit.Core.Audio;
using NAudio.CoreAudioApi;

namespace Diburit.Audio.Windows;

/// <summary>
/// Lists active Windows audio endpoints and reports the current communications defaults.
/// This is an endpoint inventory only: it does not create an HFP Hands-Free role or open a call's SCO link.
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

    public AudioEndpointInfo GetDefaultCommunicationsCaptureEndpoint() =>
        GetDefaultEndpoint(DataFlow.Capture, AudioEndpointDirection.Capture);

    public AudioEndpointInfo GetDefaultCommunicationsRenderEndpoint() =>
        GetDefaultEndpoint(DataFlow.Render, AudioEndpointDirection.Render);

    private static AudioEndpointInfo GetDefaultEndpoint(DataFlow flow, AudioEndpointDirection direction)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(flow, Role.Communications);
        return new AudioEndpointInfo(device.ID, device.FriendlyName, direction, device.State.ToString());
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
