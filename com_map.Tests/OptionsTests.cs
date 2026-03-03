// Tests option validation and helpers.
using Xunit;

namespace ComMap.Tests;

public class OptionsTests
{
    [Fact]
    public void Validate_DefaultOptions_ReturnsNoErrors()
    {
        var options = new Options();
        var errors = options.Validate();
        
        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_NegativeRateLimit_ReturnsError()
    {
        var options = new Options { RateLimitPerSecond = -1 };
        var errors = options.Validate();
        
        Assert.Contains(errors, e => e.Contains("--rate-limit"));
    }

    [Fact]
    public void Validate_ZeroRateLimit_ReturnsError()
    {
        var options = new Options { RateLimitPerSecond = 0 };
        var errors = options.Validate();
        
        Assert.Contains(errors, e => e.Contains("--rate-limit"));
    }

    [Fact]
    public void Validate_PositiveRateLimit_NoError()
    {
        var options = new Options { RateLimitPerSecond = 100 };
        var errors = options.Validate();
        
        Assert.DoesNotContain(errors, e => e.Contains("--rate-limit"));
    }

    [Fact]
    public void Validate_NegativeSample_ReturnsError()
    {
        var options = new Options { SampleEvery = -5 };
        var errors = options.Validate();
        
        Assert.Contains(errors, e => e.Contains("--sample"));
    }

    [Fact]
    public void Validate_ZeroTopWindow_ReturnsError()
    {
        var options = new Options { TopWindowSeconds = 0 };
        var errors = options.Validate();
        
        Assert.Contains(errors, e => e.Contains("--top-window"));
    }

    [Fact]
    public void HashSha256_CaseInsensitive()
    {
        var options1 = new Options { Hash = "sha256" };
        var options2 = new Options { Hash = "SHA256" };
        var options3 = new Options { Hash = "Sha256" };
        
        Assert.True(options1.HashSha256);
        Assert.True(options2.HashSha256);
        Assert.True(options3.HashSha256);
    }

    [Fact]
    public void HashSha256_WhenNone_ReturnsFalse()
    {
        var options = new Options { Hash = "none" };
        
        Assert.False(options.HashSha256);
    }
}

