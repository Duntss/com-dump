// Application entry point and CLI argument handling.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text;
using System.Threading;
using ComMap.Etw;
using ComMap.Export;
using ComMap.Instrumentation;
using ComMap.Output;
using ComMap.Registry;
using ComMap.Resolver;

namespace ComMap;

public static class Program
{
    public static int Main(string[] args)
    {
        ConfigureConsoleEncoding();

        if (!TryParseArgs(args, out var options, out var showHelp))
        {
            if (showHelp)
            {
                PrintHelp();
                return 0;
            }

            PrintHelp();
            return 1;
        }

        try
        {
            if (options.DiscoverProviders)
            {
                return RunProviderDiscovery(options);
            }

            if (options.Observe)
            {
                return RunObserve(options);
            }

            var outputDir = Path.GetFullPath(options.OutputDir);
            Directory.CreateDirectory(outputDir);

            if (options.Verbose)
            {
                Console.WriteLine("Scanning registry...");
            }

            var builder = new InventoryBuilder(options);
            var inventory = builder.Build();

            var jsonPath = Path.Combine(outputDir, "com_inventory.json");
            var clsidCsvPath = Path.Combine(outputDir, "com_inventory_clsid.csv");
            var ifaceCsvPath = Path.Combine(outputDir, "com_inventory_interfaces.csv");
            var appIdCsvPath = Path.Combine(outputDir, "com_inventory_appid.csv");
            var reportPath = Path.Combine(outputDir, "com_inventory_report.txt");

            JsonExporter.Write(jsonPath, inventory);
            CsvExporter.WriteClsid(clsidCsvPath, Flatten(inventory.Clsid));
            CsvExporter.WriteInterfaces(ifaceCsvPath, Flatten(inventory.Interfaces));
            CsvExporter.WriteAppId(appIdCsvPath, Flatten(inventory.AppId));
            ReportExporter.Write(reportPath, inventory, options);

            if (options.IncludeTypeLib)
            {
                var typeLibPath = Path.Combine(outputDir, "com_inventory_typelib.json");
                JsonExporter.WriteTypeLib(typeLibPath, inventory);
            }

            if (options.Verbose)
            {
                Console.WriteLine($"Wrote: {jsonPath}");
                Console.WriteLine($"Wrote: {clsidCsvPath}");
                Console.WriteLine($"Wrote: {ifaceCsvPath}");
                Console.WriteLine($"Wrote: {appIdCsvPath}");
                Console.WriteLine($"Wrote: {reportPath}");
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static void ConfigureConsoleEncoding()
    {
        if (Console.IsOutputRedirected)
        {
            return;
        }

        try
        {
            var oemCodePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            if (oemCodePage <= 0)
            {
                return;
            }

            if (Console.OutputEncoding.CodePage == oemCodePage)
            {
                return;
            }

            var encoding = Encoding.GetEncoding(oemCodePage);
            Console.OutputEncoding = encoding;
            Console.InputEncoding = encoding;
        }
        catch
        {
            // Ignore console encoding errors; output will still work, just without correct accents.
        }
    }

    private static bool TryParseArgs(string[] args, out Options options, out bool showHelp)
    {
        options = new Options();
        showHelp = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--out":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--out requires a directory.");
                        return false;
                    }
                    options.OutputDir = args[++i];
                    break;
                case "--include-user-hkcu":
                    options.IncludeUserHkcu = true;
                    break;
                case "--include-typelib":
                    options.IncludeTypeLib = true;
                    break;
                case "--hash":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--hash requires a value (none|sha256).");
                        return false;
                    }
                    options.Hash = args[++i];
                    if (!options.Hash.Equals("none", StringComparison.OrdinalIgnoreCase) &&
                        !options.Hash.Equals("sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.Error.WriteLine("--hash must be 'none' or 'sha256'.");
                        return false;
                    }
                    break;
                case "--observe":
                    options.Observe = true;
                    break;
                case "--discover-providers":
                    options.DiscoverProviders = true;
                    options.Observe = true;
                    break;
                case "--provider":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--provider requires a name or GUID.");
                        return false;
                    }
                    options.Observe = true;
                    options.Providers.Add(args[++i]);
                    break;
                case "--duration":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--duration requires seconds.");
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var durationSeconds) || durationSeconds <= 0)
                    {
                        Console.Error.WriteLine("--duration must be a positive integer.");
                        return false;
                    }
                    options.Observe = true;
                    options.DurationSeconds = durationSeconds;
                    break;
                case "--remote-only":
                    options.Observe = true;
                    options.RemoteOnly = true;
                    break;
                case "--process":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--process requires a name or PID.");
                        return false;
                    }
                    options.Observe = true;
                    options.ProcessFilter = args[++i];
                    break;
                case "--interface":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--interface requires a GUID.");
                        return false;
                    }
                    options.Observe = true;
                    var rawInterface = args[++i];
                    if (!RegistryHelpers.TryNormalizeGuid(rawInterface, out var normalizedInterface))
                    {
                        Console.Error.WriteLine("--interface must be a valid GUID.");
                        return false;
                    }
                    options.InterfaceFilter = normalizedInterface;
                    break;
                case "--method":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--method requires a name or opnum.");
                        return false;
                    }
                    options.Observe = true;
                    options.MethodFilter = args[++i];
                    break;
                case "--binding":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--binding requires a value.");
                        return false;
                    }
                    options.Observe = true;
                    options.BindingFilter = args[++i];
                    break;
                case "--instrument":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--instrument requires a process name or PID.");
                        return false;
                    }
                    options.Observe = true;
                    AddListValues(options.InstrumentTargets, args[++i]);
                    break;
                case "--ip":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--ip requires an address.");
                        return false;
                    }
                    options.Observe = true;
                    options.IpFilter = args[++i];
                    break;
                case "--transport":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--transport requires tcp|np|lpc.");
                        return false;
                    }
                    options.Observe = true;
                    var transportToken = args[++i];
                    options.TransportFilter = NormalizeTransportArg(transportToken);
                    if (options.TransportFilter == null && !string.Equals(transportToken, "all", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.Error.WriteLine("--transport must be tcp, np, lpc, or all.");
                        return false;
                    }
                    if (string.Equals(transportToken, "all", StringComparison.OrdinalIgnoreCase))
                    {
                        options.TransportFilter = null;
                        options.RemoteOnly = false;
                    }
                    else if (!string.Equals(options.TransportFilter, "tcp", StringComparison.OrdinalIgnoreCase))
                    {
                        options.RemoteOnly = false;
                    }
                    break;
                case "--include-local":
                case "--all-transports":
                    options.Observe = true;
                    options.RemoteOnly = false;
                    break;
                case "--json":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--json requires a path.");
                        return false;
                    }
                    options.Observe = true;
                    options.JsonPath = args[++i];
                    break;
                case "--csv":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--csv requires a path.");
                        return false;
                    }
                    options.Observe = true;
                    options.CsvPath = args[++i];
                    break;
                case "--top":
                    options.Observe = true;
                    options.TopTalkers = true;
                    break;
                case "--top-window":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--top-window requires seconds.");
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var topWindow) || topWindow <= 0)
                    {
                        Console.Error.WriteLine("--top-window must be a positive integer.");
                        return false;
                    }
                    options.Observe = true;
                    options.TopWindowSeconds = topWindow;
                    break;
                case "--allow-service":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--allow-service requires a service name.");
                        return false;
                    }
                    options.Observe = true;
                    AddListValues(options.AllowServices, args[++i]);
                    break;
                case "--deny-service":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--deny-service requires a service name.");
                        return false;
                    }
                    options.Observe = true;
                    AddListValues(options.DenyServices, args[++i]);
                    break;
                case "--rate-limit":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--rate-limit requires events/sec.");
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var rateLimit) || rateLimit <= 0)
                    {
                        Console.Error.WriteLine("--rate-limit must be a positive integer.");
                        return false;
                    }
                    options.Observe = true;
                    options.RateLimitPerSecond = rateLimit;
                    break;
                case "--sample":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--sample requires N (keep 1 of N).");
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var sampleEvery) || sampleEvery <= 0)
                    {
                        Console.Error.WriteLine("--sample must be a positive integer.");
                        return false;
                    }
                    options.Observe = true;
                    options.SampleEvery = sampleEvery;
                    break;
                case "--capture-dir":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--capture-dir requires a directory.");
                        return false;
                    }
                    options.Observe = true;
                    options.CaptureDir = args[++i];
                    break;
                case "--capture-format":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--capture-format requires json|csv|both.");
                        return false;
                    }
                    options.Observe = true;
                    var format = args[++i].Trim().ToLowerInvariant();
                    if (format != "json" && format != "csv" && format != "both")
                    {
                        Console.Error.WriteLine("--capture-format must be json, csv, or both.");
                        return false;
                    }
                    options.CaptureFormat = format;
                    break;
                case "--capture-max-mb":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--capture-max-mb requires a size in MB.");
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var maxMb) || maxMb <= 0)
                    {
                        Console.Error.WriteLine("--capture-max-mb must be a positive integer.");
                        return false;
                    }
                    options.Observe = true;
                    options.CaptureMaxMb = maxMb;
                    break;
                case "--capture-rotate":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--capture-rotate requires a count.");
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var rotateCount) || rotateCount < 0)
                    {
                        Console.Error.WriteLine("--capture-rotate must be zero or a positive integer.");
                        return false;
                    }
                    options.Observe = true;
                    options.CaptureRotate = rotateCount;
                    break;
                case "--capture-flush":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--capture-flush requires seconds.");
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var flushSeconds) || flushSeconds < 0)
                    {
                        Console.Error.WriteLine("--capture-flush must be zero or a positive integer.");
                        return false;
                    }
                    options.Observe = true;
                    options.CaptureFlushSeconds = flushSeconds;
                    break;
                case "--debug-payload":
                    options.Observe = true;
                    options.DebugPayload = true;
                    break;
                case "--debug-payload-limit":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--debug-payload-limit requires a count.");
                        return false;
                    }
                    if (!int.TryParse(args[++i], out var debugLimit) || debugLimit <= 0)
                    {
                        Console.Error.WriteLine("--debug-payload-limit must be a positive integer.");
                        return false;
                    }
                    options.Observe = true;
                    options.DebugPayloadLimit = debugLimit;
                    break;
                case "--verbose":
                    options.Verbose = true;
                    break;
                case "--help":
                case "-h":
                case "/?":
                    showHelp = true;
                    return false;
                default:
                    Console.Error.WriteLine($"Unknown option: {arg}");
                    return false;
            }
        }

        return true;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("com_map - COM/COM+ registry inventory scanner");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  com_map.exe [options]");
        Console.WriteLine("  com_map.exe --observe [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --out <dir>             Output directory (default: current)");
        Console.WriteLine("  --include-user-hkcu     Include HKCU\\Software\\Classes views");
        Console.WriteLine("  --include-typelib       Scan TypeLib registry (slower)");
        Console.WriteLine("  --hash <none|sha256>    Hash server binaries (default: none)");
        Console.WriteLine("  --verbose               Verbose output");
        Console.WriteLine();
        Console.WriteLine("Observe options:");
        Console.WriteLine("  --observe               Start ETW RPC capture");
        Console.WriteLine("  --discover-providers    List ETW providers (logman)");
        Console.WriteLine("  --provider <name|guid>  Add provider (repeatable)");
        Console.WriteLine("  --duration <sec>        Capture N seconds then stop");
        Console.WriteLine("  --remote-only           Only ncacn_ip_tcp (default)");
        Console.WriteLine("  --process <name|pid>    Filter by process");
        Console.WriteLine("  --interface <uuid>      Filter by interface IID");
        Console.WriteLine("  --method <name|opnum>   Filter by method name or opnum");
        Console.WriteLine("  --binding <string>      Filter by binding or protocol sequence");
        Console.WriteLine("  --instrument <proc|pid> Enable instrumented mode (repeatable, comma-separated)");
        Console.WriteLine("  --ip <addr>             Filter by remote IP");
        Console.WriteLine("  --transport <tcp|np|lpc|all> Filter by transport");
        Console.WriteLine("  --include-local         Include ncalrpc/ncacn_np (disable remote-only)");
        Console.WriteLine("  --all-transports        Alias for --include-local");
        Console.WriteLine("  --json <path>           Export JSON capture");
        Console.WriteLine("  --csv <path>            Export CSV capture");
        Console.WriteLine("  --top                   Show top talkers summary");
        Console.WriteLine("  --top-window <sec>      Sliding window for top talkers (default: 60)");
        Console.WriteLine("  --allow-service <name>  Allow list for services (repeatable)");
        Console.WriteLine("  --deny-service <name>   Deny list for services (repeatable)");
        Console.WriteLine("  --rate-limit <n>        Max events/sec per process+transport");
        Console.WriteLine("  --sample <n>            Keep 1 of N events");
        Console.WriteLine("  --capture-dir <dir>     Stream capture with rotation");
        Console.WriteLine("  --capture-format <json|csv|both> Capture stream format");
        Console.WriteLine("  --capture-max-mb <n>    Rotate when a file exceeds N MB");
        Console.WriteLine("  --capture-rotate <n>    Keep N rotated files (0 = unlimited)");
        Console.WriteLine("  --capture-flush <sec>   Flush stream every N seconds (0 = disable)");
        Console.WriteLine("  --debug-payload         Write raw ETW payloads for poor events (jsonl)");
        Console.WriteLine("  --debug-payload-limit <n> Max raw payload events to write (default: 200)");
    }

    private static int RunProviderDiscovery(Options options)
    {
        var providers = EtwProviderDiscovery.DiscoverProviders(out var error);
        if (!string.IsNullOrWhiteSpace(error))
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        foreach (var provider in providers.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine($"{provider.Name} {provider.Id:B}");
        }

        return 0;
    }

    private static int RunObserve(Options options)
    {
        var providers = EtwProviderDiscovery.DiscoverProviders(out var error);
        if (!string.IsNullOrWhiteSpace(error))
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var selectedProviders = SelectProviders(options, providers);
        if (selectedProviders.Count == 0)
        {
            Console.Error.WriteLine("No ETW providers selected. Use --discover-providers and --provider.");
            return 1;
        }

        if (Microsoft.Diagnostics.Tracing.Session.TraceEventSession.IsElevated() == false)
        {
            Console.Error.WriteLine("Warning: ETW capture may require elevation. Run as Administrator if events are missing.");
        }

        if (options.Verbose)
        {
            Console.WriteLine("Selected providers:");
            foreach (var provider in selectedProviders)
            {
                Console.WriteLine($"  {provider.Name} {provider.Id:B}");
            }
        }

        InventoryBridge? inventory = null;
        try
        {
            if (options.Verbose)
            {
                Console.WriteLine("Building registry inventory for correlation...");
            }

            var inventoryBuilder = new InventoryBuilder(options);
            var inventoryData = inventoryBuilder.Build();
            inventory = new InventoryBridge(inventoryData);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Warning: inventory correlation disabled: {ex.Message}");
        }

        var exportRequested = !string.IsNullOrWhiteSpace(options.JsonPath) || !string.IsNullOrWhiteSpace(options.CsvPath);
        var streamRequested = !string.IsNullOrWhiteSpace(options.CaptureDir);
        var collectEvents = exportRequested || options.DurationSeconds.HasValue;
        var collectedEvents = collectEvents ? new ConcurrentQueue<RpcCaptureEvent>() : null;

        RpcCaptureStreamWriter? streamWriter = null;
        if (streamRequested)
        {
            var captureDir = Path.GetFullPath(options.CaptureDir!);
            Directory.CreateDirectory(captureDir);
            streamWriter = new RpcCaptureStreamWriter(captureDir, options);
        }

        var instrumentCache = options.InstrumentTargets.Count > 0
            ? new InstrumentedEventCache(TimeSpan.FromSeconds(2))
            : null;
        var outputLock = new object();

        void HandleEvent(RpcCaptureEvent evt)
        {
            if (instrumentCache != null)
            {
                if (InstrumentedEventCache.IsInstrumentedEvent(evt))
                {
                    instrumentCache.Add(evt);
                }
                else
                {
                    instrumentCache.Enrich(evt);
                }
            }

            lock (outputLock)
            {
                LiveConsole.Write(evt);
                streamWriter?.Write(evt);
                if (collectEvents)
                {
                    collectedEvents?.Enqueue(evt);
                }
            }
        }

        using var cts = new CancellationTokenSource();
        if (options.DurationSeconds.HasValue)
        {
            cts.CancelAfter(TimeSpan.FromSeconds(options.DurationSeconds.Value));
        }

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        if (!options.DurationSeconds.HasValue)
        {
            Console.WriteLine("Live capture started. Press Ctrl+C to stop.");
        }

        RpcCaptureResult result;
        TopTalkers stats;
        try
        {
            using var instrumentation = InstrumentationManager.TryStart(
                options,
                HandleEvent,
                message => Console.Error.WriteLine(message),
                inventory,
                cts.Token);

            result = RpcCaptureRunner.Run(
                options,
                selectedProviders,
                HandleEvent,
                message => Console.Error.WriteLine(message),
                cts.Token,
                false,
                inventory,
                out stats);

            if (collectEvents && collectedEvents != null)
            {
                result.Events = collectedEvents.ToList();
            }

            if (instrumentation != null)
            {
                result.Meta.Instrumentation = instrumentation.Meta;
            }
        }
        finally
        {
            streamWriter?.Dispose();
        }

        if (options.TopTalkers)
        {
            PrintTopTalkers(stats);
        }

        if (options.DurationSeconds.HasValue || exportRequested)
        {
            var outputDir = Path.GetFullPath(options.OutputDir);
            Directory.CreateDirectory(outputDir);

            var jsonPath = options.JsonPath ?? Path.Combine(outputDir, "rpc_capture.json");
            var csvPath = options.CsvPath ?? Path.Combine(outputDir, "rpc_capture.csv");

            RpcCaptureExporter.WriteJson(jsonPath, result);
            RpcCaptureExporter.WriteCsv(csvPath, result.Events);

            if (options.Verbose)
            {
                Console.WriteLine($"Wrote: {jsonPath}");
                Console.WriteLine($"Wrote: {csvPath}");
            }
        }

        if (streamRequested)
        {
            var captureDir = Path.GetFullPath(options.CaptureDir!);
            var metaPath = Path.Combine(captureDir, "rpc_capture_meta.json");
            RpcCaptureExporter.WriteMeta(metaPath, result.Meta);
            if (options.Verbose)
            {
                Console.WriteLine($"Wrote: {metaPath}");
            }
        }

        return 0;
    }

    private static List<EtwProviderInfo> SelectProviders(Options options, IReadOnlyList<EtwProviderInfo> providers)
    {
        if (options.Providers.Count == 0)
        {
            return providers
                .Where(p => p.Name.Contains("RPC", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var selected = new List<EtwProviderInfo>();
        var seen = new HashSet<Guid>();

        foreach (var token in options.Providers)
        {
            if (Guid.TryParse(token, out var guid))
            {
                var match = providers.FirstOrDefault(p => p.Id == guid);
                if (match != null && seen.Add(match.Id))
                {
                    selected.Add(match);
                }
                continue;
            }

            var matches = providers
                .Where(p => p.Name.Equals(token, StringComparison.OrdinalIgnoreCase) ||
                            p.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var match in matches)
            {
                if (seen.Add(match.Id))
                {
                    selected.Add(match);
                }
            }
        }

        return selected;
    }

    private static void PrintTopTalkers(TopTalkers stats)
    {
        Console.WriteLine();
        Console.WriteLine($"Top talkers by machine (last {stats.Window.TotalSeconds:0}s):");
        var machines = stats.TopMachines(10);
        if (machines.Count == 0)
        {
            Console.WriteLine("  (none)");
        }
        else
        {
            foreach (var entry in machines)
            {
                Console.WriteLine($"  {entry.Value} - {entry.Key}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Top talkers by process (last {stats.Window.TotalSeconds:0}s):");
        var processes = stats.TopProcesses(10);
        if (processes.Count == 0)
        {
            Console.WriteLine("  (none)");
        }
        else
        {
            foreach (var entry in processes)
            {
                Console.WriteLine($"  {entry.Value} - {entry.Key}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Top talkers by interface (last {stats.Window.TotalSeconds:0}s):");
        var interfaces = stats.TopInterfaces(10);
        if (interfaces.Count == 0)
        {
            Console.WriteLine("  (none)");
        }
        else
        {
            foreach (var entry in interfaces)
            {
                Console.WriteLine($"  {entry.Value} - {entry.Key}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Top talkers by transport (last {stats.Window.TotalSeconds:0}s):");
        var transports = stats.TopTransports(10);
        if (transports.Count == 0)
        {
            Console.WriteLine("  (none)");
        }
        else
        {
            foreach (var entry in transports)
            {
                Console.WriteLine($"  {entry.Value} - {entry.Key}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Top talkers by machine/process/interface/transport (last {stats.Window.TotalSeconds:0}s):");
        var tuples = stats.TopTuples(10);
        if (tuples.Count == 0)
        {
            Console.WriteLine("  (none)");
        }
        else
        {
            foreach (var entry in tuples)
            {
                Console.WriteLine($"  {entry.Value} - {entry.Key}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Call flows by correlation id (last {stats.Window.TotalSeconds:0}s):");
        var calls = stats.TopCalls(10);
        if (calls.Count == 0)
        {
            Console.WriteLine("  (none)");
        }
        else
        {
            foreach (var call in calls)
            {
                var parts = new List<string>();
                var peers = FormatCallPeers(call.ClientPid, call.ClientProcessName, call.ServerPid, call.ServerProcessName);
                if (!string.IsNullOrWhiteSpace(peers))
                {
                    parts.Add(peers);
                }

                var iface = FormatCallInterface(call.InterfaceUuid, call.InterfaceName, call.InterfaceVersion);
                if (!string.IsNullOrWhiteSpace(iface))
                {
                    parts.Add(iface);
                }

                var method = FormatCallMethod(call.OpNum, call.MethodName);
                if (!string.IsNullOrWhiteSpace(method))
                {
                    parts.Add(method);
                }

                var transport = FormatCallTransport(call.Transport, call.Endpoint);
                if (!string.IsNullOrWhiteSpace(transport))
                {
                    parts.Add(transport);
                }

                var suffix = parts.Count == 0 ? "" : "  " + string.Join("  ", parts);
                Console.WriteLine($"  {call.Count} - {call.CorrelationId}{suffix}");
            }
        }
    }

    private static string? FormatCallPeers(int? clientPid, string? clientName, int? serverPid, string? serverName)
    {
        var client = FormatCallProcess("client", clientPid, clientName);
        var server = FormatCallProcess("server", serverPid, serverName);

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

    private static string? FormatCallProcess(string label, int? pid, string? name)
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

    private static string? FormatCallInterface(string? uuid, string? name, string? version)
    {
        if (string.IsNullOrWhiteSpace(uuid))
        {
            return null;
        }

        var label = string.IsNullOrWhiteSpace(name) ? uuid : $"{uuid} {name}";
        if (!string.IsNullOrWhiteSpace(version))
        {
            label += $" v{version}";
        }

        return $"IID {label}";
    }

    private static string? FormatCallMethod(int? opnum, string? methodName)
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

    private static string? FormatCallTransport(string? transport, string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(transport))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return transport;
        }

        return $"{transport} endpoint {endpoint}";
    }

    private static string? NormalizeTransportArg(string arg)
    {
        var value = arg.Trim().ToLowerInvariant();
        return value switch
        {
            "tcp" => "tcp",
            "np" => "np",
            "lpc" => "lpc",
            _ => null
        };
    }

    private static void AddListValues(ICollection<string> list, string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var parts = raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                list.Add(trimmed);
            }
        }
    }

    private static IEnumerable<T> Flatten<T>(Dictionary<string, List<T>> map)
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

