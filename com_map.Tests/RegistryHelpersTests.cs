// Tests registry helper normalization and parsing.
using Xunit;
using ComMap.Registry;

namespace ComMap.Tests;

public class RegistryHelpersTests
{
    [Theory]
    [InlineData("{12345678-1234-1234-1234-123456789abc}", true, "{12345678-1234-1234-1234-123456789abc}")]
    [InlineData("12345678-1234-1234-1234-123456789abc", true, "{12345678-1234-1234-1234-123456789abc}")]
    [InlineData("{12345678-1234-1234-1234-123456789ABC}", true, "{12345678-1234-1234-1234-123456789abc}")]
    [InlineData("not-a-guid", false, "")]
    [InlineData("", false, "")]
    [InlineData(null!, false, "")]
    public void TryNormalizeGuid_HandlesVariousInputs(string input, bool expectedResult, string expectedNormalized)
    {
        var result = RegistryHelpers.TryNormalizeGuid(input ?? "", out var normalized);
        
        Assert.Equal(expectedResult, result);
        Assert.Equal(expectedNormalized, normalized);
    }

    [Fact]
    public void TryNormalizeGuid_OutputIsLowercase()
    {
        var result = RegistryHelpers.TryNormalizeGuid("{ABCDEF01-2345-6789-ABCD-EF0123456789}", out var normalized);
        
        Assert.True(result);
        Assert.Equal("{abcdef01-2345-6789-abcd-ef0123456789}", normalized);
    }
    
    [Fact]
    public void TryNormalizeGuid_OutputHasBraces()
    {
        var result = RegistryHelpers.TryNormalizeGuid("abcdef01-2345-6789-abcd-ef0123456789", out var normalized);
        
        Assert.True(result);
        Assert.StartsWith("{", normalized);
        Assert.EndsWith("}", normalized);
    }
}

