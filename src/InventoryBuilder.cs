// Builds the COM inventory by scanning registry data and resolving metadata.
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using ComMap.Model;
using ComMap.Registry;
using ComMap.Resolver;

namespace ComMap;

public class InventoryBuilder
{
    private readonly Options _options;
    private readonly List<Anomaly> _anomalies = new();
    private readonly List<ClsidEntry> _clsidEntries = new();
    private readonly List<AppIdEntry> _appIdEntries = new();
    private readonly List<InterfaceEntry> _interfaceEntries = new();
    private readonly List<TypeLibEntry> _typeLibEntries = new();

    public InventoryBuilder(Options options)
    {
        _options = options;
    }

    public InventoryData Build()
    {
        var contexts = BuildContexts();

        foreach (var context in contexts)
        {
            ScanClsid(context);
            ScanAppId(context);
            ScanInterface(context);
            if (_options.IncludeTypeLib)
            {
                ScanTypeLib(context);
            }
        }

        LinkAppIdsAndFinalize();
        ValidateInterfacesAgainstTypeLibs();

        var inventory = new InventoryData
        {
            Meta = new MetaInfo
            {
                Host = Environment.MachineName,
                Time = DateTimeOffset.Now.ToString("o"),
                ScannerVersion = typeof(InventoryBuilder).Assembly.GetName().Version?.ToString() ?? "0.0.0"
            },
            Clsid = GroupByGuid(_clsidEntries, entry => entry.Clsid),
            Clsid64 = BuildClsidViewMap(64),
            Clsid32 = BuildClsidViewMap(32),
            AppId = GroupByGuid(_appIdEntries, entry => entry.AppId),
            AppId64 = BuildAppIdViewMap(64),
            AppId32 = BuildAppIdViewMap(32),
            Interfaces = GroupByGuid(_interfaceEntries, entry => entry.Iid),
            Interfaces64 = BuildInterfaceViewMap(64),
            Interfaces32 = BuildInterfaceViewMap(32),
            TypeLib = GroupByGuid(_typeLibEntries, entry => entry.TypeLib),
            Indexes = BuildIndexes(),
            Stats = BuildStats(),
            Anomalies = _anomalies
        };

        return inventory;
    }

    private List<RegistryContext> BuildContexts()
    {
        var contexts = new List<RegistryContext>
        {
            new(RegistryHive.LocalMachine, "HKLM", RegistryView.Registry64, 64),
            new(RegistryHive.LocalMachine, "HKLM", RegistryView.Registry32, 32)
        };

        if (_options.IncludeUserHkcu)
        {
            contexts.Add(new RegistryContext(RegistryHive.CurrentUser, "HKCU", RegistryView.Registry64, 64));
            contexts.Add(new RegistryContext(RegistryHive.CurrentUser, "HKCU", RegistryView.Registry32, 32));
        }

        return contexts;
    }

    private void ScanClsid(RegistryContext context)
    {
        using var root = OpenKey(context, @"Software\Classes\CLSID");
        if (root == null)
        {
            AddAnomaly("registry_missing", "CLSID", "", context, "CLSID root missing.");
            return;
        }

        string[] subKeys;
        try
        {
            subKeys = root.GetSubKeyNames();
        }
        catch (Exception ex)
        {
            AddAnomaly("registry_error", "CLSID", "", context, $"Failed to enumerate CLSID keys: {ex.Message}");
            return;
        }

        foreach (var rawName in subKeys)
        {
            if (!RegistryHelpers.TryNormalizeGuid(rawName, out var clsid))
            {
                AddAnomaly("guid_invalid", "CLSID", rawName, context, "Invalid CLSID key name.");
                continue;
            }

            try
            {
                using var key = root.OpenSubKey(rawName);
                if (key == null)
                {
                    continue;
                }

                var entry = new ClsidEntry
                {
                    Clsid = clsid,
                    Bitness = context.Bitness,
                    Hive = context.HiveName,
                    Name = RegistryHelpers.GetStringValue(key, null)
                };

                entry.AppId = NormalizeGuidValue(RegistryHelpers.GetStringValue(key, "AppID"), "CLSID", clsid, context, "AppID");
                entry.ProgId = RegistryHelpers.GetStringValue(key, "ProgID");
                entry.VersionIndependentProgId = RegistryHelpers.GetStringValue(key, "VersionIndependentProgID");
                entry.TreatAs = ReadGuidValueOrSubKey(key, "TreatAs", "CLSID", clsid, context, "TreatAs");
                entry.AutoTreatAs = ReadGuidValueOrSubKey(key, "AutoTreatAs", "CLSID", clsid, context, "AutoTreatAs");
                entry.LocalService = RegistryHelpers.GetStringValue(key, "LocalService");

                using (var inproc = key.OpenSubKey("InprocServer32"))
                {
                    if (inproc != null)
                    {
                        entry.InprocServer = RegistryHelpers.GetStringValue(inproc, null, expandEnv: false);
                        entry.ThreadingModel = RegistryHelpers.GetStringValue(inproc, "ThreadingModel");
                    }
                }

                using (var inprocHandler = key.OpenSubKey("InprocHandler32"))
                {
                    if (inprocHandler != null)
                    {
                        entry.InprocHandler = RegistryHelpers.GetStringValue(inprocHandler, null, expandEnv: false);
                    }
                }

                using (var localServer = key.OpenSubKey("LocalServer32"))
                {
                    if (localServer != null)
                    {
                        entry.LocalServer = RegistryHelpers.GetStringValue(localServer, null, expandEnv: false);
                    }
                }

                using (var elevation = key.OpenSubKey("Elevation"))
                {
                    if (elevation != null)
                    {
                        var enabled = RegistryHelpers.GetIntValue(elevation, "Enabled");
                        entry.ElevationEnabled = enabled.HasValue ? enabled.Value != 0 : null;
                        entry.ElevationIconRef = RegistryHelpers.GetStringValue(elevation, "IconReference");
                        entry.Elevation = enabled.HasValue ? $"Enabled={enabled.Value}" : "present";
                    }
                }

                using (var categories = key.OpenSubKey("Implemented Categories"))
                {
                    if (categories != null)
                    {
                        foreach (var categoryName in categories.GetSubKeyNames())
                        {
                            if (RegistryHelpers.TryNormalizeGuid(categoryName, out var categoryGuid))
                            {
                                entry.Categories.Add(categoryGuid);
                            }
                            else
                            {
                                AddAnomaly("guid_invalid", "CLSID", clsid, context, $"Invalid category GUID: {categoryName}");
                            }
                        }
                    }
                }

                _clsidEntries.Add(entry);
            }
            catch (Exception ex)
            {
                AddAnomaly("registry_error", "CLSID", clsid, context, $"Failed to read CLSID: {ex.Message}");
            }
        }
    }

    private void ScanAppId(RegistryContext context)
    {
        using var root = OpenKey(context, @"Software\Classes\AppID");
        if (root == null)
        {
            AddAnomaly("registry_missing", "AppID", "", context, "AppID root missing.");
            return;
        }

        string[] subKeys;
        try
        {
            subKeys = root.GetSubKeyNames();
        }
        catch (Exception ex)
        {
            AddAnomaly("registry_error", "AppID", "", context, $"Failed to enumerate AppID keys: {ex.Message}");
            return;
        }

        foreach (var rawName in subKeys)
        {
            if (!RegistryHelpers.TryNormalizeGuid(rawName, out var appId))
            {
                AddAnomaly("guid_invalid", "AppID", rawName, context, "Invalid AppID key name.");
                continue;
            }

            try
            {
                using var key = root.OpenSubKey(rawName);
                if (key == null)
                {
                    continue;
                }

                var entry = new AppIdEntry
                {
                    AppId = appId,
                    Bitness = context.Bitness,
                    Hive = context.HiveName,
                    Name = RegistryHelpers.GetStringValue(key, null),
                    LocalService = RegistryHelpers.GetStringValue(key, "LocalService"),
                    ServiceParameters = RegistryHelpers.GetStringValue(key, "ServiceParameters"),
                    DllSurrogate = RegistryHelpers.GetStringValue(key, "DllSurrogate"),
                    RunAs = RegistryHelpers.GetStringValue(key, "RunAs"),
                    AuthnLevel = RegistryHelpers.GetStringValue(key, "AuthenticationLevel"),
                    ImpersonationLevel = RegistryHelpers.GetStringValue(key, "ImpersonationLevel")
                };

                var launchPermission = key.GetValue("LaunchPermission");
                var accessPermission = key.GetValue("AccessPermission");
                entry.LaunchPermissionPresent = launchPermission != null;
                entry.AccessPermissionPresent = accessPermission != null;
                entry.PermissionsPresent = entry.LaunchPermissionPresent || entry.AccessPermissionPresent;

                if (!string.IsNullOrWhiteSpace(entry.LocalService))
                {
                    if (ServiceResolver.TryResolveImagePath(entry.LocalService, out var raw, out var normalized, out var exists))
                    {
                        entry.ServiceImagePath = raw;
                        entry.ServiceImagePathNormalized = normalized;
                        entry.ServiceImageExists = exists;
                    }
                }

                _appIdEntries.Add(entry);
            }
            catch (Exception ex)
            {
                AddAnomaly("registry_error", "AppID", appId, context, $"Failed to read AppID: {ex.Message}");
            }
        }
    }

    private void ScanInterface(RegistryContext context)
    {
        using var root = OpenKey(context, @"Software\Classes\Interface");
        if (root == null)
        {
            AddAnomaly("registry_missing", "Interface", "", context, "Interface root missing.");
            return;
        }

        string[] subKeys;
        try
        {
            subKeys = root.GetSubKeyNames();
        }
        catch (Exception ex)
        {
            AddAnomaly("registry_error", "Interface", "", context, $"Failed to enumerate Interface keys: {ex.Message}");
            return;
        }

        foreach (var rawName in subKeys)
        {
            if (!RegistryHelpers.TryNormalizeGuid(rawName, out var iid))
            {
                AddAnomaly("guid_invalid", "Interface", rawName, context, "Invalid IID key name.");
                continue;
            }

            try
            {
                using var key = root.OpenSubKey(rawName);
                if (key == null)
                {
                    continue;
                }

                var entry = new InterfaceEntry
                {
                    Iid = iid,
                    Bitness = context.Bitness,
                    Hive = context.HiveName,
                    Name = RegistryHelpers.GetStringValue(key, null)
                };

                entry.ProxyStubClsid32 = NormalizeGuidValue(ReadProxyStubValue(key, "ProxyStubClsid32"), "Interface", iid, context, "ProxyStubClsid32");
                entry.ProxyStubClsid = NormalizeGuidValue(ReadProxyStubValue(key, "ProxyStubClsid"), "Interface", iid, context, "ProxyStubClsid");
                entry.NumMethods = RegistryHelpers.GetIntValue(key, "NumMethods");

                entry.BaseInterface = NormalizeGuidValue(RegistryHelpers.GetStringValue(key, "BaseInterface"), "Interface", iid, context, "BaseInterface");
                entry.AsynchronousInterface = NormalizeGuidValue(RegistryHelpers.GetStringValue(key, "AsynchronousInterface"), "Interface", iid, context, "AsynchronousInterface");

                ReadTypeLibInfo(key, entry, context);

                if (string.IsNullOrWhiteSpace(entry.ProxyStubClsid32) && string.IsNullOrWhiteSpace(entry.ProxyStubClsid))
                {
                    entry.Anomalies.Add("proxystub_missing");
                    AddAnomaly("proxystub_missing", "Interface", iid, context, "ProxyStubClsid missing.");
                }

                _interfaceEntries.Add(entry);
            }
            catch (Exception ex)
            {
                AddAnomaly("registry_error", "Interface", iid, context, $"Failed to read Interface: {ex.Message}");
            }
        }
    }

    private void ScanTypeLib(RegistryContext context)
    {
        using var root = OpenKey(context, @"Software\Classes\TypeLib");
        if (root == null)
        {
            AddAnomaly("registry_missing", "TypeLib", "", context, "TypeLib root missing.");
            return;
        }

        string[] subKeys;
        try
        {
            subKeys = root.GetSubKeyNames();
        }
        catch (Exception ex)
        {
            AddAnomaly("registry_error", "TypeLib", "", context, $"Failed to enumerate TypeLib keys: {ex.Message}");
            return;
        }

        foreach (var rawName in subKeys)
        {
            if (!RegistryHelpers.TryNormalizeGuid(rawName, out var typeLibGuid))
            {
                AddAnomaly("guid_invalid", "TypeLib", rawName, context, "Invalid TypeLib GUID key name.");
                continue;
            }

            try
            {
                using var typeLibKey = root.OpenSubKey(rawName);
                if (typeLibKey == null)
                {
                    continue;
                }

                foreach (var versionName in typeLibKey.GetSubKeyNames())
                {
                    using var versionKey = typeLibKey.OpenSubKey(versionName);
                    if (versionKey == null)
                    {
                        continue;
                    }

                    var entry = new TypeLibEntry
                    {
                        TypeLib = typeLibGuid,
                        Version = versionName,
                        Bitness = context.Bitness,
                        Hive = context.HiveName,
                        Flags = RegistryHelpers.GetStringValue(versionKey, "Flags"),
                        HelpDir = RegistryHelpers.GetStringValue(versionKey, "HelpDir")
                    };

                    using var zeroKey = versionKey.OpenSubKey("0");
                    if (zeroKey != null)
                    {
                        using var win32Key = zeroKey.OpenSubKey("win32");
                        if (win32Key != null)
                        {
                            entry.Win32Path = RegistryHelpers.GetStringValue(win32Key, null);
                        }

                        using var win64Key = zeroKey.OpenSubKey("win64");
                        if (win64Key != null)
                        {
                            entry.Win64Path = RegistryHelpers.GetStringValue(win64Key, null);
                        }
                    }

                    _typeLibEntries.Add(entry);
                }
            }
            catch (Exception ex)
            {
                AddAnomaly("registry_error", "TypeLib", typeLibGuid, context, $"Failed to read TypeLib: {ex.Message}");
            }
        }
    }

    private void LinkAppIdsAndFinalize()
    {
        var appIdLookup = new Dictionary<string, AppIdEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var appIdEntry in _appIdEntries)
        {
            var key = BuildLookupKey(appIdEntry.AppId, appIdEntry.Bitness, appIdEntry.Hive);
            if (!appIdLookup.ContainsKey(key))
            {
                appIdLookup[key] = appIdEntry;
            }
        }

        foreach (var clsidEntry in _clsidEntries)
        {
            AppIdEntry? appIdEntry = null;
            if (!string.IsNullOrWhiteSpace(clsidEntry.AppId))
            {
                var key = BuildLookupKey(clsidEntry.AppId, clsidEntry.Bitness, clsidEntry.Hive);
                if (!appIdLookup.TryGetValue(key, out appIdEntry))
                {
                    key = BuildLookupKey(clsidEntry.AppId, clsidEntry.Bitness, "HKLM");
                    appIdLookup.TryGetValue(key, out appIdEntry);
                }

                if (appIdEntry == null)
                {
                    AddAnomaly("appid_missing", "CLSID", clsidEntry.Clsid, clsidEntry.Hive, clsidEntry.Bitness, "AppID referenced but missing.");
                    clsidEntry.Anomalies.Add("appid_missing");
                }
            }

            if (string.IsNullOrWhiteSpace(clsidEntry.LocalService) && appIdEntry != null)
            {
                clsidEntry.LocalService = appIdEntry.LocalService;
                clsidEntry.ServiceImagePath = appIdEntry.ServiceImagePath;
                clsidEntry.ServiceImagePathNormalized = appIdEntry.ServiceImagePathNormalized;
                clsidEntry.ServiceImageExists = appIdEntry.ServiceImageExists;
            }

            DetermineServerType(clsidEntry, appIdEntry);
            EnrichServerPath(clsidEntry);

            if (string.IsNullOrWhiteSpace(clsidEntry.LocalService) && appIdEntry == null && clsidEntry.ServerTypes.Contains("service"))
            {
                clsidEntry.Anomalies.Add("service_missing");
            }
        }
    }

    private void ValidateInterfacesAgainstTypeLibs()
    {
        if (!_options.IncludeTypeLib)
        {
            return;
        }

        var typeLibSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _typeLibEntries)
        {
            typeLibSet.Add(entry.TypeLib);
        }

        foreach (var entry in _interfaceEntries)
        {
            if (!string.IsNullOrWhiteSpace(entry.TypeLibGuid) && !typeLibSet.Contains(entry.TypeLibGuid))
            {
                entry.Anomalies.Add("typelib_missing");
                AddAnomaly("typelib_missing", "Interface", entry.Iid, entry.Hive, entry.Bitness, "TypeLib referenced but missing.");
            }
        }
    }

    private void DetermineServerType(ClsidEntry entry, AppIdEntry? appIdEntry)
    {
        entry.ServerTypes.Clear();

        if (!string.IsNullOrWhiteSpace(entry.InprocServer))
        {
            entry.ServerTypes.Add("inproc");
        }

        if (!string.IsNullOrWhiteSpace(entry.LocalServer))
        {
            entry.ServerTypes.Add("localserver");
        }

        if (!string.IsNullOrWhiteSpace(entry.InprocHandler))
        {
            entry.ServerTypes.Add("inproc_handler");
        }

        if (!string.IsNullOrWhiteSpace(appIdEntry?.LocalService))
        {
            entry.ServerTypes.Add("service");
        }

        if (entry.ServerTypes.Count == 0)
        {
            entry.ServerTypes.Add("unknown");
        }

        entry.ServerType = entry.ServerTypes[0];

        if (!string.IsNullOrWhiteSpace(entry.InprocServer))
        {
            entry.ServerPathRaw = entry.InprocServer;
        }
        else if (!string.IsNullOrWhiteSpace(entry.LocalServer))
        {
            entry.ServerPathRaw = entry.LocalServer;
        }
        else if (!string.IsNullOrWhiteSpace(entry.InprocHandler))
        {
            entry.ServerPathRaw = entry.InprocHandler;
        }
        else
        {
            entry.ServerPathRaw = null;
        }
    }

    private void EnrichServerPath(ClsidEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.ServerPathRaw))
        {
            return;
        }

        var resolution = PathResolver.ResolveServerPath(entry.ServerPathRaw, entry.Bitness);
        entry.ServerPathExpanded = resolution.Expanded;
        entry.ServerPathResolved = resolution.Resolved;
        entry.ResolutionMethod = resolution.ResolutionMethod;
        entry.ServerPath = entry.ServerPathResolved;

        if (string.IsNullOrWhiteSpace(entry.ServerPathResolved))
        {
            entry.ServerPathExists = false;
            entry.Anomalies.Add("server_path_unresolved");
            AddAnomaly("server_path_unresolved", "CLSID", entry.Clsid, entry.Hive, entry.Bitness, $"Server path unresolved: {entry.ServerPathRaw}");
            return;
        }

        entry.ServerPathExists = File.Exists(entry.ServerPathResolved);
        if (entry.ServerPathExists == false)
        {
            entry.Anomalies.Add("server_path_missing");
            entry.Anomalies.Add("dangling_registration");
            AddAnomaly("server_path_missing", "CLSID", entry.Clsid, entry.Hive, entry.Bitness, $"Server path missing: {entry.ServerPathResolved}");
            AddAnomaly("dangling_registration", "CLSID", entry.Clsid, entry.Hive, entry.Bitness, $"Dangling registration: {entry.ServerPathResolved}");
            return;
        }

        var info = SignatureResolver.GetFileInfo(entry.ServerPathResolved, _options.HashSha256);
        entry.ServerFileVersion = info.FileVersion;
        entry.ServerCompany = info.CompanyName;
        entry.ServerProduct = info.ProductName;
        entry.ServerSha256 = info.Sha256;
    }

    private string? NormalizeGuidValue(string? rawValue, string entity, string guid, RegistryContext context, string field)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return null;
        }

        if (RegistryHelpers.TryNormalizeGuid(rawValue, out var normalized))
        {
            return normalized;
        }

        AddAnomaly("guid_invalid", entity, guid, context, $"Invalid {field} GUID: {rawValue}");
        return null;
    }

    private string? ReadGuidValueOrSubKey(RegistryKey key, string valueName, string entity, string guid, RegistryContext context, string field)
    {
        var rawValue = RegistryHelpers.GetStringValue(key, valueName);
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            using var subKey = key.OpenSubKey(valueName);
            if (subKey != null)
            {
                rawValue = RegistryHelpers.GetStringValue(subKey, null);
            }
        }

        return NormalizeGuidValue(rawValue, entity, guid, context, field);
    }

    private string? ReadProxyStubValue(RegistryKey key, string valueName)
    {
        var directValue = RegistryHelpers.GetStringValue(key, valueName);
        if (!string.IsNullOrWhiteSpace(directValue))
        {
            return directValue;
        }

        using var subKey = key.OpenSubKey(valueName);
        if (subKey == null)
        {
            return null;
        }

        return RegistryHelpers.GetStringValue(subKey, null);
    }

    private void ReadTypeLibInfo(RegistryKey key, InterfaceEntry entry, RegistryContext context)
    {
        var valueGuid = RegistryHelpers.GetStringValue(key, "TypeLib");
        if (!string.IsNullOrWhiteSpace(valueGuid))
        {
            entry.TypeLibGuid = NormalizeGuidValue(valueGuid, "Interface", entry.Iid, context, "TypeLib");
        }

        if (string.IsNullOrWhiteSpace(entry.TypeLibGuid))
        {
            using var typeLibKey = key.OpenSubKey("TypeLib");
            if (typeLibKey != null)
            {
                var guidValue = RegistryHelpers.GetStringValue(typeLibKey, null);
                entry.TypeLibGuid = NormalizeGuidValue(guidValue, "Interface", entry.Iid, context, "TypeLib");
                entry.TypeLibVer = RegistryHelpers.GetStringValue(typeLibKey, "Version");
            }
        }
        else
        {
            entry.TypeLibVer = RegistryHelpers.GetStringValue(key, "Version");
        }
    }

    private RegistryKey? OpenKey(RegistryContext context, string path)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(context.Hive, context.View);
            return baseKey.OpenSubKey(path);
        }
        catch (System.Security.SecurityException ex)
        {
            if (_options.Verbose)
            {
                Console.Error.WriteLine($"Access denied opening registry key {context.HiveName}\\{path}: {ex.Message}");
            }
            return null;
        }
        catch (Exception ex)
        {
            if (_options.Verbose)
            {
                Console.Error.WriteLine($"Cannot open registry key {context.HiveName}\\{path}: {ex.Message}");
            }
            return null;
        }
    }

    private void AddAnomaly(string type, string entity, string guid, RegistryContext context, string message)
    {
        AddAnomaly(type, entity, guid, context.HiveName, context.Bitness, message);
    }

    private void AddAnomaly(string type, string entity, string guid, string hive, int bitness, string message)
    {
        _anomalies.Add(new Anomaly
        {
            Type = type,
            Entity = entity,
            Guid = guid,
            Hive = hive,
            Bitness = bitness,
            Message = message
        });
    }

    private Dictionary<string, List<T>> GroupByGuid<T>(IEnumerable<T> entries, Func<T, string> selector)
    {
        var map = new Dictionary<string, List<T>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var key = selector(entry);
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<T>();
                map[key] = list;
            }

            list.Add(entry);
        }

        return map;
    }

    private Dictionary<string, ClsidEntry> BuildClsidViewMap(int bitness)
    {
        var map = new Dictionary<string, ClsidEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _clsidEntries)
        {
            if (entry.Bitness == bitness)
            {
                map[entry.Clsid] = entry;
            }
        }

        return map;
    }

    private Dictionary<string, AppIdEntry> BuildAppIdViewMap(int bitness)
    {
        var map = new Dictionary<string, AppIdEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _appIdEntries)
        {
            if (entry.Bitness == bitness)
            {
                map[entry.AppId] = entry;
            }
        }

        return map;
    }

    private Dictionary<string, InterfaceEntry> BuildInterfaceViewMap(int bitness)
    {
        var map = new Dictionary<string, InterfaceEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _interfaceEntries)
        {
            if (entry.Bitness == bitness)
            {
                map[entry.Iid] = entry;
            }
        }

        return map;
    }

    private Indexes BuildIndexes()
    {
        var serverPathIndex = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var appIdIndex = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var typeLibIndex = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var proxyStubIndex = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in _clsidEntries)
        {
            var serverPath = entry.ServerPathResolved ?? entry.ServerPath;
            if (!string.IsNullOrWhiteSpace(serverPath))
            {
                AddIndex(serverPathIndex, serverPath, entry.Clsid);
            }

            if (!string.IsNullOrWhiteSpace(entry.AppId))
            {
                AddIndex(appIdIndex, entry.AppId, entry.Clsid);
            }
        }

        foreach (var entry in _interfaceEntries)
        {
            if (!string.IsNullOrWhiteSpace(entry.TypeLibGuid))
            {
                AddIndex(typeLibIndex, entry.TypeLibGuid, entry.Iid);
            }

            if (!string.IsNullOrWhiteSpace(entry.ProxyStubClsid32))
            {
                AddIndex(proxyStubIndex, entry.ProxyStubClsid32, entry.Iid);
            }

            if (!string.IsNullOrWhiteSpace(entry.ProxyStubClsid))
            {
                AddIndex(proxyStubIndex, entry.ProxyStubClsid, entry.Iid);
            }
        }

        return new Indexes
        {
            ServerPathToClsids = ToListIndex(serverPathIndex),
            AppIdToClsids = ToListIndex(appIdIndex),
            TypeLibToIids = ToListIndex(typeLibIndex),
            ProxyStubClsidToIids = ToListIndex(proxyStubIndex)
        };
    }

    private Stats BuildStats()
    {
        var stats = new Stats
        {
            ClsidTotal = _clsidEntries.Count,
            Clsid64 = _clsidEntries.FindAll(entry => entry.Bitness == 64).Count,
            Clsid32 = _clsidEntries.FindAll(entry => entry.Bitness == 32).Count,
            InterfaceTotal = _interfaceEntries.Count,
            Interface64 = _interfaceEntries.FindAll(entry => entry.Bitness == 64).Count,
            Interface32 = _interfaceEntries.FindAll(entry => entry.Bitness == 32).Count,
            AppIdTotal = _appIdEntries.Count,
            AppId64 = _appIdEntries.FindAll(entry => entry.Bitness == 64).Count,
            AppId32 = _appIdEntries.FindAll(entry => entry.Bitness == 32).Count,
            TypeLibTotal = _typeLibEntries.Count,
            TypeLib64 = _typeLibEntries.FindAll(entry => entry.Bitness == 64).Count,
            TypeLib32 = _typeLibEntries.FindAll(entry => entry.Bitness == 32).Count
        };

        foreach (var entry in _clsidEntries)
        {
            switch (entry.ServerType)
            {
                case "inproc":
                    stats.ServerInproc++;
                    break;
                case "localserver":
                    stats.ServerLocal++;
                    break;
                case "service":
                    stats.ServerService++;
                    break;
                case "inproc_handler":
                    stats.ServerInprocHandler++;
                    break;
                default:
                    stats.ServerUnknown++;
                    break;
            }
        }

        return stats;
    }

    private static string BuildLookupKey(string? guid, int bitness, string hive)
    {
        return $"{guid}|{bitness}|{hive}";
    }

    private static void AddIndex(Dictionary<string, HashSet<string>> index, string key, string value)
    {
        if (!index.TryGetValue(key, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            index[key] = set;
        }

        set.Add(value);
    }

    private static Dictionary<string, List<string>> ToListIndex(Dictionary<string, HashSet<string>> index)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in index)
        {
            result[kvp.Key] = new List<string>(kvp.Value);
        }

        return result;
    }
}

