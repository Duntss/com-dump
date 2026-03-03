// Best-effort cache to enrich ETW events with instrumented data.
using System;
using System.Collections.Generic;
using ComMap.Etw;

namespace ComMap.Instrumentation;

internal sealed class InstrumentedEventCache
{
    private readonly TimeSpan _window;
    private readonly Dictionary<int, RpcCaptureEvent> _lastByPid = new();
    private readonly object _lock = new();

    public InstrumentedEventCache(TimeSpan window)
    {
        _window = window;
    }

    public void Add(RpcCaptureEvent evt)
    {
        if (evt == null || evt.ProcessId <= 0)
        {
            return;
        }

        lock (_lock)
        {
            _lastByPid[evt.ProcessId] = evt;
        }
    }

    public void Enrich(RpcCaptureEvent evt)
    {
        if (evt == null || evt.ProcessId <= 0)
        {
            return;
        }

        RpcCaptureEvent? cached;
        lock (_lock)
        {
            if (!_lastByPid.TryGetValue(evt.ProcessId, out cached))
            {
                return;
            }
        }

        if (cached == null)
        {
            return;
        }

        var delta = evt.Timestamp - cached.Timestamp;
        if (delta.Duration() > _window)
        {
            return;
        }

        if (!evt.OpNum.HasValue && cached.OpNum.HasValue)
        {
            evt.OpNum = cached.OpNum;
            if (string.IsNullOrWhiteSpace(evt.MethodName))
            {
                evt.MethodName = cached.MethodName;
            }
        }

        if (string.IsNullOrWhiteSpace(evt.BindingString) && !string.IsNullOrWhiteSpace(cached.BindingString))
        {
            evt.BindingString = cached.BindingString;
        }

        if (string.IsNullOrWhiteSpace(evt.ProtocolSequence) && !string.IsNullOrWhiteSpace(cached.ProtocolSequence))
        {
            evt.ProtocolSequence = cached.ProtocolSequence;
        }

        if (string.IsNullOrWhiteSpace(evt.Transport) && !string.IsNullOrWhiteSpace(cached.Transport))
        {
            evt.Transport = cached.Transport;
        }

        if (string.IsNullOrWhiteSpace(evt.Endpoint) && !string.IsNullOrWhiteSpace(cached.Endpoint))
        {
            evt.Endpoint = cached.Endpoint;
        }

        if (string.IsNullOrWhiteSpace(evt.RemoteAddress) && !string.IsNullOrWhiteSpace(cached.RemoteAddress))
        {
            evt.RemoteAddress = cached.RemoteAddress;
        }

        if (!evt.RemotePort.HasValue && cached.RemotePort.HasValue)
        {
            evt.RemotePort = cached.RemotePort;
        }
    }

    public static bool IsInstrumentedEvent(RpcCaptureEvent evt)
    {
        return string.Equals(evt.ProviderName, "instrumented", StringComparison.OrdinalIgnoreCase);
    }
}
