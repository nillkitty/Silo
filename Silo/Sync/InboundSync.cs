using Silo.Providers.Data.Validation;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Silo.DbModel.Meta;
using Silo.DbModel.Worlds;

namespace Silo.Sync;

/// <summary>What one import of a World type did (the source into the World's connector space).</summary>
public sealed record ImportResult(int Seen, int Added, int Updated, int Unchanged, int Gone, int Faulted);

/// <summary>What one inbound sync did.</summary>
/// <param name="Seen">The objects read from the source.</param>
/// <param name="Joined">Objects linked to a Metaverse object that was already there (by a join rule).</param>
/// <param name="Projected">Objects that got a new Metaverse object (by the projection rule).</param>
/// <param name="Updated">Linked objects whose Metaverse object took new values.</param>
/// <param name="Unchanged">Objects the source had not changed since the last import.</param>
/// <param name="Unlinked">Objects no rule linked (they stay in the World only).</param>
/// <param name="Gone">Objects the source no longer has; they are kept, marked gone, so the person can see them.</param>
/// <param name="Faulted">Objects that could not be synced (see <see cref="CsObj.Fault" />).</param>
/// <param name="Notes">Things worth saying: rules that are stored but not supported yet, the first few missing objects.</param>
public sealed record SyncResult(int Seen, int Joined, int Projected, int Updated, int Unchanged, int Unlinked, int Gone, int Faulted, IReadOnlyList<string> Notes)
{
    public override string ToString()
    {
        return $"{Seen} read: {Projected} projected, {Joined} joined, {Updated} updated, {Unchanged} unchanged, {Unlinked} not linked, {Gone} gone from the source" +
               (Faulted > 0 ? $", {Faulted} faulted" : string.Empty);
    }
}

/// <summary>
///     The inbound half of the Metaverse sync, read-only towards the source, in two stages, each recorded as a <see cref="SyncRun" />
///     (a data movement):
///     <list type="bullet">
///         <item>
///             <see cref="Import" /> reads the objects of a World type into the World's connector space (<see cref="CsObj" />): new and
///             changed objects are marked <see cref="CsObjState.PendingInboundSync" />, objects the source no longer has
///             <see cref="CsObjState.Gone" />.
///         </item>
///         <item>
///             <see cref="Sync" /> flows the pending objects into the Metaverse under the type <see cref="WorldMapping" />:
///             <list type="number">
///                 <item>An object that has a <see cref="Connector" /> already updates its Metaverse object from the mapped fields.</item>
///                 <item>
///                     Else the mapping <see cref="JoinRules" /> look for an existing Metaverse object to link it to; one that is linked
///                     to another object of the same World already is a join collision, and the object is faulted.
///                 </item>
///                 <item>Else, if the <see cref="ProjRules" /> are enabled and the filter passes, it gets a new Metaverse object.</item>
///                 <item>Else it is left unlinked (a disconnector).</item>
///             </list>
///         </item>
///     </list>
///     Only fields with a <see cref="FieldMapping" /> that has <see cref="FieldMappingFlags.Import" /> flow. Nothing is written to the source and
///     nothing is deleted.
/// </summary>
public sealed class InboundSync(IDatabaseProvider db, IEntityStore store)
{
    /// <summary>
    ///     Makes sure the type has a mapping: when it has none, adds one to a Metaverse type of the given name that imports every field and
    ///     projects every object. Returns the mapping and whether it was created.
    /// </summary>
    public (WorldMapping Mapping, bool Created) EnsureMapping(World world, WorldType type, IReadOnlyList<WorldField> fields, string mvTypeName)
    {
        var existing = store.ListItems<WorldMapping>(world.Key).Where(m => m.WorldType?.Id == type.Id).OrderByDescending(m => m.Priority).FirstOrDefault();
        if (existing is not null) return (existing, false);

        var mapping = new WorldMapping
                      {
                          Id         = store.ListItems<WorldMapping>(world.Key).Select(m => m.Id).DefaultIfEmpty(0).Max() + 1,
                          World      = world,
                          WorldType  = type,
                          MvTypeName = mvTypeName,
                          Priority   = 0,
                          Projection = new ProjRules { Enabled = true }
                      };
        db.AddItem(mapping);

        int next = store.ListItems<FieldMapping>(world.Key).Select(m => m.Id).DefaultIfEmpty(0).Max() + 1;
        foreach (var field in fields)
            db.AddItem(new FieldMapping
                       {
                           Id          = next++,
                           Field       = field,
                           MvTypeName  = mvTypeName,
                           MvFieldName = field.Name,
                           Conversion  = string.Empty,
                           Flags       = FieldMappingFlags.Import
                       });

        return (mapping, true);
    }

    /// <summary>
    ///     Makes sure the type has a sync job (a <see cref="WorldSync" />): when it has none, adds one that is run by hand (no interval),
    ///     importing everything and flowing it into the Metaverse.
    /// </summary>
    public bool EnsureJob(World world, WorldType type)
    {
        if (store.ListItems<WorldSync>(world.Key).Any(j => j.WorldType?.Id == type.Id)) return false;

        return db.AddItem(new WorldSync
                          {
                              Key        = WorldSync.NewKey(),
                              World      = world,
                              WorldType  = type,
                              ImportType = ImportType.Full,
                              SyncType   = SyncType.Sync | SyncType.Join | SyncType.Project | SyncType.FlowToMv,
                              Movements  = [DataMovementKind.FullImport, DataMovementKind.DeltaSync]
                          });
    }

    /// <summary>Imports <paramref name="objects" /> (all the objects of <paramref name="type" /> in the source), then syncs what changed.</summary>
    public SyncResult Run(World world, WorldType type, IEnumerable<WorldObject> objects, CancellationToken cancel = default)
    {
        var imported = Import(world, type, objects, cancel);
        var synced   = Sync(world, type, false, cancel);
        return synced with
               {
                   Seen = imported.Seen, Unchanged = imported.Unchanged, Gone = imported.Gone, Faulted = imported.Faulted + synced.Faulted
               };
    }

    // ---- import --------------------------------------------------------------------------------

    /// <summary>
    ///     Reads <paramref name="objects" /> (all the objects of <paramref name="type" /> in the source) into the World's connector space.
    ///     Recorded as an import <see cref="SyncRun" />.
    /// </summary>
    public ImportResult Import(World world, WorldType type, IEnumerable<WorldObject> objects, CancellationToken cancel = default)
    {
        var run = Begin(MovementKind.Import, world, type, MappingOf(world, type)?.MvTypeName, true);
        try
        {
            var result = ImportCore(world, type, objects, run, cancel);
            End(run, SyncRunStatus.Succeeded);
            return result;
        }
        catch (Exception ex)
        {
            End(run, ex is OperationCanceledException ? SyncRunStatus.Cancelled : SyncRunStatus.Failed, ex.Message);
            throw;
        }
    }

    private ImportResult ImportCore(World world, WorldType type, IEnumerable<WorldObject> objects, SyncRun run, CancellationToken cancel)
    {
        var  all  = store.ListItems<CsObj>(world.Key);
        var  mine = all.Where(c => IsOf(c, type)).ToList();
        long next = all.Select(c => c.Id).DefaultIfEmpty(0).Max() + 1;

        // objects without a key cannot be matched from one import to the next: the ones of the last import are replaced
        foreach (var keyless in mine.Where(c => c.Key.Length == 0)) db.RemoveItem(keyless);
        var byKey = mine.Where(c => c.Key.Length > 0)
                        .GroupBy(c => c.Key, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var present = new HashSet<string>(StringComparer.Ordinal);
        var now     = DateTime.UtcNow;
        int seen    = 0, added = 0, updated = 0, unchanged = 0, faulted = 0;

        foreach (var obj in objects)
        {
            cancel.ThrowIfCancellationRequested();
            seen++;

            string key  = obj.Key?.Trim() ?? string.Empty;
            string hash = HashOf(obj.Values);
            if (key.Length > 0) present.Add(key);

            if (key.Length > 0 && byKey.TryGetValue(key, out var cs))
            {
                if (cs.Hash == hash && !cs.State.HasFlag(CsObjState.Gone) && cs.Fault != CsFault.ImportFailed)
                {
                    unchanged++;
                    continue;
                }

                cs.Values       = new Dictionary<string, object?>(obj.Values);
                cs.AbsolutePath = obj.AbsolutePath ?? string.Empty;
                cs.Hash         = hash;
                cs.Imported     = now;
                cs.State        = (cs.State & ~CsObjState.Gone) | CsObjState.PendingInboundSync;
                if (cs.Fault == CsFault.ImportFailed) ClearFault(cs);
                if (db.AddItem(cs)) updated++;
                else faulted++;
                continue;
            }

            cs = new CsObj
                 {
                     Id           = next++,
                     World        = world,
                     WorldType    = type.Name,
                     Key          = key,
                     AbsolutePath = obj.AbsolutePath ?? string.Empty,
                     Values       = new Dictionary<string, object?>(obj.Values),
                     Hash         = hash,
                     Imported     = now,
                     State        = CsObjState.PendingInboundSync
                 };
            if (key.Length == 0)
            {
                // it cannot be linked or matched again: faulted, not left for the sync to count a second time
                SetFault(cs, CsFault.InvalidIdentity, "The object has no key (anchor) in the source.", now);
                cs.State = CsObjState.None;
            }
            else
            {
                byKey[key] = cs;
            }

            if (!db.AddItem(cs) || key.Length == 0) faulted++;
            else added++;
        }

        // what the source no longer has: marked, not removed
        int gone = 0;
        foreach (var cs in byKey.Values.Where(c => !present.Contains(c.Key) && !c.State.HasFlag(CsObjState.Gone)))
        {
            cs.State = (cs.State | CsObjState.Gone) & ~CsObjState.PendingInboundSync;
            if (db.AddItem(cs)) gone++;
        }

        run.Seen    = seen;
        run.Added   = added;
        run.Updated = updated;
        run.Gone    = gone;
        run.Faulted = faulted;
        return new ImportResult(seen, added, updated, unchanged, gone, faulted);
    }

    /// <summary>A hash of the values, the same for the same values whatever order they come in.</summary>
    private static string HashOf(IReadOnlyDictionary<string, object?> values)
    {
        var text = new StringBuilder();
        foreach (var (name, value) in values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            text.Append(name).Append('=').Append(value is null ? "(null)" : Text(value)).Append('\n');

        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    // ---- sync ----------------------------------------------------------------------------------

    /// <summary>
    ///     Flows the World type's connector space objects that are pending (<paramref name="full" />: all of them) into the Metaverse.
    ///     Recorded as a sync <see cref="SyncRun" />.
    /// </summary>
    public SyncResult Sync(World world, WorldType type, bool full = false, CancellationToken cancel = default)
    {
        var mapping = MappingOf(world, type);
        var run     = Begin(MovementKind.Sync, world, type, mapping?.MvTypeName, full);
        try
        {
            var result = SyncCore(world, type, mapping, full, run, cancel);
            End(run, SyncRunStatus.Succeeded, result.Notes.FirstOrDefault());
            return result;
        }
        catch (Exception ex)
        {
            End(run, ex is OperationCanceledException ? SyncRunStatus.Cancelled : SyncRunStatus.Failed, ex.Message);
            throw;
        }
    }

    private SyncResult SyncCore(World world, WorldType type, WorldMapping? mapping, bool full, SyncRun run, CancellationToken cancel)
    {
        var notes   = new List<string>();
        var objects = store.ListItems<CsObj>(world.Key)
                           .Where(c => IsOf(c, type) && !c.State.HasFlag(CsObjState.Gone) && (full || c.State.HasFlag(CsObjState.PendingInboundSync)))
                           .ToList();

        if (mapping is null)
        {
            notes.Add($"\"{type.Name}\" has no mapping to the Metaverse.");
            run.Seen = run.Unlinked = objects.Count;
            return new SyncResult(objects.Count, 0, 0, 0, 0, objects.Count, 0, 0, notes);
        }

        var fieldMaps = store.ListItems<FieldMapping>(world.Key)
                             .Where(m => m.Field?.WorldType?.Id == type.Id && m.Flags.HasFlag(FieldMappingFlags.Import))
                             .ToList();

        // the Metaverse type the objects flow into
        var mvTypes = store.ListItems<MvType>();
        var mvType  = mvTypes.FirstOrDefault(t => string.Equals(t.Name, mapping.MvTypeName, StringComparison.OrdinalIgnoreCase));
        if (mvType is null)
        {
            mvType = new MvType { Id = mvTypes.Select(t => t.Id).DefaultIfEmpty(0).Max() + 1, Name = mapping.MvTypeName, DisplayName = mapping.MvTypeName };
            if (!db.AddItem(mvType)) throw new InvalidOperationException($"The Metaverse type \"{mapping.MvTypeName}\" could not be created.");
        }

        var mvObjs     = store.ListItems<MvObj>().Where(o => o.Type?.Id == mvType.Id).ToList();
        var byId       = mvObjs.ToDictionary(o => o.Id);
        var connectors = store.ListItems<Connector>().ToList();
        var mine       = connectors.Where(c => string.Equals(c.World, world.Key, StringComparison.OrdinalIgnoreCase) &&
                                               string.Equals(c.WorldType, type.Name, StringComparison.OrdinalIgnoreCase))
                                   .GroupBy(c => c.Key, StringComparer.Ordinal)
                                   .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        long nextObj  = store.ListItems<MvObj>().Select(o => o.Id).DefaultIfEmpty(0).Max() + 1;
        long nextConn = connectors.Select(c => c.Id).DefaultIfEmpty(0).Max() + 1;

        var join = mapping.Joining;
        if (join is { Type: JoinType.FieldReferenceEqualsOrParent or JoinType.FieldReferenceEqualsOrChild or JoinType.Extension })
        {
            notes.Add($"The join rule {join.Type} is not supported yet; objects are only joined when a rule of the simpler kind says so.");
            join = null;
        }

        int joined = 0, projected = 0, updated = 0, unchanged = 0, unlinked = 0, faulted = 0;
        var now    = DateTime.UtcNow;

        foreach (var cs in objects)
        {
            cancel.ThrowIfCancellationRequested();

            if (cs.Key.Length == 0)
            {
                Fail(cs, CsFault.InvalidIdentity, "The object has no key (anchor) in the source.", now);
                faulted++;
                continue;
            }

            var flowed = Flow(cs.Values, fieldMaps);

            // 1. already linked: bring the Metaverse object up to date
            if (mine.TryGetValue(cs.Key, out var linked))
            {
                if (linked.MvObj is { } mv && byId.TryGetValue(mv.Id, out var current))
                {
                    var applied = Apply(current, flowed, now);
                    if (applied is null)
                    {
                        Fail(cs, CsFault.ImportFailed, $"Its changes could not be saved to the Metaverse object {current.Key}.", now);
                        faulted++;
                        continue;
                    }

                    if (applied == true) updated++;
                    else unchanged++;
                }
                else
                {
                    unchanged++;
                }

                Done(cs, now);
                continue;
            }

            // 2. a join rule finds an object that is there already
            MvObj? target = null;
            if (join is { Type: not JoinType.NoJoin, MvFieldName: { Length: > 0 } mvField, WorldField: { } joinField } &&
                cs.Values.TryGetValue(joinField.Name, out var wanted) && wanted is not null)
            {
                string key = Text(wanted);
                var candidates = mvObjs.Where(o => o.FieldValues.TryGetValue(mvField, out var have) && have is not null &&
                                                   string.Equals(Text(have), key, StringComparison.OrdinalIgnoreCase))
                                       .ToList();
                target = candidates.FirstOrDefault(o => LinkedFrom(connectors, o, world) is null);

                // every object it would join is linked to another object of this World already
                if (target is null && candidates.Count > 0)
                {
                    var taken = LinkedFrom(connectors, candidates[0], world)!;
                    Fail(cs, CsFault.JoinCollision,
                         $"It joins the Metaverse object {candidates[0].Key} by {mvField} = \"{key}\", which is already linked to {taken.Key} of the same World.",
                         now);
                    faulted++;
                    continue;
                }
            }

            LinkedVia how = LinkedVia.Join;

            // 3. else a projection makes a new one
            if (target is null && mapping.Projection is { Enabled: true } projection && Passes(projection.Filter, cs.Values))
            {
                target = new MvObj
                         {
                             Id       = nextObj++,
                             Type     = mvType,
                             Key      = Guid.NewGuid().ToString("N"),
                             Created  = now,
                             Modified = now
                         };
                target.LocalUri = new Uri($"silo://metaverse/{Uri.EscapeDataString(mvType.Name)}/{target.Key}");
                how             = LinkedVia.Projection;
            }

            if (target is null)
            {
                unlinked++;
                Done(cs, now);
                continue;
            }

            var connector = new Connector
                            {
                                Id           = nextConn++,
                                MvObj        = target,
                                World        = world.Key,
                                WorldType    = type.Name,
                                Key          = cs.Key,
                                AbsolutePath = cs.AbsolutePath,
                                LinkedVia    = how,
                                LinkedAt     = now
                            };
            if (Apply(target, flowed, now, force: true) is null || !db.AddItem(connector))
            {
                Fail(cs, CsFault.ImportFailed, $"It could not be linked to the Metaverse object {target.Key}.", now);
                faulted++;
                continue;
            }

            if (how == LinkedVia.Projection)
            {
                mvObjs.Add(target);
                byId[target.Id] = target;
                projected++;
            }
            else
            {
                joined++;
            }

            connectors.Add(connector);
            mine[cs.Key] = connector;
            Done(cs, now);
        }

        // the linked objects the source no longer has
        var goneKeys = store.ListItems<CsObj>(world.Key)
                            .Where(c => IsOf(c, type) && c.State.HasFlag(CsObjState.Gone))
                            .Select(c => c.Key)
                            .ToHashSet(StringComparer.Ordinal);
        var gone = mine.Values.Where(c => goneKeys.Contains(c.Key)).ToList();
        foreach (var c in gone.Take(5)) notes.Add($"No longer in the source: {c.Key}");
        if (gone.Count > 5) notes.Add($"...and {gone.Count - 5} more no longer in the source.");

        run.MvType    = mvType.Name;
        run.Seen      = objects.Count;
        run.Projected = projected;
        run.Joined    = joined;
        run.Updated   = updated;
        run.Unlinked  = unlinked;
        run.Faulted   = faulted;
        return new SyncResult(objects.Count, joined, projected, updated, unchanged, unlinked, gone.Count, faulted, notes);
    }

    private WorldMapping? MappingOf(World world, WorldType type)
    {
        return store.ListItems<WorldMapping>(world.Key).Where(m => m.WorldType?.Id == type.Id).OrderByDescending(m => m.Priority).FirstOrDefault();
    }

    private static Connector? LinkedFrom(IEnumerable<Connector> connectors, MvObj mv, World world)
    {
        return connectors.FirstOrDefault(c => c.MvObj?.Id == mv.Id && string.Equals(c.World, world.Key, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsOf(CsObj cs, WorldType type)
    {
        return string.Equals(cs.WorldType, type.Name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The object flowed: no longer pending, no longer faulted.</summary>
    private void Done(CsObj cs, DateTime now)
    {
        cs.State  &= ~CsObjState.PendingInboundSync;
        cs.Synced =  now;
        ClearFault(cs);
        db.AddItem(cs);
    }

    /// <summary>The object could not flow: it stays pending, with the fault.</summary>
    private void Fail(CsObj cs, CsFault fault, string error, DateTime now)
    {
        SetFault(cs, fault, error, now);
        db.AddItem(cs);
    }

    private static void SetFault(CsObj cs, CsFault fault, string error, DateTime now)
    {
        cs.Fault     = fault;
        cs.LastError = error;
        cs.FaultedAt = now;
    }

    private static void ClearFault(CsObj cs)
    {
        cs.Fault     = CsFault.None;
        cs.LastError = string.Empty;
        cs.FaultedAt = null;
    }

    // ---- movements -----------------------------------------------------------------------------

    private SyncRun Begin(MovementKind kind, World world, WorldType type, string? mvType, bool full)
    {
        var run = new SyncRun
                  {
                      Id        = store.ListItems<SyncRun>().Select(r => r.Id).DefaultIfEmpty(0).Max() + 1,
                      Kind      = kind,
                      Full      = full,
                      World     = world.Key,
                      Source    = world.DisplayName,
                      WorldType = type.Name,
                      MvType    = mvType ?? string.Empty,
                      Job       = Job,
                      Started   = DateTime.UtcNow,
                      Status    = SyncRunStatus.Running
                  };
        db.AddItem(run);
        return run;
    }

    /// <summary>The key of the sync job the runs are part of (<see cref="SyncRun.Job" />); empty for runs made by hand.</summary>
    public string Job { get; init; } = string.Empty;

    /// <summary>Records a movement that did not get to run (its source could not be reached, it is not built yet), so it shows with the others.</summary>
    public void Record(MovementKind kind, World world, WorldType type, bool full, SyncRunStatus status, string message)
    {
        End(Begin(kind, world, type, MappingOf(world, type)?.MvTypeName, full), status, message);
    }

    private void End(SyncRun run, SyncRunStatus status, string? message = null)
    {
        run.Status  = status;
        run.Ended   = DateTime.UtcNow;
        run.Message = message ?? string.Empty;
        db.AddItem(run);
    }

    // ---- flow ----------------------------------------------------------------------------------

    /// <summary>The values of the object under the Metaverse field names, by the field mappings.</summary>
    private static Dictionary<string, object> Flow(IReadOnlyDictionary<string, object?> values, IReadOnlyList<FieldMapping> maps)
    {
        var flowed = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var map in maps)
        {
            if (map.Field is null || string.IsNullOrEmpty(map.MvFieldName)) continue;

            values.TryGetValue(map.Field.Name, out var value);
            if (value is null)
            {
                if (map.Flags.HasFlag(FieldMappingFlags.ImportNulls)) flowed[map.MvFieldName] = string.Empty;
                continue;
            }

            flowed[map.MvFieldName] = ApplyConversion(value, map.Conversion);
        }

        return flowed;
    }

    /// <summary>A stored conversion: empty keeps the value; "upper", "lower" and "trim" change a string; others are ignored.</summary>
    private static object ApplyConversion(object value, string? conversion)
    {
        if (string.IsNullOrWhiteSpace(conversion) || value is not string text) return value;

        return conversion.Trim().ToLowerInvariant() switch
               {
                   "upper" => text.ToUpperInvariant(),
                   "lower" => text.ToLowerInvariant(),
                   "trim"  => text.Trim(),
                   _       => value
               };
    }

    /// <summary>
    ///     Sets the values on the Metaverse object and saves it; false (nothing saved) when they are all the same already, null when it
    ///     could not be saved.
    /// </summary>
    private bool? Apply(MvObj target, Dictionary<string, object> flowed, DateTime now, bool force = false)
    {
        bool changed = force;
        foreach (var (name, value) in flowed)
        {
            if (target.FieldValues.TryGetValue(name, out var have) && have is not null && Text(have) == Text(value)) continue;

            target.FieldValues[name] = value;
            changed                  = true;
        }

        if (!changed) return false;

        target.Modified = now;
        return db.AddItem(target) ? true : null;
    }

    private static string Text(object value)
    {
        return value switch
               {
                   DateTime d => d.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                   IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                   _ => value.ToString() ?? string.Empty
               };
    }

    // ---- projection filters --------------------------------------------------------------------

    /// <summary>Whether the object passes the filter (no filter passes everything).</summary>
    public static bool Passes(WorldFilter? filter, IReadOnlyDictionary<string, object?> values)
    {
        return filter is null || Evaluate(filter, values, 0);
    }

    private static bool Evaluate(WorldFilter filter, IReadOnlyDictionary<string, object?> values, int depth)
    {
        if (depth > 32) return false; // a filter that refers back to itself

        var  op       = filter.Operation;
        bool negate   = op.HasFlag(FilterOperation.Negate);
        var  field    = filter.Field is { } f && values.TryGetValue(f.Name, out var v) ? v : null;
        bool present  = filter.Field is not null && values.ContainsKey(filter.Field.Name);

        bool own;
        if (op.HasFlag(FilterOperation.FieldValueStringMatch) || op.HasFlag(FilterOperation.FieldValueReferenceMatch))
            own = field is not null && string.Equals(Text(field), filter.Value ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        else if (op.HasFlag(FilterOperation.FieldValueNumericMatch))
            own = field is not null && double.TryParse(Text(field), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                  double.TryParse(filter.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var wanted) && number.Equals(wanted);
        else if (op.HasFlag(FilterOperation.FieldValueExists))
            own = present;
        else if (op.HasFlag(FilterOperation.FieldValuePresent))
            own = present && field is not null && Text(field).Length > 0;
        else
            own = true; // True / False: no test of its own

        if (negate) own = !own;

        // chained: this test, combined with the next
        if (filter.Ref is { } next)
        {
            if (op.HasFlag(FilterOperation.AndChained)) return own && Evaluate(next, values, depth + 1);
            if (op.HasFlag(FilterOperation.OrChained)) return own || Evaluate(next, values, depth + 1);
        }

        return own;
    }
}
