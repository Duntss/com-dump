// Extracts file version/signature details and optional SHA-256 hashes.
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace ComMap.Resolver;

/// <summary>
/// Information about a file's signature, version, and hash.
/// </summary>
public class FileSignatureInfo
{
    /// <summary>True if the file exists on disk.</summary>
    public bool Exists { get; set; }
    
    /// <summary>File version from the version resource.</summary>
    public string? FileVersion { get; set; }
    
    /// <summary>Company name from the version resource.</summary>
    public string? CompanyName { get; set; }
    
    /// <summary>Product name from the version resource.</summary>
    public string? ProductName { get; set; }
    
    /// <summary>SHA-256 hash of the file contents (lowercase hex).</summary>
    public string? Sha256 { get; set; }
}

/// <summary>
/// Extracts version info and computes hashes for executable files.
/// </summary>
public static class SignatureResolver
{
    /// <summary>
    /// Gets version info and optionally SHA-256 hash for a file.
    /// </summary>
    /// <param name="path">Full path to the file.</param>
    /// <param name="hashSha256">If true, compute SHA-256 hash.</param>
    /// <returns>File signature information.</returns>
    public static FileSignatureInfo GetFileInfo(string? path, bool hashSha256)
    {
        var info = new FileSignatureInfo();
        if (string.IsNullOrWhiteSpace(path))
        {
            return info;
        }

        try
        {
            if (!File.Exists(path))
            {
                info.Exists = false;
                return info;
            }

            info.Exists = true;
            var versionInfo = FileVersionInfo.GetVersionInfo(path);
            info.FileVersion = versionInfo.FileVersion;
            info.CompanyName = versionInfo.CompanyName;
            info.ProductName = versionInfo.ProductName;

            if (hashSha256)
            {
                using var stream = File.OpenRead(path);
                using var sha256 = SHA256.Create();
                var hash = sha256.ComputeHash(stream);
                info.Sha256 = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }
        catch
        {
            return info;
        }

        return info;
    }
}

