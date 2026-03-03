// Helpers for reading and normalizing registry values.
using System;
using Microsoft.Win32;

namespace ComMap.Registry;

public static class RegistryHelpers
{
    /// <summary>
    /// Gets a string value from a registry key, with optional environment variable expansion.
    /// </summary>
    /// <param name="key">The registry key to read from.</param>
    /// <param name="name">The value name, or null for the default value.</param>
    /// <param name="expandEnv">Whether to expand environment variables in the value.</param>
    /// <returns>The string value, or null if not found or on error.</returns>
    public static string? GetStringValue(RegistryKey key, string? name, bool expandEnv = true)
    {
        try
        {
            var options = expandEnv ? RegistryValueOptions.None : RegistryValueOptions.DoNotExpandEnvironmentNames;
            var value = key.GetValue(name, null, options);
            return value?.ToString();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Gets an integer value from a registry key.
    /// </summary>
    /// <param name="key">The registry key to read from.</param>
    /// <param name="name">The value name, or null for the default value.</param>
    /// <returns>The integer value, or null if not found, not parseable, or on error.</returns>
    public static int? GetIntValue(RegistryKey key, string? name)
    {
        try
        {
            var value = key.GetValue(name);
            if (value == null)
            {
                return null;
            }

            if (value is int intValue)
            {
                return intValue;
            }

            if (int.TryParse(value.ToString(), out var parsed))
            {
                return parsed;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Attempts to parse and normalize a GUID string to lowercase braced format.
    /// </summary>
    /// <param name="raw">The raw GUID string to normalize.</param>
    /// <param name="normalized">The normalized GUID in lowercase braced format (e.g., {xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx}).</param>
    /// <returns>True if the GUID was successfully parsed and normalized; otherwise, false.</returns>
    public static bool TryNormalizeGuid(string raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (Guid.TryParse(raw, out var guid))
        {
            normalized = guid.ToString("B").ToLowerInvariant();
            return true;
        }

        return false;
    }
}

