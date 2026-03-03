// Runs ETW capture, parses RPC events, and enriches them with inventory data.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Management;
using ComMap.Model;
using ComMap.Registry;
using ComMap.Resolver;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace ComMap.Etw;

public static class RpcCaptureRunner
{
    public static RpcCaptureResult Run(
        Options options,
        IReadOnlyList<EtwProviderInfo> providers,
        Action<RpcCaptureEvent>? onEvent,
        Action<string>? onWarning,
        CancellationToken token,
        bool collectEvents,
        InventoryBridge? inventory,
        out TopTalkers stats)
    {
        var talkers = new TopTalkers(TimeSpan.FromSeconds(options.TopWindowSeconds));
        stats = talkers;
        var captureStats = new RpcCaptureStats();
        var result = new RpcCaptureResult
        {
            Meta = new RpcCaptureMeta
            {
                Host = Environment.MachineName,
                Time = DateTimeOffset.Now.ToString("o"),
                ScannerVersion = typeof(RpcCaptureRunner).Assembly.GetName().Version?.ToString() ?? "0.0.0",
                Providers = providers.Select(p => $"{p.Name} {p.Id:B}").ToList(),
                CaptureSettings = BuildCaptureSettings(options),
                Stats = captureStats
            }
        };

        using var session = new TraceEventSession($"ComMapRpc_{Guid.NewGuid():N}");
        session.StopOnDispose = true;
        session.BufferSizeMB = 64;

        PayloadDebugWriter? debugWriter = null;
        if (options.DebugPayload)
        {
            var outputDir = Path.GetFullPath(options.OutputDir);
            Directory.CreateDirectory(outputDir);
            var debugPath = Path.Combine(outputDir, "rpc_payload_debug.jsonl");
            debugWriter = new PayloadDebugWriter(debugPath, options.DebugPayloadLimit);
            onWarning?.Invoke($"Debug payloads -> {debugPath} (limit {options.DebugPayloadLimit})");
        }

        var enabledProviders = new List<EtwProviderInfo>();
        var failedProviders = new List<string>();

        foreach (var provider in providers)
        {
            try
            {
                session.EnableProvider(provider.Id, TraceEventLevel.Verbose, ulong.MaxValue);
                enabledProviders.Add(provider);
            }
            catch (Exception ex)
            {
                var message = $"{provider.Name} {provider.Id:B} - {ex.GetType().Name}: {ex.Message}";
                failedProviders.Add(message);
                onWarning?.Invoke($"Provider disabled: {message}");
            }
        }

        result.Meta.EnabledProviders = enabledProviders.Select(p => $"{p.Name} {p.Id:B}").ToList();
        result.Meta.FailedProviders = failedProviders;

        if (enabledProviders.Count == 0)
        {
            throw new InvalidOperationException("No ETW providers could be enabled. Use --provider to select a provider and run as Administrator.");
        }

        var source = session.Source;
        var processCache = new ProcessNameCache();
        var noiseFilter = new RpcNoiseFilter(options);

        source.Dynamic.All += data =>
        {
            var evt = RpcEventParser.TryParse(data, processCache, onWarning);
            if (evt == null)
            {
                if (debugWriter is { CanWrite: true })
                {
                    debugWriter.Write(data, null, "parse_failed");
                }
                return;
            }

            captureStats.TotalSeen++;

            if (!RpcEventFilters.Passes(options, evt))
            {
                captureStats.DroppedBaseFilters++;
                return;
            }

            if (debugWriter is { CanWrite: true } && IsPoorEvent(evt))
            {
                debugWriter.Write(data, evt, "missing_core_fields");
            }

            var noiseResult = noiseFilter.Evaluate(evt);
            if (noiseResult != NoiseFilterResult.Pass)
            {
                switch (noiseResult)
                {
                    case NoiseFilterResult.ServiceFiltered:
                        captureStats.DroppedServiceFilters++;
                        break;
                    case NoiseFilterResult.RateLimited:
                        captureStats.DroppedRateLimit++;
                        break;
                    case NoiseFilterResult.Sampled:
                        captureStats.DroppedSampling++;
                        break;
                }

                return;
            }

            RpcEventEnricher.Enrich(evt, inventory);
            talkers.Add(evt);
            onEvent?.Invoke(evt);
            captureStats.Emitted++;

            if (collectEvents)
            {
                result.Events.Add(evt);
            }
        };

        using var registration = token.Register(() => session.Stop());
        var processingTask = Task.Run(() => source.Process());
        processingTask.Wait();

        debugWriter?.Dispose();

        return result;
    }

    private static bool IsPoorEvent(RpcCaptureEvent evt)
    {
        if (!string.IsNullOrWhiteSpace(evt.Transport))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(evt.InterfaceUuid))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(evt.Endpoint))
        {
            return false;
        }

        if (evt.OpNum.HasValue)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(evt.RemoteAddress) || evt.RemotePort.HasValue ||
            !string.IsNullOrWhiteSpace(evt.LocalAddress) || evt.LocalPort.HasValue)
        {
            return false;
        }

        return true;
    }

    private static RpcCaptureSettings BuildCaptureSettings(Options options)
    {
        var settings = new RpcCaptureSettings
        {
            RemoteOnly = options.RemoteOnly,
            TransportFilter = options.TransportFilter,
            ProcessFilter = options.ProcessFilter,
            InterfaceFilter = options.InterfaceFilter,
            IpFilter = options.IpFilter,
            MethodFilter = options.MethodFilter,
            BindingFilter = options.BindingFilter,
            InstrumentTargets = options.InstrumentTargets.ToList(),
            AllowServices = options.AllowServices.ToList(),
            DenyServices = options.DenyServices.ToList(),
            RateLimitPerSecond = options.RateLimitPerSecond,
            SampleEvery = options.SampleEvery,
            TopWindowSeconds = options.TopWindowSeconds
        };

        if (!string.IsNullOrWhiteSpace(options.CaptureDir))
        {
            settings.Stream = new RpcCaptureStreamSettings
            {
                Directory = options.CaptureDir,
                Format = options.CaptureFormat,
                MaxSizeMb = options.CaptureMaxMb,
                MaxFiles = options.CaptureRotate,
                FlushSeconds = options.CaptureFlushSeconds
            };
        }

        return settings;
    }
}

internal static class RpcEventParser
{
    private static readonly string[] InterfaceGuidFields =
    {
        "InterfaceUuid",
        "InterfaceUUID",
        "InterfaceGuid",
        "InterfaceGUID",
        "InterfaceId",
        "InterfaceID",
        "IID",
        "Iid",
        "RpcInterfaceUuid",
        "RpcInterfaceGUID",
        "RpcInterface",
        "IfUuid",
        "IfId",
        "Interface"
    };

    private static readonly string[] InterfaceGuidPatterns = { "interface", "iid" };

    private static readonly string[] InterfaceVersionFields =
    {
        "InterfaceVersion",
        "InterfaceVer",
        "IfVersion",
        "InterfaceVersionString"
    };

    private static readonly string[] InterfaceVersionMajorFields =
    {
        "InterfaceVersionMajor",
        "InterfaceMajor",
        "IfVersionMajor",
        "IfMajor"
    };

    private static readonly string[] InterfaceVersionMinorFields =
    {
        "InterfaceVersionMinor",
        "InterfaceMinor",
        "IfVersionMinor",
        "IfMinor"
    };

    private static readonly string[] CorrelationIdFields =
    {
        "CorrelationId",
        "CorrelationID",
        "ActivityId",
        "ActivityID",
        "CallId",
        "CallID",
        "RpcCallId",
        "RpcCallID"
    };

    private static readonly string[] ClsidFields =
    {
        "Clsid",
        "CLSID",
        "ClassId",
        "ClassID",
        "CoClass",
        "CoClassId",
        "Coclass",
        "CoclassId",
        "ClassGuid",
        "ClassUUID"
    };

    private static readonly string[] ClsidPatterns = { "clsid", "classid", "coclass" };

    private static readonly string[] AppIdFields =
    {
        "AppId",
        "AppID",
        "ApplicationId",
        "ApplicationID"
    };

    private static readonly string[] AppIdPatterns = { "appid", "applicationid" };

    private static readonly string[] RemoteAddressFields =
    {
        "RemoteAddress",
        "RemoteIP",
        "RemoteIp",
        "DestinationAddress",
        "DestAddress",
        "DstAddress",
        "ServerAddress",
        "NetworkAddress",
        "RemoteAddressV4",
        "RemoteAddressV6"
    };

    private static readonly string[] LocalAddressFields =
    {
        "LocalAddress",
        "LocalIP",
        "LocalIp",
        "SourceAddress",
        "SrcAddress",
        "ClientAddress",
        "LocalAddressV4",
        "LocalAddressV6"
    };

    private static readonly string[] RemotePortFields =
    {
        "RemotePort",
        "DestPort",
        "DestinationPort",
        "ServerPort",
        "NetworkPort"
    };

    private static readonly string[] LocalPortFields =
    {
        "LocalPort",
        "SourcePort",
        "SrcPort",
        "ClientPort"
    };

    private static readonly string[] TransportFields =
    {
        "ProtocolSequence",
        "ProtSeq",
        "Protocol",
        "Transport",
        "NetworkProtocol",
        "StringBinding",
        "Binding",
        "Endpoint"
    };

    private static readonly string[] ProtocolSequenceFields =
    {
        "ProtocolSequence",
        "ProtSeq",
        "Protocol"
    };

    private static readonly string[] BindingFields =
    {
        "StringBinding",
        "BindingString",
        "Binding",
        "RpcBinding"
    };

    private static readonly string[] EndpointFields =
    {
        "Endpoint",
        "EndPoint",
        "EndpointName",
        "RpcEndpoint",
        "RpcEndpointName",
        "PipeName",
        "NamedPipe",
        "LrpcEndpoint",
        "LocalEndpoint",
        "Object",
        "ObjectName"
    };

    private static readonly string[] EndpointPatterns = { "endpoint", "pipe", "lrpc" };

    private static readonly string[] OpnumFields =
    {
        "OpNum",
        "Opnum",
        "OpNumber",
        "OperationNumber",
        "ProcedureNumber",
        "ProcNum",
        "ProcNumber",
        "MethodNumber",
        "MethodIndex",
        "MethodId"
    };

    private static readonly string[] OpnumPatterns =
    {
        "opnum",
        "op_num",
        "opnumber",
        "operationnumber",
        "procedurenumber",
        "procnum",
        "procnumber",
        "methodnumber",
        "methodindex",
        "methodid"
    };

    private static readonly string[] ClientPidFields =
    {
        "ClientProcessId",
        "ClientProcessID",
        "ClientPID",
        "ClientPid",
        "ClientId"
    };

    private static readonly string[] ServerPidFields =
    {
        "ServerProcessId",
        "ServerProcessID",
        "ServerPID",
        "ServerPid",
        "ServerId"
    };

    private static readonly string[] ClientPidPatterns = { "client", "process" };
    private static readonly string[] ServerPidPatterns = { "server", "process" };

    private const int MaxMsrpceMismatchLogs = 50;
    private static readonly object MsRpceMismatchLock = new();
    private static readonly HashSet<string> MsRpceMismatchKeys = new(StringComparer.OrdinalIgnoreCase);
    private static int MsRpceMismatchCount;

    public static RpcCaptureEvent? TryParse(TraceEvent data, ProcessNameCache processCache, Action<string>? onWarning)
    {
        var payloads = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var names = data.PayloadNames;
        for (var i = 0; i < names.Length; i++)
        {
            payloads[names[i]] = data.PayloadValue(i);
        }

        var remoteAddress = GetAddress(payloads, RemoteAddressFields);
        var localAddress = GetAddress(payloads, LocalAddressFields);

        var remotePort = GetPort(payloads, RemotePortFields);
        var localPort = GetPort(payloads, LocalPortFields);

        if (!remotePort.HasValue)
        {
            var port = GetPort(payloads, new[] { "Port" });
            if (port.HasValue)
            {
                if (!string.IsNullOrWhiteSpace(remoteAddress))
                {
                    remotePort = port;
                }
                else if (!string.IsNullOrWhiteSpace(localAddress))
                {
                    localPort = port;
                }
            }
        }

        var endpoint = GetEndpoint(payloads);
        var bindingString = GetBindingString(payloads);
        var protocolSequence = GetProtocolSequence(payloads, bindingString);
        ApplyStringBinding(bindingString, ref remoteAddress, ref remotePort, ref endpoint);

        if (string.IsNullOrWhiteSpace(remoteAddress) && !string.IsNullOrWhiteSpace(endpoint))
        {
            if (TryExtractUncHost(endpoint, out var host, out var pipe))
            {
                if (!string.IsNullOrWhiteSpace(host))
                {
                    remoteAddress = host;
                }

                if (!string.IsNullOrWhiteSpace(pipe))
                {
                    endpoint = pipe;
                }
            }
        }

        var interfaceUuid = GetGuid(payloads, InterfaceGuidFields) ?? GetGuidByPattern(payloads, InterfaceGuidPatterns);
        var interfaceVersion = GetInterfaceVersion(payloads, !string.IsNullOrWhiteSpace(interfaceUuid));
        var correlationId = GetCorrelationId(payloads, data);
        var clsid = GetGuid(payloads, ClsidFields) ?? GetGuidByPattern(payloads, ClsidPatterns);
        var appId = GetGuid(payloads, AppIdFields) ?? GetGuidByPattern(payloads, AppIdPatterns);
        var opnum = GetOpnum(payloads);
        if (TryParseMsrpce(payloads, data, out var pduInfo, out var pduSource))
        {
            ApplyMsrpceInfo(pduInfo, pduSource, ref interfaceUuid, ref interfaceVersion, ref opnum, data, onWarning);
        }

        var transport = ResolveTransport(payloads, data, remoteAddress, localAddress, endpoint);
        var protocolTransport = NormalizeTransport(protocolSequence);
        if (string.IsNullOrWhiteSpace(protocolTransport))
        {
            protocolTransport = NormalizeTransport(bindingString);
        }

        if (!string.IsNullOrWhiteSpace(protocolTransport))
        {
            transport = protocolTransport;
        }

        var clientPid = GetProcessId(payloads, ClientPidFields) ?? GetProcessIdByPattern(payloads, ClientPidPatterns);
        var serverPid = GetProcessId(payloads, ServerPidFields) ?? GetProcessIdByPattern(payloads, ServerPidPatterns);

        var processId = data.ProcessID;
        var processName = processCache.GetName(processId);
        var clientName = clientPid.HasValue ? processCache.GetName(clientPid.Value) : null;
        var serverName = serverPid.HasValue ? processCache.GetName(serverPid.Value) : null;

        var eventName = string.IsNullOrWhiteSpace(data.EventName) ? data.OpcodeName : data.EventName;

        return new RpcCaptureEvent
        {
            Timestamp = data.TimeStamp,
            ProviderName = data.ProviderName,
            EventId = (int)data.ID,
            EventName = eventName,
            ProcessId = processId,
            ProcessName = processName,
            Transport = transport,
            ProtocolSequence = protocolSequence,
            LocalAddress = localAddress,
            LocalPort = localPort,
            RemoteAddress = remoteAddress,
            RemotePort = remotePort,
            Endpoint = endpoint,
            BindingString = bindingString,
            InterfaceUuid = interfaceUuid,
            InterfaceVersion = interfaceVersion,
            CorrelationId = correlationId,
            OpNum = opnum,
            Clsid = clsid,
            AppId = appId,
            ClientProcessId = clientPid,
            ClientProcessName = clientName,
            ServerProcessId = serverPid,
            ServerProcessName = serverName
        };
    }

    private static string? GetGuid(Dictionary<string, object?> payloads, string[] names)
    {
        foreach (var name in names)
        {
            if (payloads.TryGetValue(name, out var value) && TryNormalizeGuid(value, out var normalized))
            {
                return normalized;
            }
        }

        return null;
    }

    private static string? GetGuidByPattern(Dictionary<string, object?> payloads, string[] tokens)
    {
        foreach (var kvp in payloads)
        {
            foreach (var token in tokens)
            {
                if (kvp.Key.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (TryNormalizeGuid(kvp.Value, out var normalized))
                    {
                        return normalized;
                    }
                }
            }
        }

        return null;
    }

    private static bool TryNormalizeGuid(object? value, out string? normalized)
    {
        normalized = null;
        if (value == null)
        {
            return false;
        }

        switch (value)
        {
            case Guid guid:
                normalized = guid.ToString("B").ToLowerInvariant();
                return true;
            case byte[] bytes when bytes.Length == 16:
                try
                {
                    normalized = new Guid(bytes).ToString("B").ToLowerInvariant();
                    return true;
                }
                catch
                {
                    return false;
                }
        }

        var text = value as string ?? value.ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (RegistryHelpers.TryNormalizeGuid(text, out var parsed))
        {
            normalized = parsed;
            return true;
        }

        return false;
    }

    private static string? GetInterfaceVersion(Dictionary<string, object?> payloads, bool hasInterface)
    {
        if (TryGetVersionFromFields(payloads, InterfaceVersionFields, out var version))
        {
            return version;
        }

        if (TryGetVersionPair(payloads, InterfaceVersionMajorFields, InterfaceVersionMinorFields, out var major, out var minor))
        {
            return FormatVersion(major, minor);
        }

        if (hasInterface && TryGetVersionPair(payloads, new[] { "MajorVersion" }, new[] { "MinorVersion" }, out major, out minor))
        {
            return FormatVersion(major, minor);
        }

        foreach (var kvp in payloads)
        {
            if (!LooksLikeInterfaceVersionKey(kvp.Key))
            {
                continue;
            }

            if (TryParseVersionText(kvp.Value, out major, out minor))
            {
                return FormatVersion(major, minor);
            }
        }

        return null;
    }

    private static bool TryGetVersionFromFields(Dictionary<string, object?> payloads, string[] names, out string? version)
    {
        version = null;
        foreach (var name in names)
        {
            if (payloads.TryGetValue(name, out var value) && TryParseVersionText(value, out var major, out var minor))
            {
                version = FormatVersion(major, minor);
                return true;
            }
        }

        return false;
    }

    private static bool TryGetVersionPair(
        Dictionary<string, object?> payloads,
        string[] majorNames,
        string[] minorNames,
        out int major,
        out int minor)
    {
        major = 0;
        minor = 0;
        var hasMajor = false;
        var hasMinor = false;

        foreach (var name in majorNames)
        {
            if (payloads.TryGetValue(name, out var value) && TryParseVersionValue(value, out var parsed))
            {
                major = parsed;
                hasMajor = true;
                break;
            }
        }

        foreach (var name in minorNames)
        {
            if (payloads.TryGetValue(name, out var value) && TryParseVersionValue(value, out var parsed))
            {
                minor = parsed;
                hasMinor = true;
                break;
            }
        }

        if (!hasMajor)
        {
            return false;
        }

        if (!hasMinor)
        {
            minor = 0;
        }

        return true;
    }

    private static bool TryParseVersionText(object? value, out int major, out int minor)
    {
        major = 0;
        minor = 0;
        if (value == null)
        {
            return false;
        }

        if (TryParseVersionValue(value, out var numeric))
        {
            major = numeric;
            minor = 0;
            return true;
        }

        var text = value as string ?? value.ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var tokens = text.Split(new[] { '.', ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        if (!int.TryParse(tokens[0].Trim(), out major) || major < 0)
        {
            return false;
        }

        if (tokens.Length > 1 && int.TryParse(tokens[1].Trim(), out var parsedMinor) && parsedMinor >= 0)
        {
            minor = parsedMinor;
        }
        else
        {
            minor = 0;
        }

        return true;
    }

    private static bool TryParseVersionValue(object? value, out int version)
    {
        version = 0;
        if (value == null)
        {
            return false;
        }

        switch (value)
        {
            case byte b:
                version = b;
                return true;
            case sbyte sb when sb >= 0:
                version = sb;
                return true;
            case short s when s >= 0:
                version = s;
                return true;
            case ushort us:
                version = us;
                return true;
            case int i when i >= 0:
                version = i;
                return true;
            case uint ui when ui <= int.MaxValue:
                version = (int)ui;
                return true;
            case long l when l >= 0 && l <= int.MaxValue:
                version = (int)l;
                return true;
            case ulong ul when ul <= int.MaxValue:
                version = (int)ul;
                return true;
            case string text when int.TryParse(text.Trim(), out var parsed) && parsed >= 0:
                version = parsed;
                return true;
        }

        return false;
    }

    private static string FormatVersion(int major, int minor)
    {
        return $"{major}.{minor}";
    }

    private static bool LooksLikeInterfaceVersionKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (key.IndexOf("version", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        return key.IndexOf("interface", StringComparison.OrdinalIgnoreCase) >= 0 ||
               key.StartsWith("if", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetCorrelationId(Dictionary<string, object?> payloads, TraceEvent data)
    {
        foreach (var name in CorrelationIdFields)
        {
            if (payloads.TryGetValue(name, out var value) && TryNormalizeCorrelationId(value, out var normalized))
            {
                return normalized;
            }
        }

        foreach (var kvp in payloads)
        {
            if (!MatchesCorrelationPattern(kvp.Key))
            {
                continue;
            }

            if (TryNormalizeCorrelationId(kvp.Value, out var normalized))
            {
                return normalized;
            }
        }

        if (data.ActivityID != Guid.Empty)
        {
            return data.ActivityID.ToString("B").ToLowerInvariant();
        }

        if (data.RelatedActivityID != Guid.Empty)
        {
            return data.RelatedActivityID.ToString("B").ToLowerInvariant();
        }

        return null;
    }

    private static bool TryNormalizeCorrelationId(object? value, out string? normalized)
    {
        if (TryNormalizeGuid(value, out normalized))
        {
            return true;
        }

        normalized = null;
        if (value == null)
        {
            return false;
        }

        var text = value as string ?? value.ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        normalized = text.Trim();
        return true;
    }

    private static bool MatchesCorrelationPattern(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (key.IndexOf("correlation", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }

        var hasActivity = key.IndexOf("activity", StringComparison.OrdinalIgnoreCase) >= 0;
        var hasCall = key.IndexOf("call", StringComparison.OrdinalIgnoreCase) >= 0;
        var hasId = key.IndexOf("id", StringComparison.OrdinalIgnoreCase) >= 0;
        return hasId && (hasActivity || hasCall);
    }

    private static string? GetEndpoint(Dictionary<string, object?> payloads)
    {
        foreach (var name in EndpointFields)
        {
            if (payloads.TryGetValue(name, out var value) && value is string text)
            {
                var normalized = NormalizeEndpoint(text);
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    return normalized;
                }
            }
        }

        foreach (var kvp in payloads)
        {
            foreach (var token in EndpointPatterns)
            {
                if (kvp.Key.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0 && kvp.Value is string text)
                {
                    var normalized = NormalizeEndpoint(text);
                    if (!string.IsNullOrWhiteSpace(normalized))
                    {
                        return normalized;
                    }
                }
            }
        }

        return null;
    }

    private static string? NormalizeEndpoint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > 1 && trimmed.StartsWith("\"", StringComparison.Ordinal) && trimmed.EndsWith("\"", StringComparison.Ordinal))
        {
            trimmed = trimmed[1..^1].Trim();
        }

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        if (trimmed.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith(@"\\?\pipe\", StringComparison.OrdinalIgnoreCase))
        {
            var index = trimmed.IndexOf(@"\pipe\", StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
            {
                return @"\pipe\" + trimmed[(index + 6)..];
            }
        }

        if (trimmed.StartsWith(@"\pipe\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\pipe\" + trimmed[6..];
        }

        if (trimmed.StartsWith("pipe\\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\pipe\" + trimmed[5..];
        }

        if (trimmed.StartsWith(@"\rpc control\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\RPC Control\" + trimmed[13..];
        }

        if (trimmed.StartsWith("rpc control\\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\RPC Control\" + trimmed[12..];
        }

        return trimmed;
    }

    private static string? GetAddress(Dictionary<string, object?> payloads, string[] names)
    {
        foreach (var name in names)
        {
            if (payloads.TryGetValue(name, out var value))
            {
                var normalized = NormalizeAddress(value);
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    return normalized;
                }
            }
        }

        return null;
    }

    private static string? NormalizeAddress(object? value)
    {
        if (value == null)
        {
            return null;
        }

        if (value is string text)
        {
            var trimmed = text.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return null;
            }

            if (string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "(null)", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "n/a", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return trimmed;
        }

        if (value is IPAddress ip)
        {
            return ip.ToString();
        }

        if (value is byte[] bytes)
        {
            try
            {
                return new IPAddress(bytes).ToString();
            }
            catch
            {
                return null;
            }
        }

        return value.ToString();
    }

    private static void ApplyStringBinding(
        string? binding,
        ref string? remoteAddress,
        ref int? remotePort,
        ref string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(binding))
        {
            return;
        }

        if (!TryParseStringBinding(binding, out var host, out var parsedEndpoint, out var port))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(remoteAddress) && !string.IsNullOrWhiteSpace(host))
        {
            remoteAddress = host;
        }

        if (remotePort == null && port.HasValue)
        {
            remotePort = port.Value;
        }

        if (string.IsNullOrWhiteSpace(endpoint) && !string.IsNullOrWhiteSpace(parsedEndpoint))
        {
            endpoint = parsedEndpoint;
        }
    }

    private static string? GetBindingString(Dictionary<string, object?> payloads)
    {
        foreach (var name in BindingFields)
        {
            if (payloads.TryGetValue(name, out var value) && value is string text && !string.IsNullOrWhiteSpace(text))
            {
                var trimmed = text.Trim();
                if (LooksLikeBinding(trimmed) ||
                    string.Equals(name, "StringBinding", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "BindingString", StringComparison.OrdinalIgnoreCase))
                {
                    return trimmed;
                }
            }
        }

        foreach (var value in payloads.Values)
        {
            if (value is string text && LooksLikeBinding(text))
            {
                return text.Trim();
            }
        }

        return null;
    }

    private static bool TryParseStringBinding(string binding, out string? host, out string? endpoint, out int? port)
    {
        host = null;
        endpoint = null;
        port = null;

        if (string.IsNullOrWhiteSpace(binding))
        {
            return false;
        }

        var trimmed = binding.Trim();
        var colonIndex = trimmed.IndexOf(':');
        if (colonIndex < 0 || colonIndex == trimmed.Length - 1)
        {
            return false;
        }

        var rest = trimmed[(colonIndex + 1)..];
        var bracketStart = rest.IndexOf('[');
        var bracketEnd = rest.LastIndexOf(']');
        if (bracketStart < 0 || bracketEnd <= bracketStart)
        {
            return false;
        }

        var hostPart = rest[..bracketStart].Trim();
        if (!string.IsNullOrWhiteSpace(hostPart))
        {
            host = hostPart.TrimStart('\\');
        }

        var endpointPart = rest.Substring(bracketStart + 1, bracketEnd - bracketStart - 1).Trim();
        if (!string.IsNullOrWhiteSpace(endpointPart))
        {
            endpoint = NormalizeEndpoint(endpointPart);
            if (int.TryParse(endpointPart, out var parsedPort))
            {
                port = parsedPort;
            }
        }

        return true;
    }

    private static string? GetProtocolSequence(Dictionary<string, object?> payloads, string? bindingString)
    {
        var candidate = GetFirstString(payloads, ProtocolSequenceFields);
        if (!string.IsNullOrWhiteSpace(candidate))
        {
            return NormalizeProtocolSequence(candidate);
        }

        if (!string.IsNullOrWhiteSpace(bindingString))
        {
            var extracted = ExtractProtocolSequence(bindingString);
            if (!string.IsNullOrWhiteSpace(extracted))
            {
                return NormalizeProtocolSequence(extracted);
            }
        }

        return null;
    }

    private static string? NormalizeProtocolSequence(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return raw.Trim();
    }

    private static string? ExtractProtocolSequence(string binding)
    {
        if (string.IsNullOrWhiteSpace(binding))
        {
            return null;
        }

        var trimmed = binding.Trim();
        var colonIndex = trimmed.IndexOf(':');
        var candidate = colonIndex > 0 ? trimmed[..colonIndex] : trimmed;
        return string.IsNullOrWhiteSpace(candidate) ? null : candidate.Trim();
    }

    private static bool LooksLikeBinding(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        return trimmed.IndexOf("ncacn_", StringComparison.OrdinalIgnoreCase) >= 0 ||
               trimmed.IndexOf("ncadg_", StringComparison.OrdinalIgnoreCase) >= 0 ||
               trimmed.IndexOf("ncalrpc", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool TryExtractUncHost(string path, out string? host, out string? pipe)
    {
        host = null;
        pipe = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = @"\\" + trimmed.Substring(8);
        }
        else if (trimmed.StartsWith(@"\??\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = @"\\" + trimmed.Substring(7);
        }

        if (!trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = trimmed.TrimStart('\\').Split('\\', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        host = parts[0];
        if (parts.Length >= 2)
        {
            pipe = @"\" + parts[1];
            if (parts.Length == 3)
            {
                pipe += @"\" + parts[2];
            }
        }

        return !string.IsNullOrWhiteSpace(host);
    }

    private static int? GetPort(Dictionary<string, object?> payloads, string[] names)
    {
        foreach (var name in names)
        {
            if (payloads.TryGetValue(name, out var value) && TryParsePort(value, out var port))
            {
                return port;
            }
        }

        return null;
    }

    private static bool TryParsePort(object? value, out int port)
    {
        port = 0;
        if (value == null)
        {
            return false;
        }

        switch (value)
        {
            case byte b:
                port = b;
                return true;
            case ushort us:
                port = us;
                return true;
            case short s when s >= 0:
                port = s;
                return true;
            case int i when i >= 0 && i <= 65535:
                port = i;
                return true;
            case uint ui when ui <= 65535:
                port = (int)ui;
                return true;
            case long l when l >= 0 && l <= 65535:
                port = (int)l;
                return true;
            case string text when int.TryParse(text, out var parsed) && parsed >= 0 && parsed <= 65535:
                port = parsed;
                return true;
        }

        return false;
    }

    private static int? GetOpnum(Dictionary<string, object?> payloads)
    {
        foreach (var name in OpnumFields)
        {
            if (payloads.TryGetValue(name, out var value) && TryParseOpnum(value, out var opnum))
            {
                return opnum;
            }
        }

        foreach (var kvp in payloads)
        {
            if (!MatchesOpnumPattern(kvp.Key))
            {
                continue;
            }

            if (TryParseOpnum(kvp.Value, out var opnum))
            {
                return opnum;
            }
        }

        return null;
    }

    private static bool MatchesOpnumPattern(string key)
    {
        if (key.IndexOf("process", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return false;
        }

        foreach (var token in OpnumPatterns)
        {
            if (key.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParseOpnum(object? value, out int opnum)
    {
        opnum = 0;
        if (value == null)
        {
            return false;
        }

        switch (value)
        {
            case byte b:
                opnum = b;
                return true;
            case ushort us:
                opnum = us;
                return true;
            case short s when s >= 0:
                opnum = s;
                return true;
            case int i when i >= 0:
                opnum = i;
                return true;
            case uint ui when ui <= int.MaxValue:
                opnum = (int)ui;
                return true;
            case long l when l >= 0 && l <= int.MaxValue:
                opnum = (int)l;
                return true;
            case ulong ul when ul <= int.MaxValue:
                opnum = (int)ul;
                return true;
            case string text when int.TryParse(text, out var parsed) && parsed >= 0:
                opnum = parsed;
                return true;
        }

        return false;
    }

    private static bool TryParseMsrpce(
        Dictionary<string, object?> payloads,
        TraceEvent data,
        out RpcPduInfo info,
        out string? source)
    {
        info = default;
        source = null;

        foreach (var kvp in payloads)
        {
            if (!TryExtractBytes(kvp.Value, out var bytes))
            {
                continue;
            }

            if (MsRpceParser.TryParse(bytes, out info))
            {
                source = $"payload:{kvp.Key}";
                return true;
            }
        }

        if (IsPacketEvent(data))
        {
            var bytes = TryGetEventData(data);
            if (bytes != null && bytes.Length > 0 && MsRpceParser.TryParse(bytes, out info))
            {
                source = "event_data";
                return true;
            }
        }

        return false;
    }

    private static void ApplyMsrpceInfo(
        RpcPduInfo info,
        string? source,
        ref string? interfaceUuid,
        ref string? interfaceVersion,
        ref int? opnum,
        TraceEvent data,
        Action<string>? onWarning)
    {
        if (!string.IsNullOrWhiteSpace(info.InterfaceUuid))
        {
            if (!string.IsNullOrWhiteSpace(interfaceUuid) &&
                !string.Equals(interfaceUuid, info.InterfaceUuid, StringComparison.OrdinalIgnoreCase))
            {
                LogMsrpceMismatch("interface_uuid", interfaceUuid, info.InterfaceUuid, source, data, info, onWarning);
            }

            if (string.IsNullOrWhiteSpace(interfaceUuid))
            {
                interfaceUuid = info.InterfaceUuid;
            }
        }

        if (!string.IsNullOrWhiteSpace(info.InterfaceVersion))
        {
            if (!string.IsNullOrWhiteSpace(interfaceVersion) &&
                !string.Equals(interfaceVersion, info.InterfaceVersion, StringComparison.OrdinalIgnoreCase))
            {
                LogMsrpceMismatch("interface_version", interfaceVersion, info.InterfaceVersion, source, data, info, onWarning);
            }

            if (string.IsNullOrWhiteSpace(interfaceVersion))
            {
                interfaceVersion = info.InterfaceVersion;
            }
        }

        if (info.OpNum.HasValue)
        {
            if (opnum.HasValue && opnum.Value != info.OpNum.Value)
            {
                LogMsrpceMismatch("opnum", opnum.Value.ToString(), info.OpNum.Value.ToString(), source, data, info, onWarning);
            }

            if (!opnum.HasValue)
            {
                opnum = info.OpNum;
            }
        }
    }

    private static void LogMsrpceMismatch(
        string field,
        string? etwValue,
        string? parsedValue,
        string? source,
        TraceEvent data,
        RpcPduInfo info,
        Action<string>? onWarning)
    {
        if (onWarning == null)
        {
            return;
        }

        var eventName = string.IsNullOrWhiteSpace(data.EventName) ? data.OpcodeName : data.EventName;
        var key = $"{field}|{etwValue}|{parsedValue}|{info.Type}|{info.CallId}|{data.ProviderName}|{data.ID}|{eventName}";

        lock (MsRpceMismatchLock)
        {
            if (MsRpceMismatchCount >= MaxMsrpceMismatchLogs)
            {
                return;
            }

            if (!MsRpceMismatchKeys.Add(key))
            {
                return;
            }

            MsRpceMismatchCount++;
        }

        var sourceLabel = string.IsNullOrWhiteSpace(source) ? "unknown" : source;
        onWarning($"MS-RPCE mismatch ({field}) [{sourceLabel}] pdu={info.Type} callId={info.CallId}: etw={etwValue ?? "null"} parsed={parsedValue ?? "null"} provider={data.ProviderName} eventId={(int)data.ID} event={eventName} pid={data.ProcessID}");
    }

    private static bool IsPacketEvent(TraceEvent data)
    {
        if ((int)data.ID is 10 or 11)
        {
            return true;
        }

        var name = string.IsNullOrWhiteSpace(data.EventName) ? data.OpcodeName : data.EventName;
        return !string.IsNullOrWhiteSpace(name) &&
               name.IndexOf("packet", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static byte[]? TryGetEventData(TraceEvent data)
    {
        try
        {
            if (data.EventDataLength <= 0)
            {
                return null;
            }

            return data.EventData();
        }
        catch
        {
            return null;
        }
    }

    private static bool TryExtractBytes(object? value, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (value == null)
        {
            return false;
        }

        switch (value)
        {
            case byte[] arr:
                if (arr.Length == 0)
                {
                    return false;
                }

                bytes = arr;
                return true;
            case ReadOnlyMemory<byte> memory:
                if (memory.Length == 0)
                {
                    return false;
                }

                bytes = memory.ToArray();
                return true;
            case ArraySegment<byte> segment:
                if (segment.Count == 0 || segment.Array == null)
                {
                    return false;
                }

                bytes = segment.AsSpan().ToArray();
                return true;
            case IEnumerable<byte> sequence:
                bytes = sequence as byte[] ?? sequence.ToArray();
                return bytes.Length > 0;
            case string text when TryParseHexString(text, out var parsed):
                bytes = parsed;
                return bytes.Length > 0;
        }

        return false;
    }

    private static bool TryParseHexString(string text, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length < 8)
        {
            return false;
        }

        var builder = new StringBuilder(trimmed.Length);
        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (ch == '-' || ch == ':' || ch == ' ')
            {
                continue;
            }

            if (ch == '0' && i + 1 < trimmed.Length &&
                (trimmed[i + 1] == 'x' || trimmed[i + 1] == 'X'))
            {
                i++;
                continue;
            }

            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }

            builder.Append(ch);
        }

        if (builder.Length < 8 || builder.Length % 2 != 0)
        {
            return false;
        }

        var hex = builder.ToString();
        bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            var slice = hex.Substring(i * 2, 2);
            bytes[i] = Convert.ToByte(slice, 16);
        }

        return true;
    }

    private static int? GetProcessId(Dictionary<string, object?> payloads, string[] names)
    {
        foreach (var name in names)
        {
            if (payloads.TryGetValue(name, out var value) && TryParsePid(value, out var pid))
            {
                return pid;
            }
        }

        return null;
    }

    private static int? GetProcessIdByPattern(Dictionary<string, object?> payloads, string[] tokens)
    {
        foreach (var kvp in payloads)
        {
            var key = kvp.Key;
            var matched = true;
            foreach (var token in tokens)
            {
                if (key.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    matched = false;
                    break;
                }
            }

            if (!matched)
            {
                continue;
            }

            if (TryParsePid(kvp.Value, out var pid))
            {
                return pid;
            }
        }

        return null;
    }

    private static bool TryParsePid(object? value, out int pid)
    {
        pid = 0;
        if (value == null)
        {
            return false;
        }

        switch (value)
        {
            case int i when i > 0:
                pid = i;
                return true;
            case uint ui when ui > 0 && ui <= int.MaxValue:
                pid = (int)ui;
                return true;
            case long l when l > 0 && l <= int.MaxValue:
                pid = (int)l;
                return true;
            case ulong ul when ul > 0 && ul <= int.MaxValue:
                pid = (int)ul;
                return true;
            case short s when s > 0:
                pid = s;
                return true;
            case ushort us when us > 0:
                pid = us;
                return true;
            case string text when int.TryParse(text, out var parsed) && parsed > 0:
                pid = parsed;
                return true;
        }

        return false;
    }

    private static string? ResolveTransport(
        Dictionary<string, object?> payloads,
        TraceEvent data,
        string? remoteAddress,
        string? localAddress,
        string? endpoint)
    {
        var candidate = GetFirstString(payloads, TransportFields);
        var normalized = NormalizeTransport(candidate);
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            return normalized;
        }

        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            normalized = NormalizeTransport(endpoint);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }
        }

        foreach (var value in payloads.Values)
        {
            if (value is string text)
            {
                normalized = NormalizeTransport(text);
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    return normalized;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(data.EventName))
        {
            normalized = NormalizeTransport(data.EventName);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }
        }

        if (!string.IsNullOrWhiteSpace(remoteAddress))
        {
            return "tcp";
        }

        if (!string.IsNullOrWhiteSpace(localAddress))
        {
            return "lpc";
        }

        return null;
    }

    private static string? GetFirstString(Dictionary<string, object?> payloads, string[] names)
    {
        foreach (var name in names)
        {
            if (payloads.TryGetValue(name, out var value) && value is string text)
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Trim();
                }
            }
        }

        return null;
    }

    private static string? NormalizeTransport(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var value = raw.Trim().ToLowerInvariant();
        if (value.Contains("ncacn_ip_tcp") || value.Contains("ip_tcp") || value.Contains("tcp"))
        {
            return "tcp";
        }

        if (value.Contains("ncacn_np") || value.Contains("namedpipe") || value.Contains("\\pipe\\"))
        {
            return "np";
        }

        if (value.Contains("ncalrpc") || value.Contains("lrpc") || value.Contains("lpc") || value.Contains("rpc control"))
        {
            return "lpc";
        }

        return null;
    }
}

internal static class RpcEventFilters
{
    public static bool Passes(Options options, RpcCaptureEvent evt)
    {
        if (options.RemoteOnly)
        {
            if (string.Equals(evt.Transport, "np", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(evt.Transport, "lpc", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(evt.RemoteAddress) && evt.RemotePort == null)
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(options.TransportFilter) &&
            !string.Equals(evt.Transport, options.TransportFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(options.IpFilter) &&
            !string.Equals(evt.RemoteAddress, options.IpFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(options.ProcessFilter) &&
            !MatchesProcessFilter(options.ProcessFilter, evt))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(options.InterfaceFilter) &&
            !string.Equals(evt.InterfaceUuid, options.InterfaceFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(options.MethodFilter) &&
            !MatchesMethodFilter(options.MethodFilter, evt))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(options.BindingFilter) &&
            !MatchesBindingFilter(options.BindingFilter, evt))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesProcessFilter(string filter, RpcCaptureEvent evt)
    {
        var trimmed = filter.Trim();
        if (int.TryParse(trimmed, out var pid))
        {
            return evt.ProcessId == pid;
        }

        if (string.IsNullOrWhiteSpace(evt.ProcessName))
        {
            return false;
        }

        var normalizedFilter = trimmed;
        if (normalizedFilter.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            normalizedFilter = normalizedFilter[..^4];
        }

        var processName = evt.ProcessName;
        var normalizedProcessName = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

        return string.Equals(normalizedProcessName, normalizedFilter, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(processName, trimmed, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesMethodFilter(string filter, RpcCaptureEvent evt)
    {
        var trimmed = filter.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return true;
        }

        if (TryParseOpnumFilter(trimmed, out var opnum))
        {
            return evt.OpNum.HasValue && evt.OpNum.Value == opnum;
        }

        if (!string.IsNullOrWhiteSpace(evt.MethodName) &&
            evt.MethodName.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }

        return false;
    }

    private static bool TryParseOpnumFilter(string value, out int opnum)
    {
        opnum = 0;
        if (int.TryParse(value, out opnum))
        {
            return true;
        }

        if (value.StartsWith("opnum", StringComparison.OrdinalIgnoreCase))
        {
            var tail = value.Substring(5).Trim().TrimStart(':', '=');
            return int.TryParse(tail, out opnum);
        }

        return false;
    }

    private static bool MatchesBindingFilter(string filter, RpcCaptureEvent evt)
    {
        var trimmed = filter.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(evt.BindingString) &&
            evt.BindingString.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(evt.ProtocolSequence) &&
            evt.ProtocolSequence.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(evt.Transport) &&
            string.Equals(evt.Transport, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }
}

internal enum NoiseFilterResult
{
    Pass,
    ServiceFiltered,
    RateLimited,
    Sampled
}

internal sealed class RpcNoiseFilter
{
    private readonly Options _options;
    private readonly ServiceNameCache? _serviceCache;
    private readonly RateLimiter? _rateLimiter;
    private long _sampleCounter;

    public RpcNoiseFilter(Options options)
    {
        _options = options;
        if (options.AllowServices.Count > 0 || options.DenyServices.Count > 0)
        {
            _serviceCache = new ServiceNameCache();
        }

        if (options.RateLimitPerSecond.HasValue && options.RateLimitPerSecond.Value > 0)
        {
            _rateLimiter = new RateLimiter(options.RateLimitPerSecond.Value);
        }
    }

    public NoiseFilterResult Evaluate(RpcCaptureEvent evt)
    {
        if (_serviceCache != null)
        {
            var primary = _serviceCache.GetServices(evt.ProcessId);
            var client = evt.ClientProcessId.HasValue ? _serviceCache.GetServices(evt.ClientProcessId.Value) : Array.Empty<string>();
            var server = evt.ServerProcessId.HasValue ? _serviceCache.GetServices(evt.ServerProcessId.Value) : Array.Empty<string>();

            evt.Services = primary.Count > 0 ? new List<string>(primary) : null;
            evt.ClientServices = client.Count > 0 ? new List<string>(client) : null;
            evt.ServerServices = server.Count > 0 ? new List<string>(server) : null;

            var merged = MergeServices(primary, client, server);
            if (_options.AllowServices.Count > 0 && !MatchesAny(merged, _options.AllowServices))
            {
                return NoiseFilterResult.ServiceFiltered;
            }

            if (_options.DenyServices.Count > 0 && MatchesAny(merged, _options.DenyServices))
            {
                return NoiseFilterResult.ServiceFiltered;
            }
        }

        if (_rateLimiter != null && !_rateLimiter.Allow(evt))
        {
            return NoiseFilterResult.RateLimited;
        }

        if (_options.SampleEvery.HasValue && _options.SampleEvery.Value > 1)
        {
            var current = Interlocked.Increment(ref _sampleCounter);
            if (current % _options.SampleEvery.Value != 0)
            {
                return NoiseFilterResult.Sampled;
            }
        }

        return NoiseFilterResult.Pass;
    }

    private static List<string> MergeServices(params IReadOnlyList<string>[] lists)
    {
        var merged = new List<string>();
        foreach (var list in lists)
        {
            foreach (var service in list)
            {
                if (!ContainsIgnoreCase(merged, service))
                {
                    merged.Add(service);
                }
            }
        }

        return merged;
    }

    private static bool MatchesAny(IReadOnlyList<string> services, IReadOnlyList<string> filters)
    {
        foreach (var filter in filters)
        {
            foreach (var service in services)
            {
                if (string.Equals(service, filter, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ContainsIgnoreCase(List<string> list, string value)
    {
        foreach (var entry in list)
        {
            if (string.Equals(entry, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

internal static class RpcEventEnricher
{
    private static readonly TypeLibMethodResolver MethodResolver = new();

    public static void Enrich(RpcCaptureEvent evt, InventoryBridge? inventory)
    {
        if (inventory == null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(evt.InterfaceUuid))
        {
            var iface = inventory.ResolveInterface(evt.InterfaceUuid);
            if (iface != null)
            {
                evt.InterfaceName = iface.Name;
                evt.ProxyStubClsid = iface.ProxyStubClsid;
                evt.ProxyStubClsid32 = iface.ProxyStubClsid32;
                evt.TypeLibGuid = iface.TypeLibGuid;
                evt.TypeLibVersion = iface.TypeLibVer;
            }
        }

        if (evt.OpNum.HasValue && !string.IsNullOrWhiteSpace(evt.InterfaceUuid))
        {
            var methodName = MethodResolver.Resolve(
                evt.InterfaceUuid,
                evt.OpNum.Value,
                evt.TypeLibGuid,
                evt.TypeLibVersion,
                inventory);

            if (!string.IsNullOrWhiteSpace(methodName))
            {
                evt.MethodName = methodName;
            }
        }

        if (!string.IsNullOrWhiteSpace(evt.Clsid))
        {
            var clsid = inventory.ResolveClsid(evt.Clsid);
            if (clsid != null)
            {
                evt.ClsidName = ResolveClsidName(clsid);
                if (string.IsNullOrWhiteSpace(evt.AppId))
                {
                    evt.AppId = clsid.AppId;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(evt.AppId))
        {
            var appId = inventory.ResolveAppId(evt.AppId);
            if (appId != null)
            {
                evt.AppIdName = ResolveAppIdName(appId);
            }
        }
    }

    private static string? ResolveClsidName(ClsidEntry entry)
    {
        return FirstNonEmpty(entry.Name, entry.ProgId, entry.VersionIndependentProgId);
    }

    private static string? ResolveAppIdName(AppIdEntry entry)
    {
        return FirstNonEmpty(entry.Name, entry.LocalService);
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }
}

internal sealed class RateLimiter
{
    private readonly int _limit;
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _window = TimeSpan.FromSeconds(1);
    private readonly TimeSpan _ttl = TimeSpan.FromMinutes(2);
    private DateTimeOffset _nextCleanup = DateTimeOffset.MinValue;

    public RateLimiter(int limit)
    {
        _limit = limit;
    }

    public bool Allow(RpcCaptureEvent evt)
    {
        if (_limit <= 0)
        {
            return true;
        }

        var key = BuildKey(evt);
        var now = DateTimeOffset.UtcNow;

        if (!_buckets.TryGetValue(key, out var bucket) || now - bucket.WindowStart >= _window)
        {
            bucket = new Bucket(now, 0, now);
        }

        bucket = bucket with { Count = bucket.Count + 1, LastSeen = now };
        _buckets[key] = bucket;

        if (now >= _nextCleanup)
        {
            Cleanup(now);
            _nextCleanup = now.AddSeconds(30);
        }

        return bucket.Count <= _limit;
    }

    private string BuildKey(RpcCaptureEvent evt)
    {
        var processKey = evt.ProcessName ?? $"pid:{evt.ProcessId}";
        if (evt.ProcessId > 0)
        {
            processKey = $"{processKey} (PID {evt.ProcessId})";
        }

        var transport = evt.Transport ?? "unknown";
        return $"{processKey}|{transport}";
    }

    private void Cleanup(DateTimeOffset now)
    {
        var expired = new List<string>();
        foreach (var kvp in _buckets)
        {
            if (now - kvp.Value.LastSeen > _ttl)
            {
                expired.Add(kvp.Key);
            }
        }

        foreach (var key in expired)
        {
            _buckets.Remove(key);
        }
    }

    private readonly record struct Bucket(DateTimeOffset WindowStart, int Count, DateTimeOffset LastSeen);
}

internal sealed class ServiceNameCache
{
    private readonly TimeSpan _ttl = TimeSpan.FromSeconds(30);
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private Dictionary<int, List<string>> _pidToServices = new();

    public IReadOnlyList<string> GetServices(int pid)
    {
        if (pid <= 0)
        {
            return Array.Empty<string>();
        }

        RefreshIfNeeded();
        return _pidToServices.TryGetValue(pid, out var list) ? list : Array.Empty<string>();
    }

    private void RefreshIfNeeded()
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastRefresh < _ttl)
        {
            return;
        }

        _pidToServices = QueryServices();
        _lastRefresh = now;
    }

    private static Dictionary<int, List<string>> QueryServices()
    {
        var map = new Dictionary<int, List<string>>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, ProcessId FROM Win32_Service WHERE ProcessId > 0");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (!int.TryParse(obj["ProcessId"]?.ToString(), out var pid) || pid <= 0)
                {
                    continue;
                }

                if (!map.TryGetValue(pid, out var list))
                {
                    list = new List<string>();
                    map[pid] = list;
                }

                if (!ContainsIgnoreCase(list, name))
                {
                    list.Add(name);
                }
            }
        }
        catch
        {
            return map;
        }

        return map;
    }

    private static bool ContainsIgnoreCase(List<string> list, string value)
    {
        foreach (var entry in list)
        {
            if (string.Equals(entry, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

public sealed class TopTalkers
{
    private readonly TimeSpan _window;
    private readonly Queue<WindowEntry> _entries = new();
    private readonly Dictionary<string, int> _byMachine = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _byProcess = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _byInterface = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _byTransport = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _byTuple = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _byCorrelation = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CallDetail> _correlationDetails = new(StringComparer.OrdinalIgnoreCase);

    public TopTalkers(TimeSpan window)
    {
        _window = window;
    }

    public TimeSpan Window => _window;

    public void Add(RpcCaptureEvent evt)
    {
        var timestamp = evt.Timestamp;
        var machineKey = BuildMachineKey(evt);
        var processKey = BuildProcessKey(evt);
        var interfaceKey = BuildInterfaceKey(evt);
        var transportKey = evt.Transport ?? "unknown";
        var tupleKey = $"{machineKey} | {processKey} | {interfaceKey} | {transportKey}";
        var correlationKey = string.IsNullOrWhiteSpace(evt.CorrelationId) ? null : evt.CorrelationId;

        _entries.Enqueue(new WindowEntry(timestamp, machineKey, processKey, interfaceKey, transportKey, tupleKey, correlationKey));

        Increment(_byMachine, machineKey);
        Increment(_byProcess, processKey);
        Increment(_byInterface, interfaceKey);
        Increment(_byTransport, transportKey);
        Increment(_byTuple, tupleKey);
        if (!string.IsNullOrWhiteSpace(correlationKey))
        {
            Increment(_byCorrelation, correlationKey);
            UpdateCorrelationDetails(correlationKey, evt);
        }

        EvictOld(timestamp);
    }

    public IReadOnlyList<KeyValuePair<string, int>> TopMachines(int take) => Top(_byMachine, take);
    public IReadOnlyList<KeyValuePair<string, int>> TopProcesses(int take) => Top(_byProcess, take);
    public IReadOnlyList<KeyValuePair<string, int>> TopInterfaces(int take) => Top(_byInterface, take);
    public IReadOnlyList<KeyValuePair<string, int>> TopTransports(int take) => Top(_byTransport, take);
    public IReadOnlyList<KeyValuePair<string, int>> TopTuples(int take) => Top(_byTuple, take);
    public IReadOnlyList<CallSummary> TopCalls(int take) => TopCallsInternal(take);

    private void EvictOld(DateTimeOffset now)
    {
        var cutoff = now - _window;
        while (_entries.Count > 0 && _entries.Peek().Timestamp < cutoff)
        {
            var entry = _entries.Dequeue();
            Decrement(_byMachine, entry.Machine);
            Decrement(_byProcess, entry.Process);
            Decrement(_byInterface, entry.Interface);
            Decrement(_byTransport, entry.Transport);
            Decrement(_byTuple, entry.Tuple);
            if (!string.IsNullOrWhiteSpace(entry.Correlation))
            {
                if (_byCorrelation.TryGetValue(entry.Correlation, out var count))
                {
                    if (count <= 1)
                    {
                        _byCorrelation.Remove(entry.Correlation);
                        _correlationDetails.Remove(entry.Correlation);
                    }
                    else
                    {
                        _byCorrelation[entry.Correlation] = count - 1;
                    }
                }
            }
        }
    }

    private static string BuildMachineKey(RpcCaptureEvent evt)
    {
        if (!string.IsNullOrWhiteSpace(evt.RemoteAddress))
        {
            return evt.RemoteAddress!;
        }

        return "local";
    }

    private static string BuildProcessKey(RpcCaptureEvent evt)
    {
        var processKey = evt.ProcessName ?? $"pid:{evt.ProcessId}";
        if (evt.ProcessId > 0)
        {
            processKey = $"{processKey} (PID {evt.ProcessId})";
        }

        return processKey;
    }

    private static string BuildInterfaceKey(RpcCaptureEvent evt)
    {
        if (string.IsNullOrWhiteSpace(evt.InterfaceUuid))
        {
            return "none";
        }

        var versionSuffix = string.IsNullOrWhiteSpace(evt.InterfaceVersion) ? "" : $" v{evt.InterfaceVersion}";
        if (!string.IsNullOrWhiteSpace(evt.InterfaceName))
        {
            return $"{evt.InterfaceUuid}{versionSuffix} {evt.InterfaceName}";
        }

        return $"{evt.InterfaceUuid}{versionSuffix}";
    }

    private static void Increment(Dictionary<string, int> map, string key)
    {
        if (map.TryGetValue(key, out var count))
        {
            map[key] = count + 1;
        }
        else
        {
            map[key] = 1;
        }
    }

    private static void Decrement(Dictionary<string, int> map, string key)
    {
        if (!map.TryGetValue(key, out var count))
        {
            return;
        }

        if (count <= 1)
        {
            map.Remove(key);
        }
        else
        {
            map[key] = count - 1;
        }
    }

    private static IReadOnlyList<KeyValuePair<string, int>> Top(Dictionary<string, int> map, int take)
    {
        return map
            .OrderByDescending(kvp => kvp.Value)
            .ThenBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .ToList();
    }

    private IReadOnlyList<CallSummary> TopCallsInternal(int take)
    {
        if (_byCorrelation.Count == 0)
        {
            return Array.Empty<CallSummary>();
        }

        return _byCorrelation
            .OrderByDescending(kvp => kvp.Value)
            .ThenBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .Select(kvp => BuildCallSummary(kvp.Key, kvp.Value))
            .ToList();
    }

    private CallSummary BuildCallSummary(string correlationId, int count)
    {
        if (!_correlationDetails.TryGetValue(correlationId, out var detail))
        {
            return new CallSummary(correlationId, count, null, null, null, null, null, null, null, null, null, null, null);
        }

        return new CallSummary(
            correlationId,
            count,
            detail.ClientPid,
            detail.ClientProcessName,
            detail.ServerPid,
            detail.ServerProcessName,
            detail.Interface,
            detail.InterfaceName,
            detail.InterfaceVersion,
            detail.OpNum,
            detail.MethodName,
            detail.Transport,
            detail.Endpoint);
    }

    private void UpdateCorrelationDetails(string correlationId, RpcCaptureEvent evt)
    {
        if (!_correlationDetails.TryGetValue(correlationId, out var detail))
        {
            detail = new CallDetail
            {
                FirstSeen = evt.Timestamp,
                LastSeen = evt.Timestamp
            };
            _correlationDetails[correlationId] = detail;
        }
        else if (evt.Timestamp > detail.LastSeen)
        {
            detail.LastSeen = evt.Timestamp;
        }

        if (!detail.ClientPid.HasValue && evt.ClientProcessId.HasValue)
        {
            detail.ClientPid = evt.ClientProcessId;
            detail.ClientProcessName = evt.ClientProcessName;
        }

        if (!detail.ServerPid.HasValue && evt.ServerProcessId.HasValue)
        {
            detail.ServerPid = evt.ServerProcessId;
            detail.ServerProcessName = evt.ServerProcessName;
        }

        if (string.IsNullOrWhiteSpace(detail.Interface) && !string.IsNullOrWhiteSpace(evt.InterfaceUuid))
        {
            detail.Interface = evt.InterfaceUuid;
            detail.InterfaceName = evt.InterfaceName;
            detail.InterfaceVersion = evt.InterfaceVersion;
        }

        if (!detail.OpNum.HasValue && evt.OpNum.HasValue)
        {
            detail.OpNum = evt.OpNum;
            detail.MethodName = evt.MethodName;
        }

        if (string.IsNullOrWhiteSpace(detail.Transport) && !string.IsNullOrWhiteSpace(evt.Transport))
        {
            detail.Transport = evt.Transport;
        }

        if (string.IsNullOrWhiteSpace(detail.Endpoint) && !string.IsNullOrWhiteSpace(evt.Endpoint))
        {
            detail.Endpoint = evt.Endpoint;
        }
    }

    private readonly record struct WindowEntry(
        DateTimeOffset Timestamp,
        string Machine,
        string Process,
        string Interface,
        string Transport,
        string Tuple,
        string? Correlation);

    public sealed record CallSummary(
        string CorrelationId,
        int Count,
        int? ClientPid,
        string? ClientProcessName,
        int? ServerPid,
        string? ServerProcessName,
        string? InterfaceUuid,
        string? InterfaceName,
        string? InterfaceVersion,
        int? OpNum,
        string? MethodName,
        string? Transport,
        string? Endpoint);

    private sealed class CallDetail
    {
        public DateTimeOffset FirstSeen { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public int? ClientPid { get; set; }
        public string? ClientProcessName { get; set; }
        public int? ServerPid { get; set; }
        public string? ServerProcessName { get; set; }
        public string? Interface { get; set; }
        public string? InterfaceName { get; set; }
        public string? InterfaceVersion { get; set; }
        public int? OpNum { get; set; }
        public string? MethodName { get; set; }
        public string? Transport { get; set; }
        public string? Endpoint { get; set; }
    }
}

