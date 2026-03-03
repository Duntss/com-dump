// Streams RPC capture events to rotating JSONL/CSV files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ComMap;
using ComMap.Etw;

namespace ComMap.Export;

public sealed class RpcCaptureStreamWriter : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly RotatingLineWriter? _jsonWriter;
    private readonly RotatingLineWriter? _csvWriter;

    public RpcCaptureStreamWriter(string directory, Options options)
    {
        var format = string.IsNullOrWhiteSpace(options.CaptureFormat)
            ? "both"
            : options.CaptureFormat.Trim().ToLowerInvariant();
        var maxBytes = options.CaptureMaxMb > 0
            ? (long)options.CaptureMaxMb * 1024L * 1024L
            : long.MaxValue;
        var maxFiles = options.CaptureRotate;
        var flushInterval = options.CaptureFlushSeconds > 0
            ? TimeSpan.FromSeconds(options.CaptureFlushSeconds)
            : TimeSpan.Zero;

        if (format == "json" || format == "both")
        {
            _jsonWriter = new RotatingLineWriter(directory, "rpc_capture_stream", "jsonl", maxBytes, maxFiles, flushInterval, null);
        }

        if (format == "csv" || format == "both")
        {
            _csvWriter = new RotatingLineWriter(directory, "rpc_capture_stream", "csv", maxBytes, maxFiles, flushInterval, CsvHeader);
        }
    }

    public void Write(RpcCaptureEvent evt)
    {
        if (_jsonWriter != null)
        {
            var json = JsonSerializer.Serialize(evt, JsonOptions);
            _jsonWriter.WriteLine(json);
        }

        if (_csvWriter != null)
        {
            _csvWriter.WriteLine(BuildCsvRow(evt));
        }
    }

    public void Dispose()
    {
        _jsonWriter?.Dispose();
        _csvWriter?.Dispose();
    }

    private static string BuildCsvRow(RpcCaptureEvent evt)
    {
        var row = new[]
        {
            evt.Timestamp.ToString("o"),
            evt.ProviderName,
            evt.EventId.ToString(),
            evt.EventName ?? "",
            evt.ProcessId.ToString(),
            evt.ProcessName ?? "",
            evt.Transport ?? "",
            evt.ProtocolSequence ?? "",
            evt.LocalAddress ?? "",
            evt.LocalPort?.ToString() ?? "",
            evt.RemoteAddress ?? "",
            evt.RemotePort?.ToString() ?? "",
            evt.Endpoint ?? "",
            evt.BindingString ?? "",
            evt.InterfaceUuid ?? "",
            evt.InterfaceName ?? "",
            evt.InterfaceVersion ?? "",
            evt.OpNum?.ToString() ?? "",
            evt.MethodName ?? "",
            evt.ProxyStubClsid ?? "",
            evt.ProxyStubClsid32 ?? "",
            evt.TypeLibGuid ?? "",
            evt.TypeLibVersion ?? "",
            evt.Clsid ?? "",
            evt.ClsidName ?? "",
            evt.AppId ?? "",
            evt.AppIdName ?? "",
            evt.ClientProcessId?.ToString() ?? "",
            evt.ClientProcessName ?? "",
            evt.ServerProcessId?.ToString() ?? "",
            evt.ServerProcessName ?? "",
            evt.CorrelationId ?? "",
            JoinServices(evt.Services),
            JoinServices(evt.ClientServices),
            JoinServices(evt.ServerServices)
        };

        return string.Join(",", row.Select(Escape));
    }

    private static string Escape(string value)
    {
        if (value.Contains('"'))
        {
            value = value.Replace("\"", "\"\"");
        }

        if (value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value}\"";
        }

        return value;
    }

    private static string JoinServices(IReadOnlyList<string>? services)
    {
        if (services == null || services.Count == 0)
        {
            return "";
        }

        return string.Join(";", services);
    }

    private static string CsvHeader => string.Join(",", new[]
    {
        "timestamp",
        "provider",
        "event_id",
        "event_name",
        "pid",
        "process",
        "transport",
        "protocol_sequence",
        "local_address",
        "local_port",
        "remote_address",
        "remote_port",
        "endpoint",
        "binding_string",
        "interface_uuid",
        "interface_name",
        "interface_version",
        "opnum",
        "method_name",
        "proxystub_clsid",
        "proxystub_clsid32",
        "typelib_guid",
        "typelib_version",
        "clsid",
        "clsid_name",
        "appid",
        "appid_name",
        "client_pid",
        "client_process",
        "server_pid",
        "server_process",
        "correlation_id",
        "services",
        "client_services",
        "server_services"
    });
}

internal sealed class RotatingLineWriter : IDisposable
{
    private readonly string _directory;
    private readonly string _baseName;
    private readonly string _extension;
    private readonly long _maxBytes;
    private readonly int _maxFiles;
    private readonly TimeSpan _flushInterval;
    private readonly Encoding _encoding = new UTF8Encoding(false);
    private readonly List<string> _files = new();
    private readonly string? _headerLine;
    private readonly DateTimeOffset _startTime = DateTimeOffset.Now;
    private StreamWriter? _writer;
    private long _bytesWritten;
    private int _sequence;
    private DateTimeOffset _lastFlush = DateTimeOffset.UtcNow;

    public RotatingLineWriter(string directory, string baseName, string extension, long maxBytes, int maxFiles, TimeSpan flushInterval, string? headerLine)
    {
        _directory = directory;
        _baseName = baseName;
        _extension = extension;
        _maxBytes = maxBytes <= 0 ? long.MaxValue : maxBytes;
        _maxFiles = maxFiles;
        _flushInterval = flushInterval;
        _headerLine = headerLine;
    }

    public void WriteLine(string line)
    {
        EnsureOpen();
        if (_writer == null)
        {
            return;
        }

        _writer.WriteLine(line);
        _bytesWritten += _encoding.GetByteCount(line) + Environment.NewLine.Length;

        if (_flushInterval > TimeSpan.Zero && DateTimeOffset.UtcNow - _lastFlush >= _flushInterval)
        {
            _writer.Flush();
            _lastFlush = DateTimeOffset.UtcNow;
        }

        if (_bytesWritten >= _maxBytes)
        {
            Rotate();
        }
    }

    public void Dispose()
    {
        _writer?.Flush();
        _writer?.Dispose();
        _writer = null;
    }

    private void EnsureOpen()
    {
        if (_writer != null)
        {
            return;
        }

        OpenNewFile();
    }

    private void Rotate()
    {
        _writer?.Flush();
        _writer?.Dispose();
        _writer = null;
        OpenNewFile();
    }

    private void OpenNewFile()
    {
        _sequence++;
        var stamp = _startTime.ToString("yyyyMMdd_HHmmss");
        var fileName = $"{_baseName}_{stamp}_{_sequence:0000}.{_extension}";
        var path = Path.Combine(_directory, fileName);

        _writer = new StreamWriter(path, false, _encoding);
        _bytesWritten = 0;

        if (!string.IsNullOrWhiteSpace(_headerLine))
        {
            _writer.WriteLine(_headerLine);
            _bytesWritten += _encoding.GetByteCount(_headerLine) + Environment.NewLine.Length;
        }

        _files.Add(path);
        if (_maxFiles > 0 && _files.Count > _maxFiles)
        {
            var toDelete = _files[0];
            _files.RemoveAt(0);
            try
            {
                if (File.Exists(toDelete))
                {
                    File.Delete(toDelete);
                }
            }
            catch
            {
                // Ignore rotation delete errors.
            }
        }
    }
}

