using MoonSweeperEditor.Core;

if (args.Length == 2 && args[0] == "--e2e") return EndToEnd(args[1]);
if (args.Length >= 2 && args[0] == "--kinds") return Kinds(args[1..]);

// Read-only checks: every session.moon below the given folders must parse, round-trip byte-identically,
// and survive an edit + re-encode cycle (done in memory only).
int failures = 0, files = 0;
foreach (string root in args)
foreach (string path in Directory.EnumerateFiles(root, "session.moon*", SearchOption.AllDirectories))
{
    if (path.EndsWith(".editor-tmp")) continue;
    files++;
    try
    {
        byte[] raw = MoonContainer.ReadRaw(path);
        var data = SessionData.Parse(raw);
        if (!data.Build().AsSpan().SequenceEqual(raw)) throw new Exception("round-trip differs");

        // Edit everything the UI can touch, then re-encode and parse again.
        data.Team!.Dollars = 123456789.12m;
        foreach (var s in data.Stats) s.Value += 1;
        foreach (var inv in data.Inventories)
            foreach (var t in GameData.Tools.Where(t => !t.AlwaysOwned))
                if (!inv.Tools.Any(x => x.Id == t.Id)) inv.Tools.Add(new OwnedTool { Id = t.Id });
        foreach (var set in data.ToolLevels)
        {
            foreach (var t in GameData.Tools.Where(t => t.Upgradable))
                if (!set.Levels.Any(l => l.Id == t.Id)) set.Levels.Add(new ToolLevel { Id = t.Id, Level = 1 });
            set.Levels.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            foreach (var l in set.Levels) l.Level = GameData.MaxToolLevel;
        }
        foreach (var tree in data.Trees)
            foreach (var n in GameData.Nodes)
                if (tree.Nodes.FirstOrDefault(x => x.Id == n.Id) is { } node) node.Level++;
                else tree.Nodes.Add(new TreeNode { Id = n.Id, Level = 1 });
        foreach (var c in data.Canisters) c.Amount = c.Capacity;
        var vehicleLevels = new List<byte[]>();
        foreach (var v in data.Vehicles)
        {
            for (int k = 0; k < v.Levels.Length; k++) v.Levels[k] = (byte)(GameData.VehicleUpgradeMax(v.Kind, k) > 0 ? 1 : 0);
            vehicleLevels.Add([.. v.Levels]);
        }

        byte[] edited = data.Build();
        var again = SessionData.Parse(MoonContainer.Decode(MoonContainer.Encode(edited)));
        if (again.Team!.Dollars != 123456789.12m) throw new Exception("balance not kept");
        if (again.Stats.Count != data.Stats.Count || again.Stats.Zip(data.Stats).Any(p => p.First.Value != p.Second.Value)) throw new Exception("stats not kept");
        if (again.Trees.Count > 0 && again.Trees[0].Nodes.Count < GameData.Nodes.Count) throw new Exception("tree not kept");
        if (again.Vehicles.Count != data.Vehicles.Count) throw new Exception("vehicles not found again");
        for (int i = 0; i < again.Vehicles.Count; i++)
            if (!again.Vehicles[i].Levels.AsSpan().SequenceEqual(vehicleLevels[i])) throw new Exception("vehicle levels not kept");

        // Apart from the vehicle levels the tail must be untouched.
        byte[] tailNow = again.Raw.AsSpan(again.End).ToArray(), tailBefore = raw.AsSpan(data.End).ToArray();
        if (tailNow.Length != tailBefore.Length) throw new Exception("tail length changed");
        foreach (var v in data.Vehicles)
            Array.Copy(tailNow, v.LevelsOffset - data.End, tailBefore, v.LevelsOffset - data.End, v.Levels.Length);
        if (!tailNow.AsSpan().SequenceEqual(tailBefore)) throw new Exception("tail changed");

        // Removing objects and a vehicle: exactly those records and their canisters disappear, nothing else.
        string removedInfo = "";
        {
            var del = SessionData.Parse(raw);
            var gone = del.Objects.Where(o => GameData.FindObjectKind(o.Kind)?.CanDelete == true).ToList();
            foreach (var o in gone) o.Delete = true;
            var goneVehicle = del.Vehicles.LastOrDefault();
            if (goneVehicle is not null) goneVehicle.Delete = true;
            if (gone.Count > 0 || goneVehicle is not null)
            {
                var after = SessionData.Parse(MoonContainer.Decode(MoonContainer.Encode(del.Build())));
                var keptIds = del.Objects.Where(o => !o.Delete).Select(o => o.Id).ToList();
                if (!after.Objects.Select(o => o.Id).SequenceEqual(keptIds)) throw new Exception("objects not removed correctly");
                var expectCans = del.Canisters.Where(c => !gone.Any(o => o.OwnsCanister(c.Key)) && c.Key != goneVehicle?.HopperKey).Select(c => c.Key).ToList();
                if (!after.Canisters.Select(c => c.Key).SequenceEqual(expectCans)) throw new Exception("canisters not removed correctly");
                if (after.Canisters.Any(c => gone.Any(o => o.OwnsCanister(c.Key)))) throw new Exception("object canister left");
                var expectVeh = del.Vehicles.Where(v => !v.Delete).ToList();
                if (after.Vehicles.Count != expectVeh.Count && expectVeh.Count > 0) throw new Exception("vehicle not removed");
                for (int i = 0; i < after.Vehicles.Count; i++)
                    if (after.Vehicles[i].Kind != expectVeh[i].Kind || !after.Vehicles[i].Levels.AsSpan().SequenceEqual(expectVeh[i].Levels))
                        throw new Exception("other vehicles changed");
                // Tail: same as before minus the removed vehicle record, with the count lowered.
                byte[] t0 = raw.AsSpan(del.End).ToArray(), t1 = after.Raw.AsSpan(after.End).ToArray();
                int removedBytes = goneVehicle?.RecordLength ?? 0;
                if (t1.Length != t0.Length - removedBytes) throw new Exception("tail length wrong");
                if (goneVehicle is not null)
                {
                    int at = goneVehicle.RecordOffset - del.End;
                    int countAt = del.Vehicles[0].RecordOffset - del.End - 4;
                    byte[] before0 = t0[..at], before1 = t1[..at];
                    if (BitConverter.ToInt32(before1, countAt) != del.Vehicles.Count - 1) throw new Exception("vehicle count not lowered");
                    Array.Copy(before0, countAt, before1, countAt, 4);
                    if (!before1.AsSpan().SequenceEqual(before0)) throw new Exception("tail before vehicle changed");
                    if (!t1.AsSpan(at).SequenceEqual(t0.AsSpan(at + removedBytes))) throw new Exception("tail after vehicle changed");
                }
                else if (!t1.AsSpan().SequenceEqual(t0)) throw new Exception("tail changed by object removal");
                removedInfo = $", removed {gone.Count} objects{(goneVehicle is null ? "" : " + 1 vehicle")}";
            }
        }

        Console.WriteLine($"OK   {path}\n     start=0x{data.Start:X} end=0x{data.End:X} size={raw.Length}, " +
            $"wallet={data.Team.Dollars}, tools={data.Inventories.Sum(i => i.Tools.Count)}, nodes={data.Trees.Sum(t => t.Nodes.Count)}, " +
            $"canisters={data.Canisters.Count}, vehicles={string.Join(" ", data.Vehicles.Select(v => $"{v.Kind}:{string.Join("", raw.AsSpan(v.LevelsOffset, v.Levels.Length).ToArray())}"))}, buildings={data.BuildingCount} ({string.Join(" ", data.Objects.GroupBy(o => o.Kind).Select(g => $"{g.Key}:{g.Count()}"))}), conveyors={data.ConveyorCount}{removedInfo}, stats={string.Join(" | ", data.Stats.Select(s => s.Label + "=" + s.Value))}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL {path}: {ex.Message}");
    }
}
Console.WriteLine($"{files} files, {failures} failures");
return failures == 0 ? 0 : 1;

// Diagnostics: for every object kind, which canisters, robot poses and other references (its id as int32
// behind the block) exist. Used to decide which kinds can be removed safely.
static int Kinds(string[] roots)
{
    var seen = new HashSet<string>();
    foreach (string root in roots)
    foreach (string path in Directory.EnumerateFiles(root, "session.moon*", SearchOption.AllDirectories))
    {
        if (path.EndsWith(".editor-tmp")) continue;
        SessionData data;
        try { data = SessionData.Parse(MoonContainer.ReadRaw(path)); } catch { continue; }
        if (!seen.Add(MoonContainer.Hash(data.Raw))) continue;
        var poses = new HashSet<int>();
        string posesPath = Path.Combine(Path.GetDirectoryName(path)!, "robot_poses.moon");
        if (File.Exists(posesPath))
        {
            byte[] p = File.ReadAllBytes(posesPath);
            if (p.Length >= 12 && p[0] == 'R')
                for (int k = 0; k < BitConverter.ToInt32(p, 8); k++) poses.Add(BitConverter.ToInt32(p, 12 + k * 28));
        }
        byte[] tail = data.Raw.AsSpan(data.End).ToArray();
        byte[] head = data.Raw.AsSpan(0, data.Start).ToArray();
        Console.WriteLine($"{path.Replace(Environment.UserName, "<user>")} objects={data.Objects.Count} poses={string.Join(",", poses.Order())}");
        foreach (var g in data.Objects.GroupBy(o => o.Kind).OrderBy(g => g.Key))
        {
            var cans = data.Canisters.Where(c => g.Any(o => o.OwnsCanister(c.Key))).GroupBy(c => c.Key[..c.Key.IndexOf('/')])
                .Select(c => $"{c.Key}:{c.Count()}");
            int tailHits = g.Count(o => tail.AsSpan().IndexOf(BitConverter.GetBytes(o.Id)) >= 0);
            int headHits = g.Count(o => head.AsSpan().IndexOf(BitConverter.GetBytes(o.Id)) >= 0);
            Console.WriteLine($"   kind {g.Key,4} {GameData.FindObjectKind(g.Key)?.En ?? "?",-20} n={g.Count(),4} canisters[{string.Join(" ", cans)}] " +
                $"tailHits={tailHits} headHits={headHits} poses={g.Count(o => poses.Contains(o.Id))} ids={string.Join(",", g.Take(6).Select(o => o.Id))}");
        }
        var loose = data.Canisters.Where(c => !c.Key.StartsWith("garage/") && !data.Objects.Any(o => o.OwnsCanister(c.Key))).Select(c => c.Key).ToList();
        if (loose.Count > 0) Console.WriteLine($"   canisters without object: {string.Join(" ", loose.Take(16))}{(loose.Count > 16 ? " …" : "")}");
    }
    return 0;
}

// Writes through SaveStore exactly like the editor does. Only use on a COPY of the save folder.
static int EndToEnd(string root)
{
    var store = new SaveStore(root);
    var slot = store.LoadSlots().First(s => s.CanEdit);
    byte[] before = File.ReadAllBytes(slot.SessionPath!);
    var data = SessionData.Parse(slot.Data!.Raw);
    data.Team!.Dollars = 4242424.42m;
    data.Trees[0].Nodes[0].Level += 1;
    data.Canisters[1].Amount = data.Canisters[1].Capacity;
    int vehicleLevel = -1;
    if (data.Vehicles.Count > 0)
    {
        var v = data.Vehicles[0];
        v.Levels[0] = (byte)(v.Levels[0] > 0 ? v.Levels[0] - 1 : 1);
        vehicleLevel = v.Levels[0];
    }
    // Prefer a robot home (it also has an entry in robot_poses.moon).
    var goneObject = data.Objects.Where(o => GameData.FindObjectKind(o.Kind)?.CanDelete == true)
        .OrderByDescending(o => o.Kind is 91 or 92 or 99).FirstOrDefault();
    if (goneObject is not null) goneObject.Delete = true;
    string posesPath = Path.Combine(Path.GetDirectoryName(slot.SessionPath!)!, "robot_poses.moon");
    byte[]? posesBefore = File.Exists(posesPath) ? File.ReadAllBytes(posesPath) : null;
    string backup = store.Save(slot, data);

    var reloaded = store.LoadSlots().First(s => s.Key == slot.Key);
    Check(reloaded.Data!.Team!.Dollars == 4242424.42m, "balance written");
    Check(reloaded.Dollars == 4242424.42, "slot.json dollars updated");
    Check(reloaded.Data.Trees[0].Nodes[0].Level == slot.Data.Trees[0].Nodes[0].Level + 1, "tree written");
    if (vehicleLevel >= 0) Check(reloaded.Data.Vehicles[0].Levels[0] == vehicleLevel, "vehicle level written");
    if (goneObject is not null)
    {
        Check(reloaded.Data.Objects.All(o => o.Id != goneObject.Id), $"object {goneObject.Id} removed");
        Check(!reloaded.Data.Canisters.Any(c => goneObject.OwnsCanister(c.Key)), "its canisters removed");
        if (posesBefore is not null)
        {
            byte[] posesNow = File.ReadAllBytes(posesPath);
            bool had = Enumerable.Range(0, (posesBefore.Length - 12) / 28).Any(k => BitConverter.ToInt32(posesBefore, 12 + k * 28) == goneObject.Id);
            Check(!had || posesNow.Length == posesBefore.Length - 28, "robot pose removed");
            Check(Enumerable.Range(0, (posesNow.Length - 12) / 28).All(k => BitConverter.ToInt32(posesNow, 12 + k * 28) != goneObject.Id), "no pose left for it");
            Check(File.ReadAllBytes(Path.Combine(backup, "robot_poses.moon")).AsSpan().SequenceEqual(posesBefore), "backup has old robot poses");
        }
    }
    Check(File.ReadAllBytes(Path.Combine(backup, "session.moon")).AsSpan().SequenceEqual(before), "backup has old file");

    // Stale data must be refused (file changed on disk since load).
    try { store.Save(slot, SessionData.Parse(slot.Data.Raw)); Check(false, "stale save refused"); }
    catch (InvalidOperationException) { Check(true, "stale save refused"); }

    store.Restore(reloaded, backup);
    Check(File.ReadAllBytes(slot.SessionPath!).AsSpan().SequenceEqual(before), "restore puts old file back");
    if (posesBefore is not null) Check(File.ReadAllBytes(posesPath).AsSpan().SequenceEqual(posesBefore), "restore puts old robot poses back");
    Console.WriteLine("end-to-end OK");
    return 0;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
        if (!ok) Environment.Exit(1);
    }
}
