using System.Text.Json;

namespace Diburit.App.Services;

public sealed record HfpBridgeMessage(string EventName, JsonElement Data);
