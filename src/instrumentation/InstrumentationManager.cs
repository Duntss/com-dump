// Manages instrumented mode by injecting a hook DLL and ingesting its events.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ComMap.Etw;
using ComMap.Resolver;

namespace ComMap.Instrumentation;

internal sealed class InstrumentationManager : IDisposable
{
    private const string PipePrefix = "com_map_instrument_";
    private readonly Options _options;
    private readonly Action<RpcCaptureEvent> _onEvent;
    private readonly Action<string>? _onWarning;
    private readonly InventoryBridge? _inventory;
    private readonly RpcNoiseFilter _noiseFilter;
    private readonly ProcessNameCache _processCache = new();
    private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly CancellationToken _token;
    private readonly List<PipeListener> _listeners = new();
    private bool _started;

    public InstrumentationMeta Meta { get; } = new();

    private InstrumentationManager(
        Options options,
        Action<RpcCaptureEvent> onEvent,
        Action<string>? onWarning,
        InventoryBridge? inventory,
        CancellationToken token)
    {
        _options = options;
        _onEvent = onEvent;
        _onWarning = onWarning;
        _inventory = inventory;
        _token = token;
        _noiseFilter = new RpcNoiseFilter(options);
        Meta.Enabled = true;
        Meta.Targets = options.InstrumentTargets.ToList();
    }

    public static InstrumentationManager? TryStart(
        Options options,
        Action<RpcCaptureEvent> onEvent,
        Action<string>? onWarning,
        InventoryBridge? inventory,
        CancellationToken token)
    {
        if (options.InstrumentTargets.Count == 0)
        {
            return null;
        }

        var manager = new InstrumentationManager(options, onEvent, onWarning, inventory, token);
        manager.Start();
        return manager;
    }

    public void Dispose()
    {
        foreach (var listener in _listeners)
        {
            listener.Dispose();
        }

        _listeners.Clear();
    }

    private void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        var targetPids = ResolveTargetPids(_options.InstrumentTargets);
        if (targetPids.Count == 0)
        {
            Warn("Instrumented mode enabled but no targets resolved.");
            return;
        }

        foreach (var pid in targetPids)
        {
            StartForPid(pid);
        }
    }

    private void StartForPid(int pid)
    {
        if (pid == Environment.ProcessId)
        {
            Warn($"Skipping instrumentation of current process (PID {pid}).");
            return;
        }

        if (!DetoursInjector.TryGetProcessArchitecture(pid, out var arch, out var archError))
        {
            Warn($"Instrumentation skipped for PID {pid}: {archError}");
            Meta.FailedTargets.Add($"pid:{pid}");
            return;
        }

        if (!DetoursInjector.TryResolveHookDll(arch, out var hookPath))
        {
            Warn($"Instrumentation DLL missing for PID {pid} ({arch}).");
            Meta.FailedTargets.Add($"pid:{pid}");
            return;
        }

        var pipeName = $"{PipePrefix}{pid}";
        var listener = new PipeListener(pid, pipeName);
        _listeners.Add(listener);
        listener.StartListening(HandlePipeEvent, Warn, _token);

        if (!DetoursInjector.TryInject(pid, hookPath!, out var injectError))
        {
            Warn($"Instrumentation injection failed for PID {pid}: {injectError}");
            listener.Dispose();
            _listeners.Remove(listener);
            Meta.FailedTargets.Add($"pid:{pid}");
            return;
        }

        Meta.InjectedPids.Add(pid);
        if (!Meta.HookDlls.Any(path => string.Equals(path, hookPath, StringComparison.OrdinalIgnoreCase)))
        {
            Meta.HookDlls.Add(hookPath!);
        }
    }

    private void HandlePipeEvent(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        InstrumentedEventPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<InstrumentedEventPayload>(line, _jsonOptions);
        }
        catch (Exception ex)
        {
            Warn($"Instrumentation payload parse failed: {ex.Message}");
            return;
        }

        if (payload == null)
        {
            return;
        }

        var evt = ConvertPayload(payload);
        if (evt == null)
        {
            return;
        }

        if (!RpcEventFilters.Passes(_options, evt))
        {
            return;
        }

        var noise = _noiseFilter.Evaluate(evt);
        if (noise != NoiseFilterResult.Pass)
        {
            return;
        }

        RpcEventEnricher.Enrich(evt, _inventory);
        _onEvent(evt);
    }

    private RpcCaptureEvent? ConvertPayload(InstrumentedEventPayload payload)
    {
        if (payload.ProcessId <= 0)
        {
            return null;
        }

        var timestamp = payload.TimestampFileTime.HasValue
            ? DateTimeOffset.FromFileTime(payload.TimestampFileTime.Value)
            : DateTimeOffset.Now;

        var eventToken = payload.Event?.Trim().ToLowerInvariant();
        var eventName = eventToken switch
        {
            "binding" => "instr_binding",
            "call" => "instr_call",
            _ => "instrumented"
        };
        var eventId = eventToken == "call" ? 7001 : 7000;

        var evt = new RpcCaptureEvent
        {
            Timestamp = timestamp,
            ProviderName = "instrumented",
            EventId = eventId,
            EventName = eventName,
            ProcessId = payload.ProcessId,
            ProcessName = _processCache.GetName(payload.ProcessId),
            OpNum = payload.OpNum,
            BindingString = payload.BindingString
        };

        ApplyBindingInfo(evt, payload.BindingString);
        return evt;
    }

    private static void ApplyBindingInfo(RpcCaptureEvent evt, string? bindingString)
    {
        var info = ParseBinding(bindingString);
        if (!string.IsNullOrWhiteSpace(info.ProtocolSequence))
        {
            evt.ProtocolSequence = info.ProtocolSequence;
        }

        if (!string.IsNullOrWhiteSpace(info.Transport))
        {
            evt.Transport = info.Transport;
        }

        if (!string.IsNullOrWhiteSpace(info.Endpoint))
        {
            evt.Endpoint = info.Endpoint;
        }

        if (!string.IsNullOrWhiteSpace(info.RemoteAddress))
        {
            evt.RemoteAddress = info.RemoteAddress;
        }

        if (info.RemotePort.HasValue)
        {
            evt.RemotePort = info.RemotePort;
        }
    }

    private static BindingInfo ParseBinding(string? bindingString)
    {
        var info = new BindingInfo();
        if (string.IsNullOrWhiteSpace(bindingString))
        {
            return info;
        }

        var text = bindingString.Trim();
        var colon = text.IndexOf(':');
        if (colon <= 0)
        {
            return info;
        }

        info.ProtocolSequence = text[..colon];
        var remainder = text[(colon + 1)..];
        var bracketStart = remainder.IndexOf('[');
        if (bracketStart >= 0)
        {
            var bracketEnd = remainder.IndexOf(']', bracketStart + 1);
            if (bracketEnd < 0)
            {
                bracketEnd = remainder.Length;
            }

            var networkAddress = remainder[..bracketStart];
            var endpoint = remainder.Substring(bracketStart + 1, bracketEnd - bracketStart - 1);

            info.RemoteAddress = string.IsNullOrWhiteSpace(networkAddress) ? null : networkAddress;
            info.Endpoint = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint;
        }
        else
        {
            info.RemoteAddress = string.IsNullOrWhiteSpace(remainder) ? null : remainder;
        }

        info.Transport = NormalizeTransport(info.ProtocolSequence) ?? NormalizeTransport(bindingString);
        if (string.Equals(info.Transport, "tcp", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(info.Endpoint) &&
            int.TryParse(info.Endpoint, out var port))
        {
            info.RemotePort = port;
        }

        return info;
    }

    private static string? NormalizeTransport(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var value = token.ToLowerInvariant();
        if (value.Contains("ncacn_ip_tcp") || value.Contains("ip_tcp"))
        {
            return "tcp";
        }

        if (value.Contains("ncacn_np") || value.Contains("namedpipe") || value.Contains("np"))
        {
            return "np";
        }

        if (value.Contains("ncalrpc") || value.Contains("lpc"))
        {
            return "lpc";
        }

        return null;
    }

    private List<int> ResolveTargetPids(IReadOnlyList<string> targets)
    {
        var pids = new List<int>();
        var seen = new HashSet<int>();

        foreach (var raw in targets)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var token = raw.Trim();
            if (int.TryParse(token, out var pid))
            {
                if (pid > 0 && seen.Add(pid))
                {
                    pids.Add(pid);
                }
                continue;
            }

            var name = token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? token[..^4]
                : token;

            try
            {
                var matches = Process.GetProcessesByName(name);
                if (matches.Length == 0)
                {
                    Warn($"Instrumentation target not found: {token}");
                    Meta.FailedTargets.Add(token);
                    continue;
                }

                foreach (var match in matches)
                {
                    if (match.Id > 0 && seen.Add(match.Id))
                    {
                        pids.Add(match.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                Warn($"Instrumentation target lookup failed for {token}: {ex.Message}");
                Meta.FailedTargets.Add(token);
            }
        }

        return pids;
    }

    private void Warn(string message)
    {
        Meta.Warnings.Add(message);
        _onWarning?.Invoke(message);
    }

    private sealed class PipeListener : IDisposable
    {
        private readonly int _pid;
        private readonly string _pipeName;
        private NamedPipeServerStream? _pipe;
        private Task? _task;

        public PipeListener(int pid, string pipeName)
        {
            _pid = pid;
            _pipeName = pipeName;
        }

        public void StartListening(Action<string> onLine, Action<string> onWarning, CancellationToken token)
        {
            _pipe = new NamedPipeServerStream(
                _pipeName,
                PipeDirection.In,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            _task = Task.Run(async () =>
            {
                try
                {
                    await _pipe.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(_pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                    while (!token.IsCancellationRequested)
                    {
                        var lineTask = reader.ReadLineAsync();
                        var line = await lineTask.WaitAsync(token);
                        if (line == null)
                        {
                            break;
                        }

                        onLine(line);
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch (IOException ex)
                {
                    onWarning($"Instrumentation pipe closed for PID {_pid}: {ex.Message}");
                }
                catch (Exception ex)
                {
                    onWarning($"Instrumentation pipe error for PID {_pid}: {ex.Message}");
                }
            }, token);
        }

        public void Dispose()
        {
            try
            {
                _pipe?.Dispose();
            }
            catch
            {
            }

            _pipe = null;
            _task = null;
        }
    }

    private sealed class BindingInfo
    {
        public string? ProtocolSequence { get; set; }
        public string? Transport { get; set; }
        public string? RemoteAddress { get; set; }
        public int? RemotePort { get; set; }
        public string? Endpoint { get; set; }
    }
}
