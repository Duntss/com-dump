// Discovers available ETW providers via logman.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ComMap.Etw;

public sealed record EtwProviderInfo(string Name, Guid Id);

public static class EtwProviderDiscovery
{
    public static IReadOnlyList<EtwProviderInfo> DiscoverProviders(out string? error)
    {
        error = null;
        var output = RunProcess("logman", "query providers", out var exitCode);
        if (exitCode != 0 || string.IsNullOrWhiteSpace(output))
        {
            error = "Failed to run 'logman query providers'. Try running from an elevated prompt.";
            return Array.Empty<EtwProviderInfo>();
        }

        var providers = new List<EtwProviderInfo>();
        var regex = new Regex(@"^\s*(?<name>.+?)\s+\{(?<guid>[0-9A-Fa-f-]{36})\}\s*$");
        var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            if (!line.Contains('{') || !line.Contains('}'))
            {
                continue;
            }

            var match = regex.Match(line);
            if (!match.Success)
            {
                continue;
            }

            var name = match.Groups["name"].Value.Trim().Trim('"');
            var guidRaw = match.Groups["guid"].Value.Trim();
            if (!Guid.TryParse(guidRaw, out var guid))
            {
                continue;
            }

            providers.Add(new EtwProviderInfo(name, guid));
        }

        return providers;
    }

    private static string RunProcess(string fileName, string arguments, out int exitCode)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        exitCode = process.ExitCode;

        if (!string.IsNullOrWhiteSpace(error))
        {
            output = string.Concat(output, Environment.NewLine, error);
        }

        return output;
    }
}

