// Generates a human-readable inventory report.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ComMap.Model;

namespace ComMap.Export;

public static class ReportExporter
{
    public static void Write(string path, InventoryData data, Options options)
    {
        var sb = new StringBuilder();
        sb.AppendLine("COM Inventory Report");
        sb.AppendLine($"Generated: {data.Meta.Time}");
        sb.AppendLine($"Host: {data.Meta.Host}");
        sb.AppendLine($"ScannerVersion: {data.Meta.ScannerVersion}");
        sb.AppendLine($"IncludeHKCU: {options.IncludeUserHkcu}");
        sb.AppendLine($"IncludeTypeLib: {options.IncludeTypeLib}");
        sb.AppendLine($"Hash: {options.Hash}");
        sb.AppendLine();

        sb.AppendLine("Totals:");
        sb.AppendLine($"  CLSID: {data.Stats.ClsidTotal} (64-bit {data.Stats.Clsid64}, 32-bit {data.Stats.Clsid32})");
        sb.AppendLine($"  Interfaces: {data.Stats.InterfaceTotal} (64-bit {data.Stats.Interface64}, 32-bit {data.Stats.Interface32})");
        sb.AppendLine($"  AppID: {data.Stats.AppIdTotal} (64-bit {data.Stats.AppId64}, 32-bit {data.Stats.AppId32})");
        if (options.IncludeTypeLib)
        {
            sb.AppendLine($"  TypeLib: {data.Stats.TypeLibTotal} (64-bit {data.Stats.TypeLib64}, 32-bit {data.Stats.TypeLib32})");
        }
        sb.AppendLine();

        sb.AppendLine("Server types:");
        sb.AppendLine($"  Inproc: {data.Stats.ServerInproc}");
        sb.AppendLine($"  LocalServer: {data.Stats.ServerLocal}");
        sb.AppendLine($"  Service: {data.Stats.ServerService}");
        sb.AppendLine($"  InprocHandler: {data.Stats.ServerInprocHandler}");
        sb.AppendLine($"  Unknown: {data.Stats.ServerUnknown}");
        sb.AppendLine();

        var clsidEntries = Flatten(data.Clsid);
        var topServers = clsidEntries
            .Select(entry => entry.ServerPathResolved ?? entry.ServerPath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .GroupBy(path => path!, StringComparer.OrdinalIgnoreCase)
            .Select(group => new { Path = group.Key, Count = group.Count() })
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();

        sb.AppendLine("Top server paths:");
        if (topServers.Count == 0)
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            foreach (var item in topServers)
            {
                sb.AppendLine($"  {item.Count} - {item.Path}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("Anomalies summary:");
        if (data.Anomalies.Count == 0)
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            foreach (var group in data.Anomalies.GroupBy(a => a.Type).OrderByDescending(g => g.Count()))
            {
                sb.AppendLine($"  {group.Key}: {group.Count()}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("Anomalies details (first 100):");
        if (data.Anomalies.Count == 0)
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            foreach (var anomaly in data.Anomalies.Take(100))
            {
                sb.AppendLine($"  [{anomaly.Type}] {anomaly.Entity} {anomaly.Guid} ({anomaly.Hive} {anomaly.Bitness}) - {anomaly.Message}");
            }
        }

        File.WriteAllText(path, sb.ToString());
    }

    private static IEnumerable<ClsidEntry> Flatten(Dictionary<string, List<ClsidEntry>> map)
    {
        foreach (var list in map.Values)
        {
            foreach (var entry in list)
            {
                yield return entry;
            }
        }
    }
}

