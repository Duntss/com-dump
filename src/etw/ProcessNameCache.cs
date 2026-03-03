// Caches process names for RPC capture.
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace ComMap.Etw;

internal sealed class ProcessNameCache
{
    private readonly Dictionary<int, CacheEntry> _cache = new();
    private readonly TimeSpan _ttl = TimeSpan.FromMinutes(5);

    public string? GetName(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(pid, out var entry) && now - entry.LastUpdated < _ttl)
        {
            return entry.Name;
        }

        var name = ResolveName(pid);
        _cache[pid] = new CacheEntry(name, now);
        return name;
    }

    private static string? ResolveName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var name = process.ProcessName;
            return string.IsNullOrWhiteSpace(name) ? null : $"{name}.exe";
        }
        catch
        {
            return null;
        }
    }

    private readonly struct CacheEntry
    {
        public CacheEntry(string? name, DateTimeOffset lastUpdated)
        {
            Name = name;
            LastUpdated = lastUpdated;
        }

        public string? Name { get; }
        public DateTimeOffset LastUpdated { get; }
    }
}
