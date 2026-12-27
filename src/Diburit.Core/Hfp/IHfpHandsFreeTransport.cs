namespace Diburit.Core.Hfp;

/// <summary>
/// Boundary for the Bluetooth Hands-Free Unit role.
/// An implementation must expose the PC to the phone as an HFP HF device,
/// provide the RFCOMM control channel, and coordinate the SCO/eSCO audio path.
/// No Windows implementation is included until this role is proven on hardware.
/// </summary>
public interface IHfpHandsFreeTransport : IAsyncDisposable
{
    bool IsAvailable { get; }

    Task StartAsync(CancellationToken cancellationToken);

    Task SendAtCommandAsync(string command, CancellationToken cancellationToken);

    IAsyncEnumerable<string> ReadAtLinesAsync(CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);
}