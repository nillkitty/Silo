# Audit: existing World / Metaverse / sync code against the wiki, glossary and mockup

Ticket: `Docs/maps/worlds-metaverse/tickets/01-audit-existing-code.md` (map A, "Worlds & Metaverse").
Audited 2026-12-28.

**Sources read**
- Code: the main working tree at `C:\Users\nill\source\repos\Silo`, including uncommitted and untracked files. Paths below are relative to that root.
- Wiki: `C:\Users\nill\source\repos\SiloWiki\Silo.wiki`, including the user's uncommitted edits (Metaverse.md and Types.md are modified; AutoAdd.md, ChangeMonitoring.md, Flows.md, Values.md and Variables.md are new). Cited as `wiki/<Page>.md:line`.
- Glossary: `GLOSSARY.md` (canonical per MAP.md).
- Mockup: `Docs/maps/worlds-metaverse/assets/person-metaverse-icons-mockup.png`.

Nothing was built or run. "Built" means code that does the job end to end and has tests or UI. "Partial" means it works for a subset. "Stub" means the model or table exists but nothing acts on it. "Missing" means nothing exists.

## Summary

The **inbound half** is real: a source that implements `ISchema` (today only a folder and a registry key) is absorbed into a World (World Types and World Fields), imported into connector space (`CsObj`), and flowed into the Metaverse with projection (with a filter), a simple value-equality join, collision faults, and recorded data movements (`SyncRun`). Jobs run DI/FI/DS/FS from the Explorer's Metaverse and Connector Space nodes. There are tests (`Silo.Tests/MetaverseSyncTests.cs`).

Everything **outbound** and everything about **lifecycle** exists only as stored shapes or not at all: export, Pending Create/Update/Delete (tables, never written), Pending Rename (not even a model), provisioning, deprovisioning, disconnection, retirement, tombstones and Source of Authority. **Per-property precedence, flow modifiers, seed/track/conditional flows, derived properties, static/dynamic values and Enrichers do not exist.** Classes can be designed in the Schema Lab, but their promotion to the Metaverse is blocked because nothing implements `ISchemaStore`. There is no `abstract` flag and no Structures. The internal terminal has no SQL and no PowerShell. PowerShell scripts elsewhere see the app through `app` (`SiloApi`) but cannot query the Silo DB.

The wiki status banners are **stale in the other direction**: MetaverseDb.md and WorldDb.md say syncing is "planned", but inbound sync is built.

## Classification

| # | Concept | Status | Code | Wiki |
|---|---|---|---|---|
| 1 | Class (Metaverse) | partial | `Silo/DbModel/Meta/MetaDb.cs:8` (`MvType`), `:19` (`MvTypeHierarchy`), `:27` (`TypeRelation` Inheritance/Auxiliary); created ad hoc by sync (`Silo/Sync/InboundSync.cs:288-294`) and by "New Type…" (`Silo/Nav/AppNavTree.Sync.cs:32`, `Silo/Views/SyncViews/SyncJobs.cs:55`) | `wiki/Metaverse.md:16-44`, `wiki/MetaverseDb.md:163-168` |
| 1a | Class inheritance / auxiliary | stub | Stored in `MvTypeHierarchy` and `MvTypeFlags.Auxiliary` (`MetaDb.cs:74-86`); designed and checked in the Schema Lab (`Silo/Labs/Schemas/SchemaCheck.cs:375-412`); never used by sync, type compatibility or joins. Promotion to the Metaverse is blocked: "Nothing implements this yet" (`Silo/Labs/Schemas/SchemaPromote.cs:27-34`) | `wiki/Metaverse.md:34-44` |
| 1b | Abstract Class | missing | No flag in `MvTypeFlags` (`MetaDb.cs:74`) | not in wiki |
| 1c | Property (Metaverse) | partial | `MvAttribute` (`MetaDb.cs:43-68`) with flags Nullable, Multivalue, Indexed, Anr, Key, RelativeKey, AbsoluteKey (`:92-135`). Sync writes values into the `MvObj.FieldValues` JSON bag (`MetaDb.cs:151`) **without consulting `MvAttribute` at all**: no typing, no validation, no default | `wiki/MetaverseDb.md:168,191` |
| 1d | Enums, Syntaxes, Structures | Enums/Syntaxes built; Structures missing | `Silo/DbModel/Meta/Enums.cs:6`, `Silo/DbModel/Meta/Syntaxes.cs:31`; no Structure construct in `DbModel` or in `ConstructKind` (`Silo/Labs/Schemas/SchemaModel.cs:9-29`) | `wiki/MetaverseDb.md:170-175` |
| 1e | Type providers for World and Metaverse types | stub | `Silo/Providers/Type/TypeProviders.cs:67` and `:98` return null ("knows no types") | `wiki/Types.md:274-275` |
| 2 | World | built | `Silo/DbModel/World/WorldDb.cs:25-107`; created by `Silo/Sync/WorldSchemaAbsorber.cs:39`; key from source URI hash (`:31-36`); local world `Silo/DbModel/World/LocalWorld.cs` | `wiki/WorldDb.md:212-224` |
| 2a | Owned World | partial | Only the single built-in `local` world, `WorldFlags.Authority` (`WorldDb.cs:298`, `LocalWorld.cs:31`); authored and pasted tables go there as `AuthoredTable` (`Silo/DbModel/Global/AuthoredTable.cs:17`). No way to own other Worlds | `wiki/WorldDb.md:223-224,237` |
| 2b | World Type | built | `WorldDb.cs:112-149`; absorbed from `ISchema.GetSchema()` (`Silo/Contracts/Providers/Data/ISchema.cs:28`) | `wiki/WorldDb.md:216`, `wiki/Metaverse.md:119-120` |
| 2c | World Type inheritance / include | stub | `WorldType.Inherits` / `Include` (`WorldDb.cs:126-131`), written only by Schema Lab promotion to the local world (`SchemaPromote.cs:399-402`); nothing reads them | none |
| 2d | World Field | built | `WorldDb.cs:233-262`, flags `:342-421` (Key, Index, Anr, Reference, Referral, Creation, ModifyDate, AbsolutePath, RelativePath, Nullable, Multivalue, Required, Identity, Computed) | `wiki/WorldDb.md:217,238`, `wiki/Metaverse.md:122-137` |
| 2e | Sources that become Worlds | partial | Only `FileModel` (one type, `FileEntry`: `Silo/Connectors/File/FileModel.Schema.cs:7-37`) and `RegistryModel` (`Silo/Connectors/System/Registry/RegistryModel.Schema.cs`) implement `ISchema`. **LDAP, SQL, WMI, SQLite, CSV/flat files: no `ISchema`.** SQL has a connector (`Silo/Connectors/Sql/SqlConnector.cs:16`), and so do LDAP (`Silo/Connectors/Ldap/LdapConnector.cs:14`) and WMI (`Silo/Connectors/System/Wmi/WmiConnector.cs:15`), but none of them feeds a World | `wiki/Connectors.md:20-49` |
| 3 | Sync Rule | partial | Closest is `WorldMapping` (one World Type to one Metaverse type, `Silo/DbModel/World/WorldMapping.cs:6-31`), auto-created import-everything by `InboundSync.EnsureMapping` (`InboundSync.cs:63-95`). Direction is per field (`FieldMappingFlags`), not declared on the rule. No editor UI for mappings | `wiki/WorldDb.md:218-219`, `wiki/Metaverse.md:108-114` ("Field Mappings") |
| 4 | Attribute Flow: import | built | `FieldMapping` + `FieldMappingFlags.Import` (`WorldDb.cs:264-272`, `WorldMapping.cs:166-200`); applied in `InboundSync.Flow` (`InboundSync.cs:537-555`) with string conversions upper/lower/trim (`:558-569`) | `wiki/Metaverse.md:108-117` |
| 4a | export | stub | `FieldMappingFlags.Export` / `ExportNulls` stored, never read | `wiki/Metaverse.md:114,156` |
| 4b | conditional import / conditional export | missing | none | not in wiki (wiki has "Conditional Import/Export" roles only, `wiki/Metaverse.md:146`) |
| 4c | Seed | missing | none | none |
| 4d | Track | missing | none | none |
| 5 | Flow Modifiers (value, values, index, value add/remove/clear, as immutable, ignore value) | missing (traces only) | `ImportNulls` (`WorldMapping.cs:188`) is the closest thing to value-clear, but it flows `string.Empty`, not null (`InboundSync.cs:547`). `Reconciled` (`WorldMapping.cs:200`) describes per-element add/remove tracking but is never read. No World Events | none |
| 6 | Derived Property | missing | `WorldFieldFlags.Computed` (`WorldDb.cs:420`) exists on the World side only and is unused | none |
| 6a | Static Value / Dynamic Value | missing | `MvAttribute.DefaultValue` (`MetaDb.cs:61`) is stored (Schema Lab writes it: `SchemaPromote.cs:324`) and never applied. Mockup `default(value)`/`identity(1,1)`: no per-property identity; `MvObj.Key` is a GUID (`InboundSync.cs:383`) | `wiki/MetaverseDb.md:168` |
| 6b | Enricher | missing | none | none |
| 7 | Precedence | missing | `WorldMapping.Priority` (`WorldMapping.cs:18`) only picks which mapping a World Type uses (`InboundSync.cs:65,453`). Between Worlds, the last sync to run wins (`Apply`, `InboundSync.cs:575-590`). `WorldTypeFlags.AuthoritativeSource` ("preferred over any other source", `WorldDb.cs:321-326`) is set on local tables only (`Silo/DbModel/Sqlite/SqliteDatabaseProvider.Tables.cs:90`) and never read | `wiki/Metaverse.md:101,153` ("World mapping precedence", "supersedes") |
| 8 | Object Connector | built | `Connector` (`MetaDb.cs:170-180`) with `LinkedVia` (`:182-208`); created by sync (`InboundSync.cs:399-416`); listed in the Metaverse type view (`Silo/Views/SyncViews/SyncPages.cs:95-104`). Sync status is on the World object (`CsObj.State` and `Fault`, `Silo/DbModel/World/CsObj.cs:34-37,58-88`), not on the connector as the glossary says | `wiki/Metaverse.md:25`, `wiki/MetaverseDb.md:181` |
| 8a | Pending Create / Update / Delete | stub | `ConnectorPending` (`MetaDb.cs:210-220`), `Silo/DbModel/Meta/Pending.cs`; table registered (`Silo/DbModel/Sqlite/SqliteSchema.cs:304`); nothing writes them | `wiki/Metaverse.md:26-29`, `wiki/MetaverseDb.md:182` |
| 8b | Pending Rename | missing | not in `ConnectorPending` | `wiki/Metaverse.md:28,157` (spelled "Remame" at :28); absent from `wiki/MetaverseDb.md` |
| 8c | Object status: Import Pending Sync / Pending Export / Export Unconfirmed | partial | `CsObjState.PendingInboundSync` built (`CsObj.cs:66`); the three holograms are only a comment (`MetaDb.cs:154-168`) | `wiki/MetaverseDb.md:184` |
| 9 | Projection (and conditional projection) | built | `ProjRules` + `WorldFilter` tree (`Silo/DbModel/World/ProjRules.cs`), `InboundSync.cs:376-389`, `Passes` (`:605`); tested (`MetaverseSyncTests.cs:232`) | `wiki/Metaverse.md:66-82`, `wiki/WorldDb.md:230` |
| 9a | Structural / manual projection | missing | none | `wiki/Metaverse.md:69-82` |
| 10 | Join (and conditional join) | partial | `JoinRules` (`Silo/DbModel/World/JoinRules.cs`): only one rule per mapping; `FieldValueEquals` works, `FieldReferenceEquals` is treated as a text compare, the OrParent/OrChild/Extension kinds are rejected with a note (`InboundSync.cs:303-307`); collision faults (`:368-375`). No conditional join | `wiki/Metaverse.md:84-93`, `wiki/WorldDb.md:229` |
| 10a | Natural Join | missing | none | none |
| 11 | Provision (and conditional provision) | stub | `ProvRules` (`Silo/DbModel/World/ProvRules.cs`) stored, never read; `SyncType.Provision` flag (`WorldMapping.cs:143`) unused | `wiki/WorldDb.md:231` |
| 12 | Deprovision | missing | none | `wiki/Metaverse.md:103-106` |
| 13 | Disconnection | missing | Objects gone from the source are marked `CsObjState.Gone` (`InboundSync.cs:219-221`), but their connectors stay; the sync only lists them in notes (`:432-438`) | `wiki/Metaverse.md:62` |
| 14 | Retirement / tombstone | missing | No `MvObjFlags`; nothing deletes or hides an `MvObj` | `wiki/Metaverse.md:56-58,95-106`, `wiki/MetaverseDb.md:201` |
| 14a | Source of Authority | missing | none | `wiki/Metaverse.md:97-102` |
| 15 | Sync jobs: DI | partial | `ImportAction(false)` (`Silo/Sync/JobActions.cs:44`) reads everything, because a source cannot say what changed (`:59`); it only marks changes | `wiki/WorldDb.md:221,234` |
| 15a | FI | built | `ImportAction(true)`; `InboundSync.Import` (`InboundSync.cs:130-232`) | same |
| 15b | DS (in) / FS | built | `SyncAction` (`JobActions.cs:66`), `InboundSync.Sync` (`:249`) | same |
| 15c | DS (out) | missing | Nothing generates pending exports | `wiki/Metaverse.md:155-157` |
| 15d | E | stub | `ExportAction` records a failed run: "Exporting is not built yet" (`JobActions.cs:80-91`) | — |
| 15e | FR | missing | No `DataMovementKind` for it (`WorldMapping.cs:67-83`) | not in wiki or glossary |
| 15f | Job runner, schedule | partial | `SyncJobRunner.Start` runs movements as a cancellable task (`Silo/Sync/SyncJobRunner.cs:36`); results in `SyncRun` (`MetaDb.cs:226-280`); UI in `Silo/Views/SyncViews/SyncJobs.cs` / `SyncPages.cs:231-262`. `WorldSync.SyncInterval` (`WorldMapping.cs:51`) is stored, but no scheduler reads it | `wiki/WorldDb.md:221` |
| 16 | Provenance | missing (traces) | `ParsedPaste.Raw` "kept as provenance" (`Silo/Tabular/PasteParser.cs:18`), but it is not stored on `AuthoredTable`. `World.Uri` records the source of a synced World. `IValue.Source` (`Silo/Contracts/Core/Data/IValue.cs:19`) has no Lineage or Provenance member | `wiki/Values.md:12-14` (not Variables.md) |
| 17 | Auto-Add | built (not tied to Worlds) | `Silo/Roles/AutoAddService.cs:75`, `Silo/Roles/ItemClassifier.cs` | `wiki/AutoAdd.md` |
| 17a | Change Monitoring | built for folders and registry; not used by sync | `Silo/Contracts/Providers/Monitoring/IChangeMonitorable.cs:51`; used by Auto-Add (`AutoAddService.cs:319`). The Explorer's "Watch for Changes" is a placeholder (`Silo/Providers/Action/FileActions.cs:73-75`). No live World sync, so "model a Silo from a directory with live file sync" is missing | `wiki/ChangeMonitoring.md` |
| 18 | Silo DB realms | built | `Silo/Design/Realm.cs:7-112` (Z/X/Y/W/U, alias mapping, Explorer badges); tables registered per realm (`SqliteSchema.cs:296-315`) | `wiki/Databases.md:11-22` |
| 18a | SQL over the Silo DB | missing | No SQL or XQL engine over Silo data; the main terminal has no SQL command (`Silo/Ui/Terminal/MainTerminal.cs:15-20` and the command switch below it) | `wiki/SQL.md:2`, `wiki/XQL.md:3` (both "Planned") |
| 18b | PowerShell over the Silo DB | partial | PowerShell scripts run in notebooks, playgrounds, Omni editor and Flows with `app` = `SiloApi` (`Silo/Scripting/SiloApi.cs:25`; e.g. `Silo/Notebooks/NotebookView.cs:61`, `Silo/OmniEditing/OmniEditorView.cs:58`). `SiloApi` exposes Silos, items, commands and tools, but **not** Worlds, the Metaverse or the DB. The main terminal does not run PowerShell. `Silo.Scripting` is a parser/rewriter front end only and does not run scripts (`Silo.Scripting/README.md:3-5`) | `wiki/Scripting.md`, `wiki/PowerShellExtensions.md` |
| 19 | Metaverse Type View | partial (read-only) | `SyncPages.MetaverseType` (`SyncPages.cs:64-125`): sync peers, jobs, movements, objects and disconnectors. Per-property flows are not shown | — |
| 19a | World Mapping Panel | missing | Only a read-only World type page (`SyncPages.cs:185-224`) | — |

## Disagreements

### Glossary vs code
1. **Class / Property vs `MvType` / `MvAttribute`.** The code uses `MvType`, `MvAttribute`, `MvTypeHierarchy`, `MvTypeFlags` and `MvAttributeFlags` (`MetaDb.cs`), plus "meta-type" in comments. The UI says "Metaverse types", "New Type…" and "Type Hierarchy" (`AppNavTree.Sync.cs:28-32`, `SyncPages.cs:60`). The glossary avoids "Type", "Metaverse Type" and "MV Type". The Schema Lab already says "class" and "attribute" (`ConstructKind.Class`/`Attribute`, `SchemaModel.cs:11-12`), which is half right: the glossary avoids **Attribute**.
2. **Provision.** `ProvRules` says it "provision[s] this object into the Metaverse" (`ProvRules.cs:6`), and `wiki/WorldDb.md:231` agrees. The glossary defines Provision as creating a new **World** object for a Metaverse entity. `LinkedVia.Provision` (`MetaDb.cs:200`) matches the glossary.
3. **Two meanings of "authoritative".** `WorldFlags.Authority` (`WorldDb.cs:298`) is an Owned World. `WorldTypeFlags.AuthoritativeSource` (`WorldDb.cs:321-326`) is described as precedence ("preferred over any other source"). The glossary splits this into Owned World, Source of Authority and Precedence, and has no "authoritative source" for precedence.
4. **Precedence.** The glossary ranks Worlds per Property. The code has one `Priority` per `WorldMapping` (per World Type), used only to pick a mapping.
5. **Object Connector carries sync status.** In the code, status and faults live on `CsObj` (the World side, `CsObj.cs:34-37`), not on `Connector`.
6. **Flow Nulls.** The glossary defines it as the value-clear modifier. The code has `ImportNulls`/`ExportNulls` flags, and import writes `""` instead of null (`InboundSync.cs:547`).
7. **World Types as classes.** The glossary avoids "Class" for World constructs. The code gives `WorldType` `Inherits`/`Include` (`WorldDb.cs:126-131`), and the Schema Lab check says "a world type has only one base class" (`SchemaCheck.cs:403`). Note the Q23 decision that LDAP World Types *are* classes in the source's own terms, which the glossary's "source's own terms are shown" rule covers. The code still models World-side inheritance, which the glossary gives to Classes.
8. **"Connector".** The glossary avoids a bare "connector" for Object Connector. The code's entity is named `Connector` (`MetaDb.cs:170`) beside `IConnector`/`ConnectorBase` for connection providers. Navigation also says "Connectors" / "Disconnectors" (`AppNavTree.Sync.cs:19`).
9. **Connector space.** The code and UI say "Connector Space" (`CsObj`, `AppNavTree.Sync.cs:19`). The glossary has no such term. The World's cached objects need a glossary name, or the UI should call them World objects.

### Glossary vs wiki
10. **Metaverse Types / MV Attributes** throughout `wiki/Metaverse.md:18-19,48-49,111` and `wiki/MetaverseDb.md:166-168`, against Class + Property (decided in Q26).
11. **Field Roles arrows** `→ ← ⇠ ⇢ ⇄` (`wiki/Metaverse.md:139-147`) are superseded by the mockup's `▶ ◀ ▷ ◁ ◅ ▻` (Q28). The wiki also lacks seed, track, the ▼ dynamic / ▽ static markers and the modifier glyphs.
12. **"Authoritative" sources** for lifecycle (`wiki/Metaverse.md:64,97-102`) should be called Source of Authority. "Flagged as the authority" for the local world (`wiki/WorldDb.md:224,237`) should be called Owned World.
13. **Field Mappings** (`wiki/Metaverse.md:111-114`): the glossary has Sync Rule + Attribute Flow and no "Field Mapping". "Field Selection" is not in the glossary either.
14. **Inbound/Outbound Sync** (`wiki/Metaverse.md:152-156`) against glossary import/export Attribute Flows. The mockup says DS (in) / DS (out).
15. **Contravariant base types** (`wiki/Metaverse.md:44`) and **Extension** as the name for auxiliary inclusion (`:37`): the glossary says "auxiliary" only and does not mention contravariance. Nothing in the code supports either.
16. **Provenance.** The user pointed to Variables.md, but **Variables.md does not mention Provenance**. It appears in `wiki/Values.md:13-14` as `ValueLineage` / `ValueProvenance` ("the full provenance of the variable or lhs reference"). That is narrower than the glossary's (every World and imported item). The glossary's broader Provenance is consistent with the Q29 decision either way, but Values.md should be updated to point at it.
17. **Owned World** has no wiki page. The wiki's "local world" is the only instance.
18. **Units** are part of the Metaverse schema in the wiki (`wiki/Metaverse.md:21`) but missing from the glossary. Tags and Aliases (`:31-32`) are in MAP "Not yet specified" and missing from the glossary.

### Wiki vs code
19. **Stale status banners.** `wiki/Metaverse.md:2` ("nothing syncs World data into them yet: no joins, projections…"), `wiki/MetaverseDb.md:159` and `wiki/WorldDb.md:208` all say sync is planned. Inbound import, projection, join and DI/FI/DS/FS jobs are built (`InboundSync.cs`, `JobActions.cs`, `SyncJobRunner.cs`).
20. **Tables missing from the wiki.** `CsObj` (World connector space, `CsObj.cs`), `SyncRun` (`MetaDb.cs:226`) and `WorldSync.Key` / `Movements` / `DataMovementKind` (`WorldMapping.cs:39,63,67`) are not documented.
21. **Flags missing from the wiki.** `WorldFieldFlags.Required/Identity/Computed` (`WorldDb.cs:410-420`) are absent from `wiki/WorldDb.md:238`. `MvAttributeFlags.RelativeKey/AbsoluteKey` (`MetaDb.cs:128-134`) are absent from `wiki/MetaverseDb.md:191`. `WorldType.Inherits/Include/TableName` are absent too.
22. **Pending Rename** is in `wiki/Metaverse.md:28` but not in `ConnectorPending` or in `wiki/MetaverseDb.md:182`.
23. **SQL connector.** `wiki/Connectors.md:21` says no SQL connector creates a `SqlConnection`. `Silo/Connectors/Sql/SqlConnector.cs:16` now exists as a `ConnectorBase<SqlConnection, SqlState>, IUriConnector`. This was not verified at run time.
24. **IValue.** `wiki/Values.md:8-16` lists Value, Type, Source, Lineage, Provenance, Kind, Shape. `IValue.cs` has MeasureUnits, Source (`IValueSource`), TagUnits, Time, Type and Value.
25. **Auto-Sync** of individual Metaverse objects "in the World Mapping" (`wiki/Metaverse.md:14`) does not exist. It is on MAP's "Not yet specified" list.

### Mockup vs glossary / code
26. **Sync job abbreviations** DI, FI, DS (in), DS (out), FS, E, FR are not defined in the glossary. **FR** (presumably Full Re-sync or Full Reconcile) is defined nowhere. The code's `DataMovementKind` has DeltaImport, DeltaSync, Export, FullImport and FullSync only.
27. **Provision / project / join appear twice** in the Metaverse Icons legend, under the same heading. The second set is presumably the export side, or a duplication; this is not stated.
28. **Object status** names "Pending Export", "Import Pending Sync" and "Export Unconfirmed" are not glossary terms. Only "Import Pending Sync" has code (`CsObjState.PendingInboundSync`).
29. **Metaverse Config** `default(value)` and `identity (increment per object)` have no glossary terms. The glossary's Static Value is close to `default`. Identity has no code (`MvObj.Key` is a GUID).
30. **"Import Modifiers"** is the mockup heading, while the glossary calls these **Flow Modifiers** (and avoids "merge mode"). The glossary also lists `index` as "an indexed lookup used for Joins", which overlaps `WorldFieldFlags.Index` and `MvAttributeFlags.Indexed`.
31. The mockup heading says "Metaverse World Impory/Export" (typo).

## What this means for the build slices

- Reuse as is: `World`/`WorldType`/`WorldField`, `CsObj`, `InboundSync` import + projection + join, `SyncRun`, `SyncJobRunner`, `Realm`, `MetaverseSyncTests`.
- Rename or reshape: `MvType`→Class and `MvAttribute`→Property (code and UI); `WorldMapping`/`FieldMapping`→Sync Rule/Attribute Flow; `Priority`→per-Property Precedence; the authority flags.
- Build new: abstract flag; Structures; `ISchemaStore` (unblocks Class promotion); flow kinds (conditional, seed, track, export); Flow Modifiers and World Events; Derived Property, Static Value and Dynamic Value; Enrichers; outbound sync (DS out) → Pending* → Export; Pending Rename; Provision, Deprovision, Disconnection, Retirement, tombstones and SOA; FR; a scheduler for `SyncInterval`; `ISchema` for SQL, LDAP, SQLite, CSV and WMI; live directory sync over `IChangeMonitorable`; Provenance storage; SQL/PowerShell access to the Silo DB from the main terminal (and `SiloApi` access to Worlds and the Metaverse).
