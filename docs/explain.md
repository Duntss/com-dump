# explain.md

This document explains how `com_map` works inside Windows and how its inputs are processed.

## Purpose

`com_map` scans the Windows registry to build a COM/COM+ inventory (CLSID, AppID, Interface, TypeLib). It separates 32-bit vs 64-bit views, enriches server binaries, and exports JSON/CSV/TXT reports.

## Inputs

### CLI options

- `--out <dir>`
  Output directory for all generated files.
- `--include-user-hkcu`
  Also scan `HKCU\Software\Classes` (user overrides). Default is HKLM only.
- `--include-typelib`
  Scan TypeLib registry entries (slower). This is registry-only, no IDL extraction.
- `--hash sha256`
  Compute SHA-256 for resolved server binaries (DLL/EXE). Default is `none`.
- `--verbose`
  Print progress and output paths.

### Execution environment

- Windows only. The scanner uses Windows registry APIs and kernel32 path helpers.
- Runs locally. No remote or ETW/runtime scans.

## What the scanner reads in Windows

### Registry views (bitness)

COM data is stored in two registry views. The scanner queries both:

- 64-bit view (native):
  - `HKLM\Software\Classes\CLSID`
  - `HKLM\Software\Classes\Interface`
  - `HKLM\Software\Classes\TypeLib`
  - `HKLM\Software\Classes\AppID`

- 32-bit view (WOW6432Node):
  - `HKLM\Software\Classes\WOW6432Node\CLSID`
  - `HKLM\Software\Classes\WOW6432Node\Interface`
  - `HKLM\Software\Classes\WOW6432Node\TypeLib`
  - `HKLM\Software\Classes\WOW6432Node\AppID`

If `--include-user-hkcu` is provided, the same structure under `HKCU\Software\Classes` is scanned.

### CLSID scan

For each CLSID key:

- Friendly name (default value)
- `AppID` (GUID)
- `InprocServer32` (DLL)
- `InprocHandler32` (handler)
- `LocalServer32` (EXE)
- `LocalService`
- `ThreadingModel`
- `ProgID` / `VersionIndependentProgID`
- `TreatAs` / `AutoTreatAs`
- `Elevation` details (`Enabled`, `IconReference`)
- Implemented Categories

The scanner normalizes GUIDs to lowercase `{xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx}`.

### AppID scan

For each AppID key:

- Friendly name (default value)
- `LocalService`
- `ServiceParameters`
- `DllSurrogate`
- `RunAs`
- `LaunchPermission` (presence)
- `AccessPermission` (presence)
- `AuthenticationLevel` / `ImpersonationLevel`

`LocalService` is resolved to an image path from:
`HKLM\SYSTEM\CurrentControlSet\Services\<ServiceName>\ImagePath`.

### Interface scan

For each Interface (IID) key:

- Friendly name (default value)
- `ProxyStubClsid32` / `ProxyStubClsid`
- `NumMethods`
- `TypeLib` and `Version`
- `BaseInterface`
- `AsynchronousInterface`

### TypeLib scan (optional)

If `--include-typelib` is enabled, it reads:

- `HKLM\Software\Classes\TypeLib\{TLB}\{ver}\0\win32`
- `HKLM\Software\Classes\TypeLib\{TLB}\{ver}\0\win64`

It captures registry paths and metadata only (no COM loading/parsing).

## How path resolution works (server binaries)

COM server paths can be absolute, relative, or just module names.

For each server entry (`InprocServer32`, `LocalServer32`, `InprocHandler32`):

1) **Raw path**
   - Stored exactly as found in the registry (`serverPathRaw`).
2) **Expanded path**
   - Environment variables expanded, slashes normalized, quotes trimmed (`serverPathExpanded`).
3) **Resolved path**
   - Final absolute path (`serverPathResolved`). Resolution uses:
     - absolute path normalization, or
     - `SearchPathW` for bare module names, or
     - `System32` / `SysWOW64` lookup based on bitness.
4) **Resolution method**
   - `absolute`, `expanded_env`, `searchpath`, `system32`, `syswow64`, or `unresolved`.
5) **Existence check**
   - File existence is validated only on the resolved path.

### Why this matters

Many COM registrations store only a module name like `combase.dll`. Without system path resolution, these appear as missing. The resolver maps them to:

- 64-bit: `C:\Windows\System32\combase.dll`
- 32-bit: `C:\Windows\SysWOW64\combase.dll`

## Server type deduction

Each CLSID gets `serverType` and `serverTypes[]`:

- `inproc` if `InprocServer32` exists
- `localserver` if `LocalServer32` exists
- `inproc_handler` if `InprocHandler32` exists
- `service` if AppID links to a `LocalService`
- `unknown` otherwise

When multiple are present, `serverTypes[]` captures all, and `serverType` uses the first in priority order.

## Anomalies

The scanner records anomalies to reduce false positives and highlight risks:

- `guid_invalid` registry GUID value or key name is malformed
- `appid_missing` CLSID references an AppID that does not exist in the same view
- `proxystub_missing` Interface missing proxy/stub CLSID
- `typelib_missing` Interface references a TypeLib GUID not found in registry
- `server_path_unresolved` cannot resolve a usable absolute server path
- `server_path_missing` resolved path is absolute but file does not exist
- `dangling_registration` resolved path missing (potential broken registration)

## Outputs

### JSON

- `com_inventory.json`
  - Full inventory with indexes and stats.
  - Includes `clsid64/clsid32`, `appid64/appid32`, `interfaces64/interfaces32` for direct per-view lookups.

### CSV

- `com_inventory_clsid.csv` one row per CLSID (server, AppID, bitness, paths)
- `com_inventory_interfaces.csv` one row per IID
- `com_inventory_appid.csv` one row per AppID

### Report

- `com_inventory_report.txt` readable summary (counts, server types, top server paths, anomalies)

### Optional

- `com_inventory_typelib.json` only when `--include-typelib` is used

## Example run

```
dotnet run -- --out . --include-typelib --hash sha256 --verbose
```
