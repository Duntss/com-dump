// Writes inventory data to CSV outputs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ComMap.Model;

namespace ComMap.Export;

public static class CsvExporter
{
    public static void WriteClsid(string path, IEnumerable<ClsidEntry> entries)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine(string.Join(",", new[]
        {
            "bitness",
            "hive",
            "clsid",
            "name",
            "server_type",
            "server_types",
            "server_path",
            "server_path_raw",
            "server_path_expanded",
            "server_path_resolved",
            "resolution_method",
            "threading_model",
            "appid",
            "progid",
            "version_independent_progid",
            "treat_as",
            "auto_treat_as",
            "categories_count",
            "categories",
            "inproc_server",
            "inproc_handler",
            "local_server",
            "local_service",
            "server_path_exists",
            "server_file_version",
            "server_company",
            "server_product",
            "server_sha256",
            "elevation_enabled",
            "elevation_icon_ref",
            "anomalies"
        }));

        foreach (var entry in entries)
        {
            var categories = entry.Categories.Count == 0 ? "" : string.Join(";", entry.Categories);
            var anomalies = entry.Anomalies.Count == 0 ? "" : string.Join(";", entry.Anomalies);
            var serverTypes = entry.ServerTypes.Count == 0 ? "" : string.Join(";", entry.ServerTypes);
            var row = new[]
            {
                entry.Bitness.ToString(),
                entry.Hive,
                entry.Clsid,
                entry.Name ?? "",
                entry.ServerType ?? "",
                serverTypes,
                entry.ServerPath ?? "",
                entry.ServerPathRaw ?? "",
                entry.ServerPathExpanded ?? "",
                entry.ServerPathResolved ?? "",
                entry.ResolutionMethod ?? "",
                entry.ThreadingModel ?? "",
                entry.AppId ?? "",
                entry.ProgId ?? "",
                entry.VersionIndependentProgId ?? "",
                entry.TreatAs ?? "",
                entry.AutoTreatAs ?? "",
                entry.Categories.Count.ToString(),
                categories,
                entry.InprocServer ?? "",
                entry.InprocHandler ?? "",
                entry.LocalServer ?? "",
                entry.LocalService ?? "",
                entry.ServerPathExists?.ToString() ?? "",
                entry.ServerFileVersion ?? "",
                entry.ServerCompany ?? "",
                entry.ServerProduct ?? "",
                entry.ServerSha256 ?? "",
                entry.ElevationEnabled?.ToString() ?? "",
                entry.ElevationIconRef ?? "",
                anomalies
            };

            writer.WriteLine(string.Join(",", row.Select(Escape)));
        }
    }

    public static void WriteInterfaces(string path, IEnumerable<InterfaceEntry> entries)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine(string.Join(",", new[]
        {
            "bitness",
            "hive",
            "iid",
            "name",
            "proxystub_clsid32",
            "proxystub_clsid",
            "typelib_guid",
            "typelib_ver",
            "nummethods",
            "base_interface",
            "asynchronous_interface",
            "anomalies"
        }));

        foreach (var entry in entries)
        {
            var anomalies = entry.Anomalies.Count == 0 ? "" : string.Join(";", entry.Anomalies);
            var row = new[]
            {
                entry.Bitness.ToString(),
                entry.Hive,
                entry.Iid,
                entry.Name ?? "",
                entry.ProxyStubClsid32 ?? "",
                entry.ProxyStubClsid ?? "",
                entry.TypeLibGuid ?? "",
                entry.TypeLibVer ?? "",
                entry.NumMethods?.ToString() ?? "",
                entry.BaseInterface ?? "",
                entry.AsynchronousInterface ?? "",
                anomalies
            };

            writer.WriteLine(string.Join(",", row.Select(Escape)));
        }
    }

    public static void WriteAppId(string path, IEnumerable<AppIdEntry> entries)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine(string.Join(",", new[]
        {
            "bitness",
            "hive",
            "appid",
            "name",
            "local_service",
            "service_parameters",
            "dll_surrogate",
            "run_as",
            "permissions_present",
            "launch_permission_present",
            "access_permission_present",
            "authn_level",
            "impersonation_level",
            "service_image_path",
            "service_image_path_normalized",
            "service_image_exists"
        }));

        foreach (var entry in entries)
        {
            var row = new[]
            {
                entry.Bitness.ToString(),
                entry.Hive,
                entry.AppId,
                entry.Name ?? "",
                entry.LocalService ?? "",
                entry.ServiceParameters ?? "",
                entry.DllSurrogate ?? "",
                entry.RunAs ?? "",
                entry.PermissionsPresent.ToString(),
                entry.LaunchPermissionPresent.ToString(),
                entry.AccessPermissionPresent.ToString(),
                entry.AuthnLevel ?? "",
                entry.ImpersonationLevel ?? "",
                entry.ServiceImagePath ?? "",
                entry.ServiceImagePathNormalized ?? "",
                entry.ServiceImageExists?.ToString() ?? ""
            };

            writer.WriteLine(string.Join(",", row.Select(Escape)));
        }
    }

    private static string Escape(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var needsQuoting = value.Contains(',') || value.Contains('\n') || value.Contains('\r') || value.Contains('"');
        
        if (value.Contains('"'))
        {
            value = value.Replace("\"", "\"\"");
        }

        if (needsQuoting)
        {
            return $"\"{value}\"";
        }

        return value;
    }
}

