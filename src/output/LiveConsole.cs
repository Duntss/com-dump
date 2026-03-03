// Formats and prints live ETW RPC events to the console.
using System;
using System.Collections.Generic;
using ComMap.Etw;

namespace ComMap.Output;

public static class LiveConsole
{
    public static void Write(RpcCaptureEvent evt)
    {
        var timestamp = evt.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff");
        var processName = string.IsNullOrWhiteSpace(evt.ProcessName) ? "unknown" : evt.ProcessName;
        var transport = string.IsNullOrWhiteSpace(evt.Transport) ? "unknown" : evt.Transport;
        var eventName = string.IsNullOrWhiteSpace(evt.EventName) ? $"EventId={evt.EventId}" : evt.EventName;
        var suffix = BuildSuffix(evt);

        var local = FormatEndpoint(evt.LocalAddress, evt.LocalPort);
        var remote = FormatEndpoint(evt.RemoteAddress, evt.RemotePort);
        var endpoint = string.IsNullOrWhiteSpace(evt.Endpoint) ? "" : evt.Endpoint;
        var endpointInfo = string.IsNullOrWhiteSpace(endpoint) ? "" : $"  endpoint {endpoint}";

        if (!string.IsNullOrWhiteSpace(local) && !string.IsNullOrWhiteSpace(remote))
        {
            Console.WriteLine($"{timestamp}  PID {evt.ProcessId}  {processName}  {transport}  {local} -> {remote}  {eventName}{endpointInfo}{suffix}");
            return;
        }

        if (!string.IsNullOrWhiteSpace(remote))
        {
            Console.WriteLine($"{timestamp}  PID {evt.ProcessId}  {processName}  {transport}  remote {remote}{endpointInfo}  {eventName}{suffix}");
            return;
        }

        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            Console.WriteLine($"{timestamp}  PID {evt.ProcessId}  {processName}  {transport}  endpoint {endpoint}  {eventName}{suffix}");
            return;
        }

        Console.WriteLine($"{timestamp}  PID {evt.ProcessId}  {processName}  {transport}  {eventName}{suffix}");
    }

    private static string FormatEndpoint(string? address, int? port)
    {
        if (string.IsNullOrWhiteSpace(address) && port == null)
        {
            return "";
        }

        if (string.IsNullOrWhiteSpace(address))
        {
            return port?.ToString() ?? "";
        }

        if (port.HasValue)
        {
            return $"{address}:{port.Value}";
        }

        return address;
    }

    private static string BuildSuffix(RpcCaptureEvent evt)
    {
        var parts = new List<string>();

        var peers = BuildPeerInfo(evt);
        if (!string.IsNullOrWhiteSpace(peers))
        {
            parts.Add(peers);
        }

        var correlation = FormatLabel("corr", evt.CorrelationId);
        if (!string.IsNullOrWhiteSpace(correlation))
        {
            parts.Add(correlation);
        }

        var iid = FormatGuid("IID", evt.InterfaceUuid, evt.InterfaceName);
        if (!string.IsNullOrWhiteSpace(iid))
        {
            if (!string.IsNullOrWhiteSpace(evt.InterfaceVersion))
            {
                iid = $"{iid} v{evt.InterfaceVersion}";
            }

            parts.Add(iid);
        }
        else if (!string.IsNullOrWhiteSpace(evt.InterfaceVersion))
        {
            parts.Add($"ifver {evt.InterfaceVersion}");
        }

        var protocolSequence = FormatLabel("protseq", evt.ProtocolSequence);
        if (!string.IsNullOrWhiteSpace(protocolSequence))
        {
            parts.Add(protocolSequence);
        }

        var binding = FormatLabel("binding", evt.BindingString);
        if (!string.IsNullOrWhiteSpace(binding))
        {
            parts.Add(binding);
        }

        var opnum = FormatOpnum(evt.OpNum, evt.MethodName);
        if (!string.IsNullOrWhiteSpace(opnum))
        {
            parts.Add(opnum);
        }

        var clsid = FormatGuid("CLSID", evt.Clsid, evt.ClsidName);
        if (!string.IsNullOrWhiteSpace(clsid))
        {
            parts.Add(clsid);
        }

        var appId = FormatGuid("AppID", evt.AppId, evt.AppIdName);
        if (!string.IsNullOrWhiteSpace(appId))
        {
            parts.Add(appId);
        }

        if (parts.Count == 0)
        {
            return "";
        }

        return "  " + string.Join("  ", parts);
    }

    private static string? BuildPeerInfo(RpcCaptureEvent evt)
    {
        var client = FormatProcess("client", evt.ClientProcessId, evt.ClientProcessName);
        var server = FormatProcess("server", evt.ServerProcessId, evt.ServerProcessName);

        if (!string.IsNullOrWhiteSpace(client) && !string.IsNullOrWhiteSpace(server))
        {
            return $"{client} -> {server}";
        }

        if (!string.IsNullOrWhiteSpace(client))
        {
            return client;
        }

        if (!string.IsNullOrWhiteSpace(server))
        {
            return server;
        }

        return null;
    }

    private static string? FormatProcess(string label, int? pid, string? name)
    {
        if (!pid.HasValue || pid.Value <= 0)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return $"{label} PID {pid.Value}";
        }

        return $"{label} PID {pid.Value} ({name})";
    }

    private static string? FormatGuid(string label, string? guid, string? name)
    {
        if (string.IsNullOrWhiteSpace(guid))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return $"{label} {guid}";
        }

        return $"{label} {guid} ({name})";
    }

    private static string? FormatOpnum(int? opnum, string? methodName)
    {
        if (!opnum.HasValue)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(methodName))
        {
            return $"opnum {opnum.Value}";
        }

        return $"opnum {opnum.Value} ({methodName})";
    }

    private static string? FormatLabel(string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return $"{label} {value}";
    }
}

