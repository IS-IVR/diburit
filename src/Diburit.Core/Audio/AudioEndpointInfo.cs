namespace Diburit.Core.Audio;

public enum AudioEndpointDirection
{
    Capture,
    Render
}

public sealed record AudioEndpointInfo(
    string Id,
    string Name,
    AudioEndpointDirection Direction,
    string State);