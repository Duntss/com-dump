// Maps COM interface opnum values to method names using TypeLib metadata.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using ComMap.Model;

namespace ComMap.Resolver;

internal sealed class TypeLibMethodResolver
{
    private readonly ConcurrentDictionary<InterfaceKey, IReadOnlyDictionary<int, string>> _cache = new();

    public string? Resolve(
        string interfaceUuid,
        int opnum,
        string? typeLibGuid,
        string? typeLibVersion,
        InventoryBridge? inventory)
    {
        if (opnum < 0)
        {
            return null;
        }

        if (!Guid.TryParse(interfaceUuid, out var interfaceGuid))
        {
            return null;
        }

        if (!TryGetTypeLibSource(typeLibGuid, typeLibVersion, inventory, out var source))
        {
            return null;
        }

        var key = new InterfaceKey(interfaceGuid, source.TypeLibGuid, source.Major, source.Minor, source.HasVersion, source.Path);
        var map = _cache.GetOrAdd(key, _ => BuildMap(key, source, inventory));
        if (map.Count == 0)
        {
            return null;
        }

        return map.TryGetValue(opnum, out var method) ? method : null;
    }

    private static IReadOnlyDictionary<int, string> BuildMap(
        InterfaceKey key,
        TypeLibSource source,
        InventoryBridge? inventory)
    {
        ITypeLib? typeLib = null;
        try
        {
            typeLib = LoadTypeLib(source, inventory);
            if (typeLib == null)
            {
                return EmptyMap.Instance;
            }

            var interfaceGuid = key.InterfaceGuid;
            typeLib.GetTypeInfoOfGuid(ref interfaceGuid, out var typeInfo);
            try
            {
                return BuildMethodMap(typeInfo);
            }
            finally
            {
                Marshal.ReleaseComObject(typeInfo);
            }
        }
        catch
        {
            return EmptyMap.Instance;
        }
        finally
        {
            if (typeLib != null)
            {
                Marshal.ReleaseComObject(typeLib);
            }
        }
    }

    private static ITypeLib? LoadTypeLib(TypeLibSource source, InventoryBridge? inventory)
    {
        if (source.HasVersion)
        {
            try
            {
                var typeLibGuid = source.TypeLibGuid;
                return LoadRegTypeLib(ref typeLibGuid, source.Major, source.Minor, 0);
            }
            catch
            {
                // Fall through to path-based load if available.
            }
        }

        var path = source.Path;
        if (string.IsNullOrWhiteSpace(path) && inventory != null)
        {
            var entry = inventory.ResolveTypeLib(source.TypeLibGuid.ToString("B"), null);
            path = entry != null ? PickTypeLibPath(entry) : null;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var normalized = NormalizeTypeLibPath(path);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        try
        {
            return LoadTypeLibEx(normalized, RegKind.None);
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyDictionary<int, string> BuildMethodMap(ITypeInfo typeInfo)
    {
        var map = new Dictionary<int, string>();
        IntPtr attrPtr = IntPtr.Zero;
        try
        {
            typeInfo.GetTypeAttr(out attrPtr);
            var attr = Marshal.PtrToStructure<TYPEATTR>(attrPtr);
            var slotSize = DetectSlotSize(typeInfo, attr.cFuncs);
            for (var i = 0; i < attr.cFuncs; i++)
            {
                IntPtr funcPtr = IntPtr.Zero;
                try
                {
                    typeInfo.GetFuncDesc(i, out funcPtr);
                    var funcDesc = Marshal.PtrToStructure<FUNCDESC>(funcPtr);
                    var name = GetFunctionName(typeInfo, funcDesc.memid);
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (funcDesc.oVft >= 0 && slotSize > 0 && funcDesc.oVft % slotSize == 0)
                    {
                        var opnum = funcDesc.oVft / slotSize;
                        AddMapping(map, opnum, name);
                    }
                    else
                    {
                        AddMapping(map, i, name);
                    }
                }
                finally
                {
                    if (funcPtr != IntPtr.Zero)
                    {
                        typeInfo.ReleaseFuncDesc(funcPtr);
                    }
                }
            }
        }
        catch
        {
            return EmptyMap.Instance;
        }
        finally
        {
            if (attrPtr != IntPtr.Zero)
            {
                typeInfo.ReleaseTypeAttr(attrPtr);
            }
        }

        return map;
    }

    private static int DetectSlotSize(ITypeInfo typeInfo, int funcCount)
    {
        var any = false;
        var allDiv4 = true;
        var allDiv8 = true;

        for (var i = 0; i < funcCount; i++)
        {
            IntPtr funcPtr = IntPtr.Zero;
            try
            {
                typeInfo.GetFuncDesc(i, out funcPtr);
                var funcDesc = Marshal.PtrToStructure<FUNCDESC>(funcPtr);
                if (funcDesc.oVft <= 0)
                {
                    continue;
                }

                any = true;
                if (funcDesc.oVft % 4 != 0)
                {
                    allDiv4 = false;
                }

                if (funcDesc.oVft % 8 != 0)
                {
                    allDiv8 = false;
                }
            }
            catch
            {
                // Ignore and continue.
            }
            finally
            {
                if (funcPtr != IntPtr.Zero)
                {
                    typeInfo.ReleaseFuncDesc(funcPtr);
                }
            }
        }

        if (!any)
        {
            return IntPtr.Size;
        }

        if (allDiv8)
        {
            return 8;
        }

        if (allDiv4)
        {
            return 4;
        }

        return IntPtr.Size;
    }

    private static string? GetFunctionName(ITypeInfo typeInfo, int memid)
    {
        try
        {
            var names = new string[1];
            typeInfo.GetNames(memid, names, names.Length, out var count);
            if (count <= 0)
            {
                return null;
            }

            return names[0];
        }
        catch
        {
            return null;
        }
    }

    private static void AddMapping(Dictionary<int, string> map, int opnum, string name)
    {
        if (opnum < 0 || map.ContainsKey(opnum))
        {
            return;
        }

        map[opnum] = name;
    }

    private static bool TryGetTypeLibSource(
        string? typeLibGuid,
        string? typeLibVersion,
        InventoryBridge? inventory,
        out TypeLibSource source)
    {
        source = default;
        if (string.IsNullOrWhiteSpace(typeLibGuid))
        {
            return false;
        }

        if (!Guid.TryParse(typeLibGuid, out var guid))
        {
            return false;
        }

        var hasVersion = TryParseVersion(typeLibVersion, out var major, out var minor);
        var path = string.Empty;

        if (inventory != null)
        {
            var entry = inventory.ResolveTypeLib(typeLibGuid, typeLibVersion);
            if (entry != null)
            {
                if (!hasVersion && TryParseVersion(entry.Version, out var entryMajor, out var entryMinor))
                {
                    hasVersion = true;
                    major = entryMajor;
                    minor = entryMinor;
                }

                var entryPath = PickTypeLibPath(entry);
                if (!string.IsNullOrWhiteSpace(entryPath))
                {
                    path = entryPath;
                }
            }
        }

        if (!hasVersion && string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        source = new TypeLibSource(guid, major, minor, hasVersion, path);
        return true;
    }

    private static bool TryParseVersion(string? version, out short major, out short minor)
    {
        major = 0;
        minor = 0;

        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var tokens = version.Split(new[] { '.', ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        if (!short.TryParse(tokens[0], out major))
        {
            return false;
        }

        if (tokens.Length > 1 && short.TryParse(tokens[1], out var parsedMinor))
        {
            minor = parsedMinor;
        }

        return true;
    }

    private static string? PickTypeLibPath(TypeLibEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Win64Path))
        {
            return entry.Win64Path;
        }

        if (!string.IsNullOrWhiteSpace(entry.Win32Path))
        {
            return entry.Win32Path;
        }

        return null;
    }

    private static string? NormalizeTypeLibPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var path = raw.Trim().Trim('"');
        if (path.StartsWith("@", StringComparison.Ordinal))
        {
            path = path.Substring(1);
        }

        var commaIndex = path.IndexOf(',');
        if (commaIndex > 0)
        {
            path = path.Substring(0, commaIndex);
        }

        path = Environment.ExpandEnvironmentVariables(path).Trim();
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern ITypeLib LoadRegTypeLib(ref Guid rguid, short wMajor, short wMinor, int lcid);

    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern ITypeLib LoadTypeLibEx(string fileName, RegKind regKind);

    private enum RegKind
    {
        Default = 0,
        Register = 1,
        None = 2
    }

    private readonly record struct InterfaceKey(
        Guid InterfaceGuid,
        Guid TypeLibGuid,
        short Major,
        short Minor,
        bool HasVersion,
        string Path);

    private readonly record struct TypeLibSource(
        Guid TypeLibGuid,
        short Major,
        short Minor,
        bool HasVersion,
        string Path);

    private sealed class EmptyMap : IReadOnlyDictionary<int, string>
    {
        public static readonly EmptyMap Instance = new();

        public int Count => 0;
        public IEnumerable<int> Keys => Array.Empty<int>();
        public IEnumerable<string> Values => Array.Empty<string>();
        public string this[int key] => throw new KeyNotFoundException();

        public bool ContainsKey(int key) => false;
        public IEnumerator<KeyValuePair<int, string>> GetEnumerator() =>
            ((IEnumerable<KeyValuePair<int, string>>)Array.Empty<KeyValuePair<int, string>>()).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public bool TryGetValue(int key, out string value)
        {
            value = string.Empty;
            return false;
        }
    }
}

