// Tests COM server path resolution logic.
using Xunit;
using ComMap.Resolver;

namespace ComMap.Tests;

public class PathResolverTests
{
    [Fact]
    public void ResolveServerPath_NullOrEmpty_ReturnsUnresolved()
    {
        var result1 = PathResolver.ResolveServerPath(null, 64);
        var result2 = PathResolver.ResolveServerPath("", 64);
        var result3 = PathResolver.ResolveServerPath("   ", 64);
        
        Assert.Equal("unresolved", result1.ResolutionMethod);
        Assert.Equal("unresolved", result2.ResolutionMethod);
        Assert.Equal("unresolved", result3.ResolutionMethod);
    }

    [Fact]
    public void ResolveServerPath_AbsolutePath_ReturnsAbsolute()
    {
        var result = PathResolver.ResolveServerPath(@"C:\Windows\System32\kernel32.dll", 64);
        
        Assert.NotNull(result.Resolved);
        Assert.Equal("absolute", result.ResolutionMethod);
        Assert.Contains("kernel32.dll", result.Resolved, StringComparison.OrdinalIgnoreCase);
    }
    
    [Fact]
    public void ResolveServerPath_ExpandsEnvironmentVariables()
    {
        var result = PathResolver.ResolveServerPath(@"%SystemRoot%\System32\kernel32.dll", 64);
        
        Assert.NotNull(result.Expanded);
        Assert.DoesNotContain("%", result.Expanded);
        Assert.Equal("expanded_env", result.ResolutionMethod);
    }

    [Fact]
    public void ResolveServerPath_HandlesQuotedPaths()
    {
        var result = PathResolver.ResolveServerPath(@"""C:\Windows\System32\kernel32.dll""", 64);
        
        Assert.NotNull(result.Resolved);
        Assert.DoesNotContain("\"", result.Resolved);
    }

    [Fact]
    public void ResolveServerPath_ModuleNameOnly_SearchesSystemDir()
    {
        // kernel32.dll should be found in System32
        var result = PathResolver.ResolveServerPath("kernel32.dll", 64);
        
        Assert.NotNull(result.Resolved);
        Assert.True(
            result.ResolutionMethod == "searchpath" || 
            result.ResolutionMethod == "system32" ||
            result.ResolutionMethod == "syswow64",
            $"Expected searchpath, system32 or syswow64 but got {result.ResolutionMethod}"
        );
    }

    [Fact]
    public void ResolveServerPath_NonExistentModule_ReturnsUnresolved()
    {
        var result = PathResolver.ResolveServerPath("definitely_does_not_exist_12345.dll", 64);
        
        Assert.Equal("unresolved", result.ResolutionMethod);
    }

    [Fact]
    public void ExtractPath_HandlesCommandLineArguments()
    {
        // Tests that paths with arguments are properly extracted
        var path = PathResolver.ExtractPath(@"C:\Program Files\App\app.exe /server");
        
        Assert.NotNull(path);
        Assert.DoesNotContain("/server", path);
    }

    [Fact]
    public void ExtractPath_HandlesNullAndEmpty()
    {
        Assert.Null(PathResolver.ExtractPath(null!));
        Assert.Null(PathResolver.ExtractPath(""));
        Assert.Null(PathResolver.ExtractPath("   "));
    }
}

