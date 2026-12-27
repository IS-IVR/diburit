namespace Diburit.Core.Hfp;

public enum HfpSessionState
{
    Disconnected,
    Discovering,
    Connecting,
    ServiceLevelNegotiation,
    Connected,
    AudioConnecting,
    AudioConnected,
    Disconnecting,
    Faulted
}

public sealed record HfpSessionStatus(
    HfpSessionState State,
    string Description,
    DateTimeOffset ChangedAt);