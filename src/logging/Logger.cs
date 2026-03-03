// Logging interfaces and console logger implementations.
using System;

namespace ComMap.Logging;

/// <summary>
/// Simple logging abstraction for COM Map.
/// </summary>
public interface ILogger
{
    /// <summary>Logs a debug message (only shown in verbose mode).</summary>
    void Debug(string message);
    
    /// <summary>Logs an informational message.</summary>
    void Info(string message);
    
    /// <summary>Logs a warning message to stderr.</summary>
    void Warning(string message);
    
    /// <summary>Logs an error message to stderr.</summary>
    void Error(string message, Exception? ex = null);
}

/// <summary>
/// Console-based logger implementation.
/// </summary>
public class ConsoleLogger : ILogger
{
    private readonly bool _verbose;

    public ConsoleLogger(bool verbose)
    {
        _verbose = verbose;
    }

    public void Debug(string message)
    {
        if (_verbose)
        {
            Console.WriteLine($"[DEBUG] {message}");
        }
    }

    public void Info(string message)
    {
        Console.WriteLine(message);
    }

    public void Warning(string message)
    {
        Console.Error.WriteLine($"[WARN] {message}");
    }

    public void Error(string message, Exception? ex = null)
    {
        var suffix = ex != null ? $": {ex.Message}" : "";
        Console.Error.WriteLine($"[ERROR] {message}{suffix}");
    }
}

/// <summary>
/// Null logger that discards all messages.
/// </summary>
public class NullLogger : ILogger
{
    public static readonly NullLogger Instance = new();
    
    public void Debug(string message) { }
    public void Info(string message) { }
    public void Warning(string message) { }
    public void Error(string message, Exception? ex = null) { }
}

