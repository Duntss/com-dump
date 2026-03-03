# com_inventory.json parsing plans

Goal: parse `com_inventory.json` and build a "folder-like" view ordered by:
Client -> Interface -> CLSID -> Implementation -> TypeLib -> AppID
Each leaf node expands to show fields like Friendly name, AppID, InprocServer32,
LocalServer32, ThreadingModel, ProgID, TreatAs, Elevation, Implemented Categories, etc.

Notes from the sample file (validate against full schema):
- Top-level JSON object with `meta`, and large dictionaries like `clsid`, `interfaces`, and likely `typelib` and `appid`.
- `clsid` maps CLSID string -> array of entries (32/64-bit, HKLM/HKCU).

Common modeling idea (applies to every plan):
- Build a normalized in-memory model: `Node { Kind, Id, Name, Fields, Children }`.
- Sort children using case-insensitive, stable ordering; for CLSID entries sort by
  bitness, hive, then name.
- Provide output as (a) console tree, (b) generated folders/files, or (c) UI.

---

## Idea 1: .NET console tree (no external dependencies)

Tech:
- C# (.NET 8, already in repo)
- `System.Text.Json` for streaming parse

Dependencies:
- None (built-in BCL only)

APIs to use:
- `Utf8JsonReader` (streaming) OR `JsonDocument` (DOM) for mid-size memory use
- `System.IO` for output file writing

Plan:
1) Define minimal DTOs for each top-level section (CLSID, Interface, AppID, TypeLib).
2) Prefer streaming parse to avoid loading the 70MB file fully in memory.
3) Build a tree of nodes with the required order: Client -> Interface -> CLSID -> Implementation -> TypeLib -> AppID.
4) Render a tree in plain text (indentation or ASCII tree) to stdout or `com_inventory_tree.txt`.
5) Add a `--filter` option to limit to one CLSID/ProgID if needed.

Output example (console):
- [+] CLSID
  - {0000002f-...}
    - Friendly name: CLSID_RecordInfo
    - AppID: {....}
    - InprocServer32: C:\Windows\System32\oleaut32.dll
    - ThreadingModel: Both
    - ...

Pros: zero dependencies, easy to integrate.
Cons: plain console only, no interactive browsing.

---

## Idea 2: .NET TUI with Spectre.Console (interactive tree + search)

Tech:
- C# (.NET 8)
- `Spectre.Console` for interactive tree, color, filtering

Dependencies (NuGet):
- `Spectre.Console`
- Optional: `System.CommandLine` for CLI flags

APIs to use:
- `Spectre.Console.Tree` for hierarchical display
- `Spectre.Console.Prompt` for search/filter inputs

Plan:
1) Parse JSON (streaming or DOM).
2) Build a `Node` tree and render via `Tree` with colored labels by kind.
3) Add interactive commands: search CLSID/ProgID, toggle 32/64-bit, show anomalies only.
4) Export the current view to a text/markdown file for sharing.

Pros: readable "folder-like" view; good UX.
Cons: adds dependency; still console-based.

---

## Idea 3: Web viewer (Blazor Server or minimal ASP.NET + HTML)

Tech:
- C# (.NET 8)
- Blazor Server for fast UI, or minimal API + static HTML/JS

Dependencies (NuGet):
- `Microsoft.AspNetCore.App` (built-in)
- UI library optional: `MudBlazor` or `Radzen.Blazor` for tree controls

APIs to use:
- `System.Text.Json` for parsing
- Blazor components for tree + search + details panel

Plan:
1) Parse JSON on startup and build a model, or build an indexed cache on first request.
2) Serve a tree view: left pane for hierarchy, right pane for details.
3) Add filters for bitness/hive and a search box for CLSID/ProgID/AppID.
4) Provide export button to save the expanded node as JSON/Markdown.

Pros: best "nice view" with rich UI; easy browsing of large data.
Cons: more scaffolding; slightly heavier runtime.

---

## Idea 4: SQLite index + query + static exports

Tech:
- C# (.NET 8)
- `Microsoft.Data.Sqlite`

Dependencies (NuGet):
- `Microsoft.Data.Sqlite`
- Optional: `Dapper` for lightweight querying

APIs to use:
- `System.Text.Json` to parse
- `SqliteConnection` to store normalized tables (clsid, interface, appid, typelib)

Plan:
1) Parse JSON and insert into SQLite tables.
2) Create views that map to the required hierarchy (Client/Interface/CLSID/Implementation/TypeLib/AppID).
3) Generate a static report: `tree.md` and per-node detail files.
4) Optional: provide a small query CLI to print specific nodes on demand.

Pros: scalable, fast searches, reusable for future analysis.
Cons: more up-front modeling work; extra dependency.

---

## Idea 5: Python quick viewer (Rich + Textual)

Tech:
- Python 3
- `ijson` for streaming parse
- `rich` or `textual` for tree view

Dependencies:
- pip: `ijson`, `rich` (or `textual`)

Plan:
1) Stream-parse `com_inventory.json` with `ijson` to avoid memory spikes.
2) Build a tree model and display with Rich's Tree.
3) Optional: output HTML/Markdown with the same hierarchy.

Pros: fastest prototype; great terminal visuals.
Cons: separate runtime from the .NET project.

---

Recommendation if you want to stay in this repo:
- Start with Idea 1 (no dependencies) to validate the hierarchy and output.
- Upgrade to Idea 2 or 3 once the model is correct and you want a richer UX.
