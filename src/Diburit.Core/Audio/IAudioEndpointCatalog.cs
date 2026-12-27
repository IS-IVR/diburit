namespace Diburit.Core.Audio;

public interface IAudioEndpointCatalog
{
    IReadOnlyList<AudioEndpointInfo> EnumerateActiveEndpoints();
}