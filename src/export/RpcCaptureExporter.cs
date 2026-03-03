// Exports RPC capture events and metadata to JSON and CSV.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ComMap.Etw;

namespace ComMap.Export;

public static class RpcCaptureExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void WriteJson(string path, RpcCaptureResult result)
    {
        var json = JsonSerializer.Serialize(result, JsonOptions);
        File.WriteAllText(path, json);
    }

    public static void WriteMeta(string path, RpcCaptureMeta meta)
    {
        var json = JsonSerializer.Serialize(meta, JsonOptions);
        File.WriteAllText(path, json);
    }

    public static void WriteCsv(string path, IEnumerable<RpcCaptureEvent> events)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine(string.Join(",", new[]
        {
            "timestamp",
            "provider",
            "event_id",
            "event_name",
            "pid",
            "process",
            "transport",
            "protocol_sequence",
            "local_address",
            "local_port",
            "remote_address",
            "remote_port",
            "endpoint",
            "binding_string",
            "interface_uuid",
            "interface_name",
            "interface_version",
            "opnum",
            "method_name",
            "proxystub_clsid",
            "proxystub_clsid32",
            "typelib_guid",
            "typelib_version",
            "clsid",
            "clsid_name",
            "appid",
            "appid_name",
            "client_pid",
            "client_process",
            "server_pid",
            "server_process",
            "correlation_id",
            "services",
            "client_services",
            "server_services"
        }));

        foreach (var evt in events)
        {
            var row = new[]
            {
                evt.Timestamp.ToString("o"),
                evt.ProviderName,
                evt.EventId.ToString(),
                evt.EventName ?? "",
                evt.ProcessId.ToString(),
                evt.ProcessName ?? "",
                evt.Transport ?? "",
                evt.ProtocolSequence ?? "",
                evt.LocalAddress ?? "",
                evt.LocalPort?.ToString() ?? "",
                evt.RemoteAddress ?? "",
                evt.RemotePort?.ToString() ?? "",
                evt.Endpoint ?? "",
                evt.BindingString ?? "",
                evt.InterfaceUuid ?? "",
                evt.InterfaceName ?? "",
                evt.InterfaceVersion ?? "",
                evt.OpNum?.ToString() ?? "",
                evt.MethodName ?? "",
                evt.ProxyStubClsid ?? "",
                evt.ProxyStubClsid32 ?? "",
                evt.TypeLibGuid ?? "",
                evt.TypeLibVersion ?? "",
                evt.Clsid ?? "",
                evt.ClsidName ?? "",
                evt.AppId ?? "",
                evt.AppIdName ?? "",
                evt.ClientProcessId?.ToString() ?? "",
                evt.ClientProcessName ?? "",
                evt.ServerProcessId?.ToString() ?? "",
                evt.ServerProcessName ?? "",
                evt.CorrelationId ?? "",
                JoinServices(evt.Services),
                JoinServices(evt.ClientServices),
                JoinServices(evt.ServerServices)
            };

            writer.WriteLine(string.Join(",", row.Select(Escape)));
        }
    }

    private static string Escape(string value)
    {
        if (value.Contains('"'))
        {
            value = value.Replace("\"", "\"\"");
        }

        if (value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value}\"";
        }

        return value;
    }

    private static string JoinServices(IReadOnlyList<string>? services)
    {
        if (services == null || services.Count == 0)
        {
            return "";
        }

        return string.Join(";", services);
    }
}

