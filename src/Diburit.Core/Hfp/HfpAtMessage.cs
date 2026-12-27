namespace Diburit.Core.Hfp;

public enum HfpAtMessageKind
{
    Ok,
    Error,
    Ring,
    ServiceLevelResult,
    IndicatorUpdate,
    IndicatorDefinition,
    IndicatorValues,
    CallerId,
    CodecSelection,
    Unknown
}

public sealed record HfpAtMessage(
    HfpAtMessageKind Kind,
    string Raw,
    int? IndicatorIndex = null,
    int? IndicatorValue = null,
    string? Argument = null);