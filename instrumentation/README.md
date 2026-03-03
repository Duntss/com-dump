# Instrumentation Hook DLL

This folder contains the native RPC hook DLL used by `--instrument`.

Build with Microsoft Detours (see `build_instrumentation.ps1`). The output
DLL should be named `com_map_instrument_x64.dll` or `com_map_instrument_x86.dll`
and placed under `instrumentation\\bin\\x64` or `instrumentation\\bin\\x86`.
