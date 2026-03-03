// Serializes inventory data to JSON outputs.
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ComMap.Model;

namespace ComMap.Export;

public static class JsonExporter
{
    public static void Write(string path, InventoryData data)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        var json = JsonSerializer.Serialize(data, options);
        File.WriteAllText(path, json);
    }

    public static void WriteTypeLib(string path, InventoryData data)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        var json = JsonSerializer.Serialize(data.TypeLib, options);
        File.WriteAllText(path, json);
    }
}

