// Models payloads emitted by the instrumentation hook DLL.
using System.Text.Json.Serialization;

namespace ComMap.Instrumentation;

internal sealed class InstrumentedEventPayload
{
    [JsonPropertyName("event")]
    public string? Event { get; set; }

    [JsonPropertyName("ts")]
    public long? TimestampFileTime { get; set; }

    [JsonPropertyName("pid")]
    public int ProcessId { get; set; }

    [JsonPropertyName("tid")]
    public int ThreadId { get; set; }

    [JsonPropertyName("opnum")]
    public int? OpNum { get; set; }

    [JsonPropertyName("binding")]
    public string? BindingString { get; set; }
}
