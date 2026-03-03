# Roadmap - COM/DCOM/RPC Observer (Post-V3)

## Context
You already have live RPC/COM observation with transport coverage (tcp/np/lpc), filters, and inventory correlation. The next roadmap focuses on deeper visibility for method-level calls, interface versions, and stronger client/server correlation, while keeping performance and usability intact, with a tcpdump-like output aligned to:
- identifiant de process
- numero d'interface COM (IID) + version
- protocol transport (pipe/unpipe, lpc, tcp) defini sur le client (CreateRPCClient) + endpoint
- payload fonction appelee (opnum -> method name)

## Status (Completed)
- V1 Remote-only capture (ncacn_ip_tcp)
- V2 IID/CLSID/AppID correlation
- V3 Transports + noise reduction + UX

## Goals for the next phases
- Rendu tcpdump-like stable: identifiant de process, interface IID + version, transport (pipe/unpipe/lpc/tcp) + endpoint, payload fonction appelee.
- Show "payload function called" as a resolved method name when possible.
- Show COM interface version (major.minor) when available.
- Make transport/binding details explicit (pipe/unpipe/lpc/tcp + endpoint).
- Improve internal vs external correlation with clear, consistent event models.

## Sortie tcpdump-like (champs demandes)
- `pid` / `process` (identifiant de process)
- `interface_uuid` (numero d'interface COM) + `interface_version` (major.minor)
- `transport` (tcp/np/lpc) + `protocol_sequence` + `endpoint` (pipe/unpipe/lpc)
- `opnum` + `method_name` (payload fonction appelee)

## V4 - Method-level payload (opnum -> method name)
**Objective**: expose RPC opnum and map it to an interface method name using TypeLib metadata.

### Tasks
- Extract `opnum` from RPC events when present.
- Resolve `opnum` to method name via TypeLib (best effort).
- Display `opnum` and `method_name` in live view and exports.
- Add a validation workflow for one known interface on a test machine.

### Definition of Done
- At least one interface shows `opnum` in live view.
- At least one interface resolves `opnum` -> `method_name`.

## V5 - Binding + interface version visibility
**Objective**: make client-selected transport/binding and interface version visible (ex: CreateRPCClient path).

### Tasks
- Capture interface version (major.minor) when available.
- Capture binding string and protocol sequence where possible (client-selected).
- Normalize transport naming (tcp/np/lpc) and endpoint fields (pipe/unpipe/lpc).
- Display binding details in live view and exports.

### Definition of Done
- Interface version appears in events when provided by providers.
- Binding details are shown for tcp/np/lpc consistently.

## V6 - Client/server pairing and session correlation
**Objective**: correlate client and server events into a single logical call flow.

### Tasks
- Identify client and server PIDs for the same RPC call where possible.
- Add correlation keys (call id, activity id, or equivalent).
- Provide a summarized "call view" with both sides joined.

### Definition of Done
- At least one end-to-end call path is shown with both client and server context.

## V7 - Instrumented mode (Detours)
**Objective**: add an optional deep-visibility mode by instrumenting user-mode RPC/COM APIs, to capture client-selected binding details and missing opnum.

### Tasks
- Build a minimal Detours-based hook DLL.
- Hook client binding creation (ex: CreateRPCClient if present) to capture transport/endpoint.
- Hook binding-related APIs to capture exact client-selected transport and endpoint.
- Hook client call entry points to capture `opnum` when ETW is missing it.
- Provide a safe opt-in switch for instrumented mode.

### Definition of Done
- Instrumented mode can be enabled and disabled without crashes.
- Captures binding details and `opnum` in at least one target process.

## V8 - Protocol-aware parsing (MS-RPCE)
**Objective**: decode key MS-RPCE frames to enrich fields when ETW is incomplete.

### Tasks
- Parse BIND and REQUEST headers to extract interface UUID, version, and opnum.
- Cross-check parser output with ETW fields for consistency.
- Add a validation suite with known-capture fixtures.

### Definition of Done
- Parser extracts IID/version/opnum from at least one capture.
- Mismatch detection is logged and actionable.

## Data model updates (planned)
- `pid` / `process` (identifiant de process)
- `interface_uuid`
- `interface_version`
- `opnum`
- `method_name`
- `binding_string`
- `protocol_sequence`
- `transport`
- `endpoint`
- `client_pid`, `server_pid`
- `correlation_id`

## CLI additions (planned)
- `--method <name|opnum>` filter by method name or opnum.
- `--binding <string>` filter by binding/protocol sequence.
- `--instrument <process|pid>` enable instrumented mode.

## Risks
- Instrumentation complexity and stability (Detours).
- ETW provider limitations for opnum or version fields.
- Parsing network frames adds complexity and CPU cost.

## Validation
- Known interface: verify `opnum` -> method mapping via TypeLib.
- Cross-check with `Get-Process`, `Get-NetTCPConnection`, and captured exports.
