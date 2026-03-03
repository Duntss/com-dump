// Data models for ETW RPC capture settings, stats, and events.
using System;
using System.Collections.Generic;

namespace ComMap.Etw;

public class RpcCaptureMeta
{
    public string Host { get; set; } = "";
    public string Time { get; set; } = "";
    public string ScannerVersion { get; set; } = "";
    public string SchemaVersion { get; set; } = "8";
    public List<string> Providers { get; set; } = new();
    public List<string> EnabledProviders { get; set; } = new();
    public List<string> FailedProviders { get; set; } = new();
    public string? Note { get; set; }
    public RpcCaptureSettings? CaptureSettings { get; set; }
    public RpcCaptureStats? Stats { get; set; }
    public InstrumentationMeta? Instrumentation { get; set; }
}

public class RpcCaptureSettings
{
    public bool RemoteOnly { get; set; }
    public string? TransportFilter { get; set; }
    public string? ProcessFilter { get; set; }
    public string? InterfaceFilter { get; set; }
    public string? IpFilter { get; set; }
    public string? MethodFilter { get; set; }
    public string? BindingFilter { get; set; }
    public List<string> InstrumentTargets { get; set; } = new();
    public List<string> AllowServices { get; set; } = new();
    public List<string> DenyServices { get; set; } = new();
    public int? RateLimitPerSecond { get; set; }
    public int? SampleEvery { get; set; }
    public int TopWindowSeconds { get; set; }
    public RpcCaptureStreamSettings? Stream { get; set; }
}

public class InstrumentationMeta
{
    public bool Enabled { get; set; }
    public List<string> Targets { get; set; } = new();
    public List<int> InjectedPids { get; set; } = new();
    public List<string> FailedTargets { get; set; } = new();
    public List<string> HookDlls { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public class RpcCaptureStreamSettings
{
    public string? Directory { get; set; }
    public string? Format { get; set; }
    public int? MaxSizeMb { get; set; }
    public int? MaxFiles { get; set; }
    public int? FlushSeconds { get; set; }
}

public class RpcCaptureStats
{
    public int TotalSeen { get; set; }
    public int Emitted { get; set; }
    public int DroppedBaseFilters { get; set; }
    public int DroppedServiceFilters { get; set; }
    public int DroppedRateLimit { get; set; }
    public int DroppedSampling { get; set; }
}

public class RpcCaptureEvent
{
    public DateTimeOffset Timestamp { get; set; }
    public string ProviderName { get; set; } = "";
    public int EventId { get; set; }
    public string? EventName { get; set; }
    public int ProcessId { get; set; }
    public string? ProcessName { get; set; }
    public string? Transport { get; set; }
    public string? ProtocolSequence { get; set; }
    public string? LocalAddress { get; set; }
    public int? LocalPort { get; set; }
    public string? RemoteAddress { get; set; }
    public int? RemotePort { get; set; }
    public string? Endpoint { get; set; }
    public string? BindingString { get; set; }
    public string? InterfaceUuid { get; set; }
    public string? InterfaceName { get; set; }
    public string? InterfaceVersion { get; set; }
    public string? CorrelationId { get; set; }
    public int? OpNum { get; set; }
    public string? MethodName { get; set; }
    public string? ProxyStubClsid { get; set; }
    public string? ProxyStubClsid32 { get; set; }
    public string? TypeLibGuid { get; set; }
    public string? TypeLibVersion { get; set; }
    public string? Clsid { get; set; }
    public string? ClsidName { get; set; }
    public string? AppId { get; set; }
    public string? AppIdName { get; set; }
    public int? ClientProcessId { get; set; }
    public string? ClientProcessName { get; set; }
    public int? ServerProcessId { get; set; }
    public string? ServerProcessName { get; set; }
    public List<string>? Services { get; set; }
    public List<string>? ClientServices { get; set; }
    public List<string>? ServerServices { get; set; }
}

public class RpcCaptureResult
{
    public RpcCaptureMeta Meta { get; set; } = new();
    public List<RpcCaptureEvent> Events { get; set; } = new();
}

