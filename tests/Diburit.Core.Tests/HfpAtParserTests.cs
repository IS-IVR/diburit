using Diburit.Core.Hfp;

namespace Diburit.Core.Tests;

public sealed class HfpAtParserTests
{
    [Fact]
    public void ParsesOkResponse()
    {
        var result = HfpAtParser.ParseLine("\\r\\nOK\\r\\n");

        Assert.Equal(HfpAtMessageKind.Ok, result.Kind);
    }

    [Fact]
    public void ParsesIndicatorUpdate()
    {
        var result = HfpAtParser.ParseLine("+CIEV: 2,1");

        Assert.Equal(HfpAtMessageKind.IndicatorUpdate, result.Kind);
        Assert.Equal(2, result.IndicatorIndex);
        Assert.Equal(1, result.IndicatorValue);
    }

    [Fact]
    public void ParsesCallerId()
    {
        var result = HfpAtParser.ParseLine("+CLIP: \"035555555\",129");

        Assert.Equal(HfpAtMessageKind.CallerId, result.Kind);
        Assert.Equal("035555555", result.Argument);
    }

    [Fact]
    public void MalformedIndicatorDoesNotThrow()
    {
        var result = HfpAtParser.ParseLine("+CIEV: bad,data");

        Assert.Equal(HfpAtMessageKind.Unknown, result.Kind);
    }
}