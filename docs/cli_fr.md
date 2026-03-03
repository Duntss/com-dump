# com_map - CLI (FR)

Ce document liste chaque argument avec une description courte et un exemple de commande.

Les exemples utilisent `dotnet run --` depuis la racine du repo. Remplacez par `com_map.exe` si vous utilisez le binaire.

## Inventaire (registry)

| Argument | Description | Exemple |
| --- | --- | --- |
| `--out <dir>` | Dossier de sortie pour les fichiers generes. | `dotnet run -- --out .\out` |
| `--include-user-hkcu` | Inclut les vues HKCU\Software\Classes. | `dotnet run -- --include-user-hkcu` |
| `--include-typelib` | Scanne la registry TypeLib (plus lent). | `dotnet run -- --include-typelib` |
| `--hash <none|sha256>` | Calcule le hash des binaires serveurs. | `dotnet run -- --hash sha256` |
| `--verbose` | Log plus verbeux pendant le scan. | `dotnet run -- --verbose` |

## Observation ETW (RPC/COM)

| Argument | Description | Exemple |
| --- | --- | --- |
| `--observe` | Demarre la capture ETW. | `dotnet run -- --observe --duration 10` |
| `--discover-providers` | Liste les providers ETW via logman. | `dotnet run -- --discover-providers` |
| `--provider <name|guid>` | Ajoute un provider ETW (repeatable). | `dotnet run -- --observe --provider Microsoft-Windows-RPC` |
| `--duration <sec>` | Capture N secondes puis stop. | `dotnet run -- --observe --duration 30` |
| `--remote-only` | Garde seulement ncacn_ip_tcp (defaut). | `dotnet run -- --observe --remote-only` |
| `--process <name|pid>` | Filtre par process (nom ou PID). | `dotnet run -- --observe --process lsass` |
| `--interface <uuid>` | Filtre par IID. | `dotnet run -- --observe --interface {00000000-0000-0000-C000-000000000046}` |
| `--method <name|opnum>` | Filtre par nom de methode ou opnum. | `dotnet run -- --observe --method 3` |
| `--binding <string>` | Filtre par binding ou protocol sequence. | `dotnet run -- --observe --binding ncacn_ip_tcp` |
| `--instrument <proc|pid>` | Active le mode instrumente (repeatable, virgules ok). | `dotnet run -- --observe --instrument lsass,svchost` |
| `--ip <addr>` | Filtre par IP distante. | `dotnet run -- --observe --ip 10.0.0.5` |
| `--transport <tcp|np|lpc|all>` | Filtre par transport. | `dotnet run -- --observe --transport np` |
| `--include-local` | Inclut ncalrpc/ncacn_np (desactive remote-only). | `dotnet run -- --observe --include-local` |
| `--all-transports` | Alias de --include-local. | `dotnet run -- --observe --all-transports` |
| `--json <path>` | Exporte la capture en JSON. | `dotnet run -- --observe --duration 10 --json .\rpc_capture.json` |
| `--csv <path>` | Exporte la capture en CSV. | `dotnet run -- --observe --duration 10 --csv .\rpc_capture.csv` |
| `--top` | Affiche le resume top talkers. | `dotnet run -- --observe --duration 10 --top` |
| `--top-window <sec>` | Fenetre glissante pour top talkers. | `dotnet run -- --observe --top --top-window 120` |
| `--allow-service <name>` | Allow list services (repeatable). | `dotnet run -- --observe --allow-service RpcSs` |
| `--deny-service <name>` | Deny list services (repeatable). | `dotnet run -- --observe --deny-service DcomLaunch` |
| `--rate-limit <n>` | Max events/sec par process+transport. | `dotnet run -- --observe --rate-limit 200` |
| `--sample <n>` | Garde 1 event sur N. | `dotnet run -- --observe --sample 10` |

## Capture en streaming (rotation)

| Argument | Description | Exemple |
| --- | --- | --- |
| `--capture-dir <dir>` | Active la capture en streaming. | `dotnet run -- --observe --capture-dir .\captures` |
| `--capture-format <json|csv|both>` | Format de sortie du streaming. | `dotnet run -- --observe --capture-dir .\captures --capture-format both` |
| `--capture-max-mb <n>` | Rotation quand le fichier depasse N MB. | `dotnet run -- --observe --capture-dir .\captures --capture-max-mb 100` |
| `--capture-rotate <n>` | Garde N fichiers (0 = illimite). | `dotnet run -- --observe --capture-dir .\captures --capture-rotate 10` |
| `--capture-flush <sec>` | Flush toutes les N secondes (0 = disable). | `dotnet run -- --observe --capture-dir .\captures --capture-flush 5` |

## Debug et aide

| Argument | Description | Exemple |
| --- | --- | --- |
| `--debug-payload` | Ecrit les payloads bruts pour events incomplets. | `dotnet run -- --observe --duration 10 --debug-payload` |
| `--debug-payload-limit <n>` | Limite le nombre de payloads debug. | `dotnet run -- --observe --duration 10 --debug-payload --debug-payload-limit 500` |
| `--help` / `-h` / `/?` | Affiche l'aide CLI. | `dotnet run -- --help` |
