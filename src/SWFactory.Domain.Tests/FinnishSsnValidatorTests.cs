using SWFactory.Domain.Validation;
using Xunit;

namespace SWFactory.Domain.Tests;

public class FinnishSsnValidatorTests
{
    [Theory]
    [InlineData("131052-308T")] // common example
    [InlineData("010101-0101")] // 1 Jan 1901, individual 010, checksum 1
    [InlineData("290200A123K")] // leap day 2000
    public void Valid_Hetus_Are_Accepted(string hetu)
    {
        Assert.True(FinnishSsnValidator.TryValidate(hetu, out var error), error);
        Assert.True(FinnishSsnValidator.IsValid(hetu));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("131052-308U")] // bad checksum
    [InlineData("321052-308T")] // invalid date
    [InlineData("290201A123K")] // invalid date (not leap)
    [InlineData("010101?0101")] // bad century sign
    [InlineData("010101-0011")] // individual number too low (001)
    [InlineData("010101-9001")] // individual number too high
    public void Invalid_Hetus_Are_Rejected(string? hetu)
    {
        Assert.False(FinnishSsnValidator.TryValidate(hetu, out _));
        Assert.False(FinnishSsnValidator.IsValid(hetu));
    }
}
