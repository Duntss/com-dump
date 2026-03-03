// Resolves Windows service image paths for COM servers.
using System;
using System.IO;
using Microsoft.Win32;

namespace ComMap.Resolver;

public static class ServiceResolver
{
    public static bool TryResolveImagePath(string serviceName, out string? raw, out string? normalized, out bool? exists)
    {
        raw = null;
        normalized = null;
        exists = null;

        if (string.IsNullOrWhiteSpace(serviceName))
        {
            return false;
        }

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey($"SYSTEM\\CurrentControlSet\\Services\\{serviceName}");
            if (key == null)
            {
                return false;
            }

            raw = key.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            var resolved = PathResolver.ResolveServerPath(raw, 64);
            normalized = resolved.Resolved;
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                exists = File.Exists(normalized);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}

