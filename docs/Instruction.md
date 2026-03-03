# instruction.md — Pipeline 1 : Inventaire COM “registry-first” (local scanner)

Objectif : construire un scanner local Windows qui produit un inventaire **COM/COM+** exploitable (CLSID/AppID/serveurs/Interfaces/TypeLib), en distinguant **32-bit vs 64-bit**, et en exportant **JSON + CSV + rapport texte**.

---

## 0) Livrables attendus

- `com_inventory.json` : structure complète (par CLSID) + index inversés.
- `com_inventory_clsid.csv` : 1 ligne par CLSID (serveur, AppID, bitness, chemins).
- `com_inventory_interfaces.csv` : 1 ligne par IID (ProxyStub, TypeLib, etc.).
- `com_inventory_report.txt` : résumé lisible + stats + anomalies.
- Optionnel : `com_inventory_typelib.json` : détails d’IDL extraits des TLB (si faisable).

---

## 1) Définition du scope et des règles

### 1.1 Définir “objet COM” pour le scan
Inclure :
- CLSID enregistrés (classes COM)
- AppID (config d’application COM/DCOM)
- Interfaces (IIDs) + info de marshaling/proxy-stub
- TypeLib (TLB) si résolvable

Exclure (au départ) :
- Activation “runtime” (ETW) — ce sera pipeline 2
- DCOM remote scan — hors-scope

### 1.2 Définir les vues registry à scanner
Deux “views” distinctes :

**64-bit view (native)**
- `HKLM\Software\Classes\CLSID`
- `HKLM\Software\Classes\Interface`
- `HKLM\Software\Classes\TypeLib`
- `HKLM\Software\Classes\AppID`

**32-bit view (WOW6432Node)**
- `HKLM\Software\Classes\WOW6432Node\CLSID`
- `HKLM\Software\Classes\WOW6432Node\Interface`
- `HKLM\Software\Classes\WOW6432Node\TypeLib`
- `HKLM\Software\Classes\WOW6432Node\AppID`

> Note : ne pas se reposer uniquement sur `HKCR` (fusion HKLM/HKCU) pour un inventaire système ; on peut l’ajouter plus tard pour inclure les surcharges utilisateur.

---

## 2) Architecture logicielle (proposée)

### 2.1 Modules
- `registry/` : lecture registry + helpers WOW64 view
- `model/` : structs (CLSIDEntry, AppIDEntry, InterfaceEntry, TypeLibEntry)
- `resolver/` :
  - `path_resolver` (expand env vars, system32/syswow64)
  - `service_resolver` (LocalService -> service info)
  - `signature_resolver` (hash, version info, publisher)
- `export/` : JSON/CSV/TXT
- `main` : orchestration + CLI

### 2.2 CLI
- `--out <dir>`
- `--include-user-hkcu` (optionnel)
- `--include-typelib` (on/off, coûteux)
- `--hash` (none|sha256) pour binaires
- `--verbose`

---

## 3) Étapes de développement

## 3.1 Étape A — Scanner CLSID (base)
### A.1 Énumérer toutes les clés CLSID
- 64-bit view : `HKLM\Software\Classes\CLSID\{GUID}`
- 32-bit view : `HKLM\Software\Classes\WOW6432Node\CLSID\{GUID}`

Pour chaque CLSID :
- `Default` (nom friendly)
- `AppID` (valeur GUID si présent)
- `InprocServer32` (chemin DLL)
  - `ThreadingModel`
- `InprocHandler32` (rare mais utile)
- `LocalServer32` (chemin EXE)
- `LocalService` (souvent sous AppID, mais parfois présent ailleurs)
- `TreatAs`
- `Elevation` (si présent)
- `Implemented Categories` (catégories COM)
- `ProgID` / `VersionIndependentProgID` (si présent)

Sortie modèle :
- `CLSIDEntry { clsid, name, bitness(32/64), server_type(inproc/localserver/service/none), server_path, threading_model, appid, progid, categories[], flags… }`

### A.2 Normaliser les GUID
- Toujours stocker en format canonique : `{xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx}` en lowercase.
- Toujours valider le format (regex + tentative de parse GUID).
- Si invalid → log “anomaly”.

### A.3 Déduire le “server_type”
- `InprocServer32` → `inproc`
- `LocalServer32` → `localserver`
- `AppID` + `LocalService` → `service`
- sinon `unknown`

### A.4 Stats et sanity checks
- Nombre total de CLSID (32/64)
- Combien ont InprocServer32 / LocalServer32 / AppID
- Top 10 des chemins de serveurs les plus fréquents (dllhost, svchost, etc.)

---

## 3.2 Étape B — Scanner AppID (sécurité / activation)
### B.1 Énumérer AppID
- 64: `HKLM\Software\Classes\AppID\{GUID}`
- 32: `HKLM\Software\Classes\WOW6432Node\AppID\{GUID}`

Champs utiles :
- `Default` (nom)
- `LocalService` (nom service)
- `ServiceParameters`
- `DllSurrogate` (ex: `""` ou chemin)
- `RunAs` / `ActivateAsActivator` / `LaunchPermission` / `AccessPermission` (si présents)
- `AuthenticationLevel` / `ImpersonationLevel` (si présents)

Sortie :
- `AppIDEntry { appid, name, bitness, local_service, dll_surrogate, run_as, permissions_present(bool), authn_level, impersonation_level }`

### B.2 Lier CLSID → AppID
- Pour chaque CLSIDEntry si `appid` non-null :
  - pointer vers AppIDEntry (même view si possible)
  - sinon marquer “appid missing” (anomaly)

---

## 3.3 Étape C — Scanner Interfaces (IIDs) + Proxy/Stub
### C.1 Énumérer Interface
- 64: `HKLM\Software\Classes\Interface\{IID}`
- 32: `HKLM\Software\Classes\WOW6432Node\Interface\{IID}`

Champs utiles :
- `Default` (nom)
- `ProxyStubClsid32`
- `ProxyStubClsid`
- `NumMethods` (si présent)
- `TypeLib` (GUID) + `Version`
- `BaseInterface` (rare)
- `AsynchronousInterface` (si présent)

Sortie :
- `InterfaceEntry { iid, name, bitness, proxystub_clsid, typelib_guid, typelib_ver, nummethods }`

### C.2 Index inversé
Construire :
- `iid -> InterfaceEntry`
- `typelib_guid -> [iid…]`
- `proxystub_clsid -> [iid…]`

---

## 3.4 Étape D — TypeLib (optionnel mais très utile)
> C’est le plus coûteux/complexe : on peut commencer par “inventory registry only”, puis ajouter l’extraction.

### D.1 Scanner TypeLib registry
- 64: `HKLM\Software\Classes\TypeLib\{TLB}\{ver}\0\win64` (ou `win32`)
- 32: `HKLM\Software\Classes\WOW6432Node\TypeLib\{TLB}\{ver}\0\win32`

Champs :
- chemin de la TLB (DLL/OLB/TLB)
- flags, helpdir, etc.

### D.2 (Option) Charger et parser la TLB via API COM
- `LoadTypeLibEx` / `ITypeLib`
- enum `ITypeInfo` pour extraire :
  - interfaces
  - méthodes
  - signatures
  - coclasses (CLSID)
- Sortir un résumé : `typelib -> { interfaces[], coclasses[], methods_count }`

> Si tu veux rester simple : stocker uniquement les chemins TLB et lier `InterfaceEntry.typelib_guid`.

---

## 3.5 Étape E — Enrichissement binaire (optionnel mais “pro”)
Pour `server_path` (DLL/EXE) :
- normaliser path (expand `%SystemRoot%`, etc.)
- résoudre `System32` vs `SysWOW64` selon bitness
- récupérer :
  - existence du fichier
  - `FileVersionInfo`
  - `CompanyName` / `ProductName`
  - hash SHA-256 (option)

---

## 3.6 Étape F — Export + rapport

### F.1 Exports CSV
- `com_inventory_clsid.csv` colonnes suggérées :
  - bitness, clsid, name, server_type, server_path, threading_model, appid, progid, categories_count, anomalies
- `com_inventory_interfaces.csv` :
  - bitness, iid, name, proxystub_clsid, typelib_guid, typelib_ver, nummethods
- `com_inventory_appid.csv` :
  - bitness, appid, name, local_service, dll_surrogate, run_as, permissions_present, authn_level, impersonation_level

### F.2 Export JSON
Structure recommandée :
```json
{
  "meta": { "host": "...", "time": "...", "scanner_version": "..."},
  "clsid": { "{...}": { ... } },
  "appid": { "{...}": { ... } },
  "interfaces": { "{...}": { ... } },
  "indexes": {
    "server_path_to_clsids": { "C:\\...": ["{...}", "..."] },
    "appid_to_clsids": { "{...}": ["{...}"] },
    "typelib_to_iids": { "{...}": ["{...}"] }
  },
  "stats": { ... },
  "anomalies": [ ... ]
}
```
### F.3 Rapport texte

Inclure :

- Totaux (CLSID 64/32, Interfaces 64/32, AppID 64/32)
- Top serveurs (dllhost/svchost, etc.)

Anomalies :

- chemins inexistants
- GUID invalid
- AppID référencé mais manquant
- ProxyStubClsid absent
- TypeLib référencée mais introuvable

## 4) Tests et validation
## 4.1 Tests unitaires

normalisation GUID

lecture registry (valeurs string, multi-string)

déduction server_type

export CSV/JSON stable

## 4.2 Tests d’intégration

run sur machine Windows “standard”

comparer :

nombre CLSID vs reg query (échantillon)

existence de quelques CLSID connus (FileOpenDialog, Shell, etc.)

vérifier différence 32/64 :

certains CLSID doivent être uniquement WOW6432Node

## 4.3 Performance

éviter d’ouvrir/fermer la registry key pour chaque valeur si possible

option --include-typelib désactivée par défaut

## 5) “Definition of Done”

Les sorties 32/64 diffèrent (au moins sur CLSID/Interface) quand la machine a des composants WOW64.

Pas de crash sur clés malformées ; tout est loggé en anomalies.

JSON/CSV générés avec chemins normalisés.

Rapport texte synthétise et met en avant les points de risque (dangling registrations, servers manquants, etc.)

## 6) Extensions futures (après pipeline 1)

Pipeline 2 : ETW “COMRuntime + RPC” pour mapper CLSID → endpoints réellement utilisés.

Corrélation service SCM : LocalService -> binaire -> SID -> permissions.

Filtrage “surface DCOM remote” : AppID + permissions + endpoints TCP.

Signature cryptographique (WinVerifyTrust) des serveurs COM (option).

::contentReference[oaicite:0]{index=0}

---

# instruction.md — Améliorations prioritaires (Pipeline 1 registry-first)

Objectif : réduire les faux positifs, améliorer la fidélité COM (32/64), et rendre les exports plus exploitables.

---

## 1) Corriger la résolution de chemin (cause principale des faux `server_path_missing`)

### 1.1 Stocker 3 champs distincts
Pour chaque serveur COM (`InprocServer32`, `LocalServer32`, `InprocHandler32`):
- `serverPathRaw` : valeur brute registry (ex: `combase.dll`, `%SystemRoot%\System32\foo.dll`)
- `serverPathExpanded` : après expansion des variables d’environnement
- `serverPathResolved` : chemin absolu final (ou `null` si non résolu)

### 1.2 Expander les variables d’environnement
- Appliquer `ExpandEnvironmentStringsW()` sur `serverPathRaw` si présence de `%...%`
- Normaliser les slashs (`/` -> `\`) et trim quotes (`"C:\...\x.dll"`)

### 1.3 Résoudre les modules “nom seuls” (ex: `combase.dll`)
Si `serverPathExpanded` n’est pas un chemin absolu :
- Si ça ressemble à un simple nom de module (`*.dll`, `*.exe`, sans `\`):
  1) Tenter `SearchPathW(NULL, name, NULL, ...)`
  2) Si échec, tenter explicitement :
     - `GetSystemDirectoryW()` + `\` + name (pour l’entrée bitness 64)
     - `GetSystemWow64DirectoryW()` + `\` + name (pour l’entrée bitness 32)
  3) Si toujours échec :
     - marquer `server_path_unresolved` (pas `missing`)

### 1.4 Tester l’existence sur `serverPathResolved` seulement
- `serverPathExists = exists(serverPathResolved)`
- Si `serverPathResolved` est null → `exists = false` mais anomalie = `server_path_unresolved`

### 1.5 Ajouter `resolutionMethod`
Ajouter `resolutionMethod` ∈ {`absolute`, `expanded_env`, `searchpath`, `system32`, `syswow64`, `unresolved`}

---

## 2) Revoir la logique d’anomalies (réduire le bruit)

### 2.1 Remplacer `server_path_missing` par 2 niveaux
- `server_path_unresolved` : impossible de produire un absolu (ex: module name sans résolution)
- `server_path_missing` : absolu obtenu MAIS le fichier n’existe pas

### 2.2 Détecter “dangling registrations”
Si `serverPathResolved != null` et `exists == false` :
- Ajouter `dangling_registration`

### 2.3 Ajouter `registry_value_malformed`
Si un GUID dans une clé CLSID/Interface/AppID n’est pas parseable :
- `guid_invalid`

---

## 3) Qualité des données CLSID (COM class inventory)

### 3.1 Capturer les champs COM importants (si présents)
Pour chaque CLSID :
- `progId`
- `versionIndependentProgId`
- `treatAs`
- `autoTreatAs`
- `elevationEnabled` / `elevationIconRef` (si `Elevation` existe)
- `implementedCategories[]`

### 3.2 Déduire `serverType` de façon stricte
- `inproc` si `InprocServer32` présent
- `localserver` si `LocalServer32` présent
- `inproc_handler` si `InprocHandler32` présent
- `service` si `AppID` lié et AppID contient `LocalService`
- `unknown` sinon

Conserver aussi `serverTypes[]` si plusieurs existent.

---

## 4) Améliorer le support WOW64 (view registry correcte)

### 4.1 Scanner via clés explicites (recommandé)
- 64-bit: `HKLM\Software\Classes\...`
- 32-bit: `HKLM\Software\Classes\WOW6432Node\...`

### 4.2 (Alternative) Ou utiliser flags WOW64 corrects
Si tu utilises `RegOpenKeyEx` :
- vue 64 : `KEY_WOW64_64KEY`
- vue 32 : `KEY_WOW64_32KEY`

Ne pas mélanger `HKCR` sans contrôle (fusion HKCU/HKLM).

---

## 5) Ajouter la table AppID (activation / DCOM)

### 5.1 Collecter AppID entries
Pour chaque AppID :
- `localService`
- `serviceParameters`
- `dllSurrogate`
- `runAs`
- `launchPermissionPresent` (bool)
- `accessPermissionPresent` (bool)
- `authenticationLevel` / `impersonationLevel` si présents

### 5.2 Lier CLSID → AppID
- si `CLSID.AppID` existe, pointer vers l’entrée AppID correspondante de la même view
- sinon `appid_missing` (anomaly)

---

## 6) Interfaces/IIDs (proxy-stub et typelib)

### 6.1 Scanner `Interface\{IID}`
Champs minimum :
- `name`
- `proxyStubClsid32` / `proxyStubClsid`
- `typeLibGuid` + `typeLibVersion`
- `numMethods`

### 6.2 Index inversés
Construire dans JSON :
- `indexes.appid_to_clsids`
- `indexes.server_path_to_clsids`
- `indexes.typelib_to_iids`
- `indexes.proxystub_to_iids`

---

## 7) Export JSON : améliorer la structure

### 7.1 Éviter `clsid -> [entries]` sans index
Conserver la compat, mais ajouter :
- `clsid64["{...}"] = entry`
- `clsid32["{...}"] = entry`

Idem pour `interfaces64/interfaces32` et `appid64/appid32`.

### 7.2 Normalisation GUID
- Toujours output en lowercase et avec braces `{}`

---

## 8) Enrichissement binaire (robustesse)

### 8.1 Ne calculer version/company/product qu’après résolution
- utiliser `serverPathResolved`
- si `exists` false → ne pas tenter `FileVersionInfo` (ou alors gérer proprement)

### 8.2 Option hash
Ajouter un flag CLI `--hash sha256` :
- calculer SHA-256 sur DLL/EXE existants
- stocker `serverSha256`

---

## 9) Test/validation (quick checks)

### 9.1 Vérifier que `combase.dll` n’est plus “missing”
- Après patch, `combase.dll` doit résoudre vers :
  - `C:\Windows\System32\combase.dll` (bitness 64)
  - `C:\Windows\SysWOW64\combase.dll` (bitness 32)

### 9.2 Vérifier un GUID connu
- Choisir 3 CLSID système et confirmer que `serverPathExists=true` et version renseignée.

---

## 10) Ordre d’implémentation recommandé
1) Résolution chemins + anomalies (sections 1–2)
2) WOW64 view strict + index JSON (sections 4 + 7)
3) AppID scan + linkage (section 5)
4) Interface scan + index inversés (section 6)
5) Enrichissement binaire + hash (section 8)
