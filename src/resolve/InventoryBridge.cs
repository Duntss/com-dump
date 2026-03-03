// Selects the best inventory entries for a given IID/CLSID/AppID/TypeLib.
using System;
using System.Collections.Generic;
using ComMap.Model;

namespace ComMap.Resolver;

public sealed class InventoryBridge
{
    private readonly Dictionary<string, InterfaceEntry> _interfaces;
    private readonly Dictionary<string, ClsidEntry> _clsids;
    private readonly Dictionary<string, AppIdEntry> _appIds;
    private readonly Dictionary<string, TypeLibEntry> _typeLibs;
    private readonly Dictionary<string, Dictionary<string, TypeLibEntry>> _typeLibsByVersion;

    public InventoryBridge(InventoryData inventory)
    {
        if (inventory == null)
        {
            throw new ArgumentNullException(nameof(inventory));
        }

        _interfaces = BuildBestMap(inventory.Interfaces, entry => Score(entry.Hive, entry.Bitness));
        _clsids = BuildBestMap(inventory.Clsid, entry => Score(entry.Hive, entry.Bitness));
        _appIds = BuildBestMap(inventory.AppId, entry => Score(entry.Hive, entry.Bitness));
        BuildTypeLibMaps(inventory.TypeLib, out _typeLibs, out _typeLibsByVersion);
    }

    public InterfaceEntry? ResolveInterface(string iid)
    {
        if (string.IsNullOrWhiteSpace(iid))
        {
            return null;
        }

        return _interfaces.TryGetValue(iid, out var entry) ? entry : null;
    }

    public ClsidEntry? ResolveClsid(string clsid)
    {
        if (string.IsNullOrWhiteSpace(clsid))
        {
            return null;
        }

        return _clsids.TryGetValue(clsid, out var entry) ? entry : null;
    }

    public AppIdEntry? ResolveAppId(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        return _appIds.TryGetValue(appId, out var entry) ? entry : null;
    }

    public TypeLibEntry? ResolveTypeLib(string typeLibGuid, string? version = null)
    {
        if (string.IsNullOrWhiteSpace(typeLibGuid))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(version))
        {
            var versionKey = version.Trim();
            if (_typeLibsByVersion.TryGetValue(typeLibGuid, out var versionMap) &&
                versionMap.TryGetValue(versionKey, out var match))
            {
                return match;
            }
        }

        return _typeLibs.TryGetValue(typeLibGuid, out var best) ? best : null;
    }

    private static Dictionary<string, T> BuildBestMap<T>(
        Dictionary<string, List<T>> source,
        Func<T, int> score)
        where T : class
    {
        var map = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);

        foreach (var kvp in source)
        {
            var list = kvp.Value;
            if (list == null || list.Count == 0)
            {
                continue;
            }

            var best = SelectBest(list, score);
            if (best != null)
            {
                map[kvp.Key] = best;
            }
        }

        return map;
    }

    private static T? SelectBest<T>(IReadOnlyList<T> entries, Func<T, int> score)
        where T : class
    {
        T? best = null;
        var bestScore = int.MaxValue;

        foreach (var entry in entries)
        {
            var entryScore = score(entry);
            if (entryScore < bestScore)
            {
                best = entry;
                bestScore = entryScore;
            }
        }

        return best;
    }

    private static void BuildTypeLibMaps(
        Dictionary<string, List<TypeLibEntry>> source,
        out Dictionary<string, TypeLibEntry> bestByGuid,
        out Dictionary<string, Dictionary<string, TypeLibEntry>> bestByGuidVersion)
    {
        bestByGuid = new Dictionary<string, TypeLibEntry>(StringComparer.OrdinalIgnoreCase);
        bestByGuidVersion = new Dictionary<string, Dictionary<string, TypeLibEntry>>(StringComparer.OrdinalIgnoreCase);

        foreach (var kvp in source)
        {
            var entries = kvp.Value;
            if (entries == null || entries.Count == 0)
            {
                continue;
            }

            Dictionary<string, TypeLibEntry>? byVersion = null;
            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Version))
                {
                    continue;
                }

                var versionKey = entry.Version.Trim();
                if (string.IsNullOrWhiteSpace(versionKey))
                {
                    continue;
                }

                byVersion ??= new Dictionary<string, TypeLibEntry>(StringComparer.OrdinalIgnoreCase);
                if (byVersion.TryGetValue(versionKey, out var existing))
                {
                    if (Score(entry.Hive, entry.Bitness) < Score(existing.Hive, existing.Bitness))
                    {
                        byVersion[versionKey] = entry;
                    }
                }
                else
                {
                    byVersion[versionKey] = entry;
                }
            }

            if (byVersion is { Count: > 0 })
            {
                bestByGuidVersion[kvp.Key] = byVersion;
            }

            var best = SelectTypeLibByVersion(entries);
            if (best != null)
            {
                bestByGuid[kvp.Key] = best;
            }
        }
    }

    private static TypeLibEntry? SelectTypeLibByVersion(IReadOnlyList<TypeLibEntry> entries)
    {
        TypeLibEntry? best = null;
        var bestVersion = new VersionScore(-1, -1);
        var bestScore = int.MaxValue;

        foreach (var entry in entries)
        {
            var versionScore = ParseVersion(entry.Version);
            var score = Score(entry.Hive, entry.Bitness);
            var versionComparison = CompareVersion(versionScore, bestVersion);

            if (best == null || versionComparison > 0 || (versionComparison == 0 && score < bestScore))
            {
                best = entry;
                bestVersion = versionScore;
                bestScore = score;
            }
        }

        return best;
    }

    private static int Score(string hive, int bitness)
    {
        var hiveScore = string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase) ? 0 : 2;
        var bitnessScore = bitness == 64 ? 0 : 1;
        return hiveScore + bitnessScore;
    }

    private static VersionScore ParseVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return new VersionScore(-1, -1);
        }

        var tokens = version.Split(new[] { '.', ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return new VersionScore(-1, -1);
        }

        if (!int.TryParse(tokens[0], out var major))
        {
            major = -1;
        }

        var minor = 0;
        if (tokens.Length > 1 && int.TryParse(tokens[1], out var parsedMinor))
        {
            minor = parsedMinor;
        }

        return new VersionScore(major, minor);
    }

    private static int CompareVersion(VersionScore left, VersionScore right)
    {
        var major = left.Major.CompareTo(right.Major);
        if (major != 0)
        {
            return major;
        }

        return left.Minor.CompareTo(right.Minor);
    }

    private readonly record struct VersionScore(int Major, int Minor);
}

