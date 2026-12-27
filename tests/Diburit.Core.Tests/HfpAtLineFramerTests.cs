using System.Text;
using Diburit.Core.Hfp;

namespace Diburit.Core.Tests;

public sealed class HfpAtLineFramerTests
{
    [Fact]
    public void ReassemblesLineSplitAcrossReads()
    {
        var framer = new HfpAtLineFramer();

        Assert.Empty(framer.Append(Encoding.ASCII.GetBytes("+CIE")));
        var result = framer.Append(Encoding.ASCII.GetBytes("V: 2,1\r\n"));

        Assert.Equal(new[] { "+CIEV: 2,1" }, result);
    }

    [Fact]
    public void SplitsSeveralLinesFromOneRead()
    {
        var framer = new HfpAtLineFramer();

        var result = framer.Append(Encoding.ASCII.GetBytes("RING\r\n+CIEV: 2,1\r\nOK\r\n"));

        Assert.Equal(new[] { "RING", "+CIEV: 2,1", "OK" }, result);
    }

    [Fact]
    public void RejectsNonAsciiControlData()
    {
        var framer = new HfpAtLineFramer();

        Assert.Throws<InvalidDataException>(() => framer.Append(new byte[] { 0xFF }));
    }

    [Fact]
    public void EnforcesMaximumLineLength()
    {
        var framer = new HfpAtLineFramer(maximumLineLength: 16);

        Assert.Throws<InvalidDataException>(() =>
            framer.Append(Encoding.ASCII.GetBytes("12345678901234567")));
    }
}