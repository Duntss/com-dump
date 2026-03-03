// Writes raw ETW payloads for debugging missing or poor events.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Diagnostics.Tracing;

namespace ComMap.Etw;

internal sealed class PayloadDebugWriter : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly StreamWriter _writer;
    private readonly int _limit;
    private int _count;

    public PayloadDebugWriter(string path, int limit)
    {
        _limit = limit <= 0 ? 1 : limit;
        _writer = new StreamWriter(path);
    }

    public bool CanWrite => _count < _limit;

    public void Write(TraceEvent data, RpcCaptureEvent? parsed, string reason)
    {
        if (!CanWrite)
        {
            return;
        }

        var payload = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var payloadTypes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var names = data.PayloadNames;
        for (var i = 0; i < names.Length; i++)
        {
            var value = SafeToString(data.PayloadValue(i));
            payload[names[i]] = value;
            payloadTypes[names[i]] = data.PayloadValue(i)?.GetType().FullName;
        }

        string? formattedMessage = null;
        string? eventDataHex = null;
        int eventDataLength = 0;
        try
        {
            formattedMessage = data.FormattedMessage;
        }
        catch
        {
            formattedMessage = null;
        }

        try
        {
            eventDataLength = data.EventDataLength;
            if (eventDataLength > 0)
            {
                var bytes = data.EventData();
                eventDataHex = BitConverter.ToString(bytes);
            }
        }
        catch
        {
            eventDataLength = 0;
            eventDataHex = null;
        }

        var record = new
        {
            timestamp = data.TimeStamp.ToString("o"),
            provider = data.ProviderName,
            providerGuid = data.ProviderGuid.ToString("B"),
            eventId = (int)data.ID,
            eventName = string.IsNullOrWhiteSpace(data.EventName) ? data.OpcodeName : data.EventName,
            processId = data.ProcessID,
            threadId = data.ThreadID,
            reason,
            formattedMessage,
            eventDataLength,
            eventDataHex,
            payload,
            payloadTypes,
            parsed = parsed == null
                ? null
                : new
                {
                    parsed.Transport,
                    parsed.Endpoint,
                    parsed.InterfaceUuid,
                    parsed.OpNum,
                    parsed.MethodName,
                    parsed.LocalAddress,
                    parsed.LocalPort,
                    parsed.RemoteAddress,
                    parsed.RemotePort
                }
        };

        var json = JsonSerializer.Serialize(record, JsonOptions);
        _writer.WriteLine(json);
        _writer.Flush();
        _count++;
    }

    public void Dispose()
    {
        _writer.Dispose();
    }

    private static string? SafeToString(object? value)
    {
        if (value == null)
        {
            return null;
        }

        switch (value)
        {
            case Guid guid:
                return guid.ToString("B").ToLowerInvariant();
            case byte[] bytes:
                return bytes.Length == 0 ? "" : BitConverter.ToString(bytes);
            case Array array when array.Length > 0:
            {
                var items = new List<string>();
                foreach (var item in array)
                {
                    items.Add(item?.ToString() ?? "");
                    if (items.Count >= 32)
                    {
                        items.Add("...");
                        break;
                    }
                }

                return string.Join(",", items);
            }
            default:
                return value.ToString();
        }
    }
}

