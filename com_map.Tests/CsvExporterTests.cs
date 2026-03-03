// Tests CSV escaping and formatting behavior.
using System.Reflection;
using Xunit;

namespace ComMap.Tests;

public class CsvExporterTests
{
    // Use reflection to test the private Escape method
    private static string CallEscape(string value)
    {
        var exporterType = typeof(ComMap.Export.CsvExporter);
        var method = exporterType.GetMethod("Escape", BindingFlags.NonPublic | BindingFlags.Static);
        return (string)method!.Invoke(null, new object[] { value })!;
    }

    [Theory]
    [InlineData("simple", "simple")]
    [InlineData("hello world", "hello world")]
    [InlineData("", "")]
    public void Escape_SimpleValues_NoChange(string input, string expected)
    {
        var result = CallEscape(input);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("hello,world", "\"hello,world\"")]
    [InlineData("line1\nline2", "\"line1\nline2\"")]
    [InlineData("line1\rline2", "\"line1\rline2\"")]
    public void Escape_SpecialChars_WrapsInQuotes(string input, string expected)
    {
        var result = CallEscape(input);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Escape_QuotesInValue_EscapesAndWraps()
    {
        // Value with quotes should have quotes doubled AND be wrapped
        var result = CallEscape("say \"hello\"");
        
        // Should become: "say ""hello"""
        Assert.Equal("\"say \"\"hello\"\"\"", result);
    }

    [Fact]
    public void Escape_QuotesAndComma_ProperlyHandled()
    {
        var result = CallEscape("hello, \"world\"");
        
        // Should escape quotes and wrap because of comma
        Assert.StartsWith("\"", result);
        Assert.EndsWith("\"", result);
        Assert.Contains("\"\"", result); // Escaped quotes
    }

    [Fact]
    public void Escape_OnlyQuotes_ProperlyWrapped()
    {
        var result = CallEscape("\"quoted\"");
        
        // The fix ensures values with only quotes are also wrapped
        Assert.Equal("\"\"\"quoted\"\"\"", result);
    }
}

