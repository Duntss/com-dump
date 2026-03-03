// Resolves COM server paths using environment expansion and system search paths.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ComMap.Resolver;

/// <summary>
/// Result of a path resolution attempt.
/// </summary>
public class PathResolutionResult
{
    /// <summary>The path after expanding environment variables.</summary>
    public string? Expanded { get; set; }
    
    /// <summary>The final resolved absolute path, or null if unresolved.</summary>
    public string? Resolved { get; set; }
    
    /// <summary>Method used for resolution: absolute, expanded_env, searchpath, system32, syswow64, or unresolved.</summary>
    public string ResolutionMethod { get; set; } = "unresolved";
}

/// <summary>
/// Resolves COM server paths by expanding environment variables and searching system directories.
/// </summary>
public static class PathResolver
{
    public static PathResolutionResult ResolveServerPath(string? raw, int bitness)
    {
        var result = new PathResolutionResult();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        var expanded = Environment.ExpandEnvironmentVariables(raw);
        expanded = NormalizeSlashes(expanded).Trim();
        expanded = TrimOuterQuotes(expanded);
        result.Expanded = expanded;

        var extracted = ExtractPath(expanded);
        if (string.IsNullOrWhiteSpace(extracted))
        {
            result.ResolutionMethod = "unresolved";
            return result;
        }

        var candidate = extracted.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(candidate))
        {
            result.ResolutionMethod = "unresolved";
            return result;
        }

        var usedEnv = raw.Contains('%');
        if (Path.IsPathRooted(candidate))
        {
            result.Resolved = TryGetFullPath(candidate);
            result.ResolutionMethod = usedEnv ? "expanded_env" : "absolute";
            return result;
        }

        if (IsModuleNameOnly(candidate))
        {
            if (TrySearchPath(candidate, out var resolved))
            {
                result.Resolved = resolved;
                result.ResolutionMethod = "searchpath";
                return result;
            }

            if (TryResolveSystemDirectory(candidate, bitness, out resolved, out var method))
            {
                result.Resolved = resolved;
                result.ResolutionMethod = method;
                return result;
            }
        }

        result.ResolutionMethod = "unresolved";
        return result;
    }

    public static string? ExtractPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            var second = trimmed.IndexOf('"', 1);
            if (second > 1)
            {
                return trimmed.Substring(1, second - 1);
            }
        }

        var space = trimmed.IndexOf(' ');
        if (space > 0)
        {
            return trimmed.Substring(0, space);
        }

        return trimmed;
    }

    private static string NormalizeSlashes(string value)
    {
        return value.Replace('/', '\\');
    }

    private static string TrimOuterQuotes(string value)
    {
        if (value.Length >= 2 && value.StartsWith("\"", StringComparison.Ordinal) && value.EndsWith("\"", StringComparison.Ordinal))
        {
            return value.Substring(1, value.Length - 2);
        }

        return value;
    }

    private static string? TryGetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    private static bool IsModuleNameOnly(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (value.IndexOfAny(new[] { '\\', '/', ':' }) >= 0)
        {
            return false;
        }

        if (!value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            !value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool TrySearchPath(string fileName, out string? resolved)
    {
        resolved = null;
        try
        {
            var length = SearchPath(null, fileName, null, 0, null, out _);
            if (length == 0)
            {
                return false;
            }

            var buffer = new StringBuilder((int)length + 1);
            var written = SearchPath(null, fileName, null, (uint)buffer.Capacity, buffer, out _);
            if (written == 0)
            {
                return false;
            }

            resolved = buffer.ToString();
            return !string.IsNullOrWhiteSpace(resolved);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryResolveSystemDirectory(string fileName, int bitness, out string? resolved, out string method)
    {
        resolved = null;
        method = "unresolved";

        var systemDir = bitness == 32 ? GetSystemWow64DirectoryPath() : GetSystemDirectoryPath();
        if (string.IsNullOrWhiteSpace(systemDir))
        {
            return false;
        }

        var candidate = Path.Combine(systemDir, fileName);
        if (!File.Exists(candidate))
        {
            return false;
        }

        resolved = candidate;
        method = bitness == 32 ? "syswow64" : "system32";
        return true;
    }

    private static string? GetSystemDirectoryPath()
    {
        var buffer = new StringBuilder(260);
        var length = GetSystemDirectory(buffer, (uint)buffer.Capacity);
        if (length == 0)
        {
            return null;
        }

        if (length >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)length + 1);
            length = GetSystemDirectory(buffer, (uint)buffer.Capacity);
            if (length == 0)
            {
                return null;
            }
        }

        return buffer.ToString();
    }

    private static string? GetSystemWow64DirectoryPath()
    {
        var buffer = new StringBuilder(260);
        var length = GetSystemWow64Directory(buffer, (uint)buffer.Capacity);
        if (length == 0)
        {
            return null;
        }

        if (length >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)length + 1);
            length = GetSystemWow64Directory(buffer, (uint)buffer.Capacity);
            if (length == 0)
            {
                return null;
            }
        }

        return buffer.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint SearchPath(
        string? path,
        string fileName,
        string? extension,
        uint bufferLength,
        StringBuilder? buffer,
        out IntPtr filePart);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetSystemDirectory(StringBuilder buffer, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetSystemWow64Directory(StringBuilder buffer, uint size);
}

