using Diburit.Core.Hfp;

namespace Diburit.Core.Tests;

public sealed class HfpAtCommandsTests
{
    [Fact]
    public void BuildsDialCommand()
    {
        Assert.Equal("ATD+972501234567;\\r", HfpAtCommands.Dial("+972501234567"));
    }

    [Theory]
    [InlineData("1234\\rAT+CHUP")]
    [InlineData("12 34")]
    [InlineData("")]
    [InlineData("##")]
    public void RejectsUnsafeOrInvalidDialStrings(string number)
    {
        Assert.Throws<ArgumentException>(() => HfpAtCommands.Dial(number));
    }

    [Fact]
    public void BuildsInitialIndicatorCommands()
    {
        Assert.Equal("AT+CIND=?\\r", HfpAtCommands.QueryIndicators());
        Assert.Equal("AT+CIND?\\r", HfpAtCommands.ReadIndicators());
        Assert.Equal("AT+CMER=3,0,0,1\\r", HfpAtCommands.EnableIndicatorReporting());
    }
}