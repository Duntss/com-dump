// Defines CLI and scan options for inventory and ETW capture.
using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace ComMap;

/// <summary>
/// Configuration options for the COM Map scanner.
/// </summary>
public class Options
{
    /// <summary>Output directory for generated files.</summary>
    public string OutputDir { get; set; } = ".";
    
    /// <summary>Include HKCU/Software/Classes views in addition to HKLM.</summary>
    public bool IncludeUserHkcu { get; set; }
    
    /// <summary>Scan TypeLib registry (slower operation).</summary>
    public bool IncludeTypeLib { get; set; }
    
    /// <summary>Hash algorithm for server binaries: none or sha256.</summary>
    public string Hash { get; set; } = "none";
    
    /// <summary>Enable verbose output.</summary>
    public bool Verbose { get; set; }

    /// <summary>Returns true if SHA-256 hashing is enabled.</summary>
    public bool HashSha256 => Hash.Equals("sha256", StringComparison.OrdinalIgnoreCase);

    // ETW Observe Mode Options
    public bool Observe { get; set; }
    public bool DiscoverProviders { get; set; }
    public List<string> Providers { get; } = new();
    public int? DurationSeconds { get; set; }
    public bool RemoteOnly { get; set; } = true;
    public string? ProcessFilter { get; set; }
    public string? IpFilter { get; set; }
    public string? TransportFilter { get; set; }
    public string? InterfaceFilter { get; set; }
    public string? MethodFilter { get; set; }
    public string? BindingFilter { get; set; }
    public List<string> InstrumentTargets { get; } = new();
    public bool TopTalkers { get; set; }
    public string? JsonPath { get; set; }
    public string? CsvPath { get; set; }

    public List<string> AllowServices { get; } = new();
    public List<string> DenyServices { get; } = new();
    public int? RateLimitPerSecond { get; set; }
    public int? SampleEvery { get; set; }
    public int TopWindowSeconds { get; set; } = 60;

    public string? CaptureDir { get; set; }
    public string CaptureFormat { get; set; } = "both";
    public int CaptureMaxMb { get; set; } = 50;
    public int CaptureRotate { get; set; } = 5;
    public int CaptureFlushSeconds { get; set; } = 5;
    public bool DebugPayload { get; set; }
    public int DebugPayloadLimit { get; set; } = 200;

    /// <summary>
    /// Validates option combinations and returns error messages.
    /// </summary>
    /// <returns>List of validation error messages, empty if valid.</returns>
    public List<string> Validate()
    {
        var errors = new List<string>();

        if (RateLimitPerSecond.HasValue && RateLimitPerSecond.Value <= 0)
        {
            errors.Add("--rate-limit must be a positive integer.");
        }
        
        if (SampleEvery.HasValue && SampleEvery.Value <= 0)
        {
            errors.Add("--sample must be a positive integer.");
        }

        if (TopWindowSeconds <= 0)
        {
            errors.Add("--top-window must be a positive integer.");
        }

        if (DebugPayloadLimit <= 0)
        {
            errors.Add("--debug-payload-limit must be a positive integer.");
        }
        
        return errors;
    }
}

public class RegistryContext
{
    public RegistryContext(RegistryHive hive, string hiveName, RegistryView view, int bitness)
    {
        Hive = hive;
        HiveName = hiveName;
        View = view;
        Bitness = bitness;
    }

    public RegistryHive Hive { get; }
    public string HiveName { get; }
    public RegistryView View { get; }
    public int Bitness { get; }
}

