// Data models for COM inventory, stats, and anomalies.
using System;
using System.Collections.Generic;

namespace ComMap.Model;

public class ClsidEntry
{
    public string Clsid { get; set; } = "";
    public string? Name { get; set; }
    public int Bitness { get; set; }
    public string Hive { get; set; } = "";
    public string? AppId { get; set; }
    public string? ProgId { get; set; }
    public string? VersionIndependentProgId { get; set; }
    public string? ThreadingModel { get; set; }
    public string? InprocServer { get; set; }
    public string? LocalServer { get; set; }
    public string? InprocHandler { get; set; }
    public string? LocalService { get; set; }
    public string? TreatAs { get; set; }
    public string? AutoTreatAs { get; set; }
    public string? Elevation { get; set; }
    public bool? ElevationEnabled { get; set; }
    public string? ElevationIconRef { get; set; }
    public List<string> Categories { get; set; } = new();
    public string? ServerType { get; set; }
    public List<string> ServerTypes { get; set; } = new();
    public string? ServerPath { get; set; }
    public string? ServerPathRaw { get; set; }
    public string? ServerPathExpanded { get; set; }
    public string? ServerPathResolved { get; set; }
    public string? ResolutionMethod { get; set; }
    public bool? ServerPathExists { get; set; }
    public string? ServerFileVersion { get; set; }
    public string? ServerCompany { get; set; }
    public string? ServerProduct { get; set; }
    public string? ServerSha256 { get; set; }
    public string? ServiceImagePath { get; set; }
    public string? ServiceImagePathNormalized { get; set; }
    public bool? ServiceImageExists { get; set; }
    public List<string> Anomalies { get; set; } = new();
}

public class AppIdEntry
{
    public string AppId { get; set; } = "";
    public string? Name { get; set; }
    public int Bitness { get; set; }
    public string Hive { get; set; } = "";
    public string? LocalService { get; set; }
    public string? ServiceParameters { get; set; }
    public string? DllSurrogate { get; set; }
    public string? RunAs { get; set; }
    public bool PermissionsPresent { get; set; }
    public bool LaunchPermissionPresent { get; set; }
    public bool AccessPermissionPresent { get; set; }
    public string? AuthnLevel { get; set; }
    public string? ImpersonationLevel { get; set; }
    public string? ServiceImagePath { get; set; }
    public string? ServiceImagePathNormalized { get; set; }
    public bool? ServiceImageExists { get; set; }
}

public class InterfaceEntry
{
    public string Iid { get; set; } = "";
    public string? Name { get; set; }
    public int Bitness { get; set; }
    public string Hive { get; set; } = "";
    public string? ProxyStubClsid32 { get; set; }
    public string? ProxyStubClsid { get; set; }
    public string? TypeLibGuid { get; set; }
    public string? TypeLibVer { get; set; }
    public int? NumMethods { get; set; }
    public string? BaseInterface { get; set; }
    public string? AsynchronousInterface { get; set; }
    public List<string> Anomalies { get; set; } = new();
}

public class TypeLibEntry
{
    public string TypeLib { get; set; } = "";
    public string? Version { get; set; }
    public int Bitness { get; set; }
    public string Hive { get; set; } = "";
    public string? Win32Path { get; set; }
    public string? Win64Path { get; set; }
    public string? Flags { get; set; }
    public string? HelpDir { get; set; }
}

public class MetaInfo
{
    public string Host { get; set; } = "";
    public string Time { get; set; } = "";
    public string ScannerVersion { get; set; } = "";
    public string? Note { get; set; }
}

public class Indexes
{
    public Dictionary<string, List<string>> ServerPathToClsids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> AppIdToClsids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> TypeLibToIids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> ProxyStubClsidToIids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public class Stats
{
    public int ClsidTotal { get; set; }
    public int Clsid64 { get; set; }
    public int Clsid32 { get; set; }
    public int InterfaceTotal { get; set; }
    public int Interface64 { get; set; }
    public int Interface32 { get; set; }
    public int AppIdTotal { get; set; }
    public int AppId64 { get; set; }
    public int AppId32 { get; set; }
    public int TypeLibTotal { get; set; }
    public int TypeLib64 { get; set; }
    public int TypeLib32 { get; set; }
    public int ServerInproc { get; set; }
    public int ServerLocal { get; set; }
    public int ServerService { get; set; }
    public int ServerInprocHandler { get; set; }
    public int ServerUnknown { get; set; }
}

public class Anomaly
{
    public string Type { get; set; } = "";
    public string Entity { get; set; } = "";
    public string Guid { get; set; } = "";
    public string Hive { get; set; } = "";
    public int Bitness { get; set; }
    public string Message { get; set; } = "";
}

public class InventoryData
{
    public MetaInfo Meta { get; set; } = new();
    public Dictionary<string, List<ClsidEntry>> Clsid { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ClsidEntry> Clsid64 { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ClsidEntry> Clsid32 { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<AppIdEntry>> AppId { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AppIdEntry> AppId64 { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AppIdEntry> AppId32 { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<InterfaceEntry>> Interfaces { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, InterfaceEntry> Interfaces64 { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, InterfaceEntry> Interfaces32 { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<TypeLibEntry>> TypeLib { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Indexes Indexes { get; set; } = new();
    public Stats Stats { get; set; } = new();
    public List<Anomaly> Anomalies { get; set; } = new();
}

