using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MoonSweeperEditor.Core;

public sealed class WalletEntry
{
    public required string Owner { get; init; }
    public decimal Dollars { get; set; }
    public decimal PendingKilograms { get; set; }
}

public sealed class OwnedTool
{
    public required string Id { get; init; }
    public int Value { get; set; }
}

public sealed class Inventory
{
    public required string Owner { get; init; }
    public int Header { get; set; }
    public List<OwnedTool> Tools { get; } = [];
}

public sealed class Hotbar
{
    public required string Owner { get; init; }
    public int Selected { get; set; }
    public List<string> Slots { get; } = [];
}

public sealed class Canister
{
    public required string Key { get; init; }
    public double Amount { get; set; }
    public double Capacity { get; set; }
}

public sealed class ToolLevel
{
    public required string Id { get; init; }
    public int Level { get; set; }
    public double Progress { get; set; }
}

public sealed class ToolLevelSet
{
    public required string Owner { get; init; }
    public string Equipped { get; set; } = "";
    public List<ToolLevel> Levels { get; } = [];
}

public sealed class TreeNode
{
    public required string Id { get; init; }
    public int Level { get; set; }
}

/// <summary>One lifetime statistic. Kind is a Loc key ("StatEarned", "StatEarnedBy", "StatEarned2").</summary>
public sealed class StatValue(string kind, string? player, int offset, double value)
{
    public string Kind { get; } = kind;
    public string? Player { get; } = player;
    public string Label => Player is null ? Loc.T(Kind) : Loc.T(Kind, Player);
    public int Offset { get; } = offset;
    public double Value { get; set; } = value;
}

public sealed class UpgradeTree
{
    public required string Owner { get; init; }
    public List<TreeNode> Nodes { get; } = [];
}

/// <summary>
/// A vehicle bought at a garage. Only the upgrade levels are editable; they are patched in place, so the
/// rest of the record (position, odometer, driver) stays byte for byte.
/// </summary>
public sealed class OwnedVehicle
{
    public int Garage { get; init; }
    /// <summary>Vehicle type, see <see cref="GameData.VehicleKinds"/>.</summary>
    public int Kind { get; init; }
    public required string Owner { get; init; }
    public required string OwnerName { get; init; }
    public double Odometer { get; init; }
    /// <summary>One level per upgrade, in the order of <see cref="GameData.VehicleUpgrades"/>.</summary>
    public required byte[] Levels { get; init; }
    /// <summary>Position of the first level byte in <see cref="SessionData.Raw"/>.</summary>
    public int LevelsOffset { get; init; }
    /// <summary>Start and length of the whole record in <see cref="SessionData.Raw"/>.</summary>
    public int RecordOffset { get; init; }
    public int RecordLength { get; init; }
    /// <summary>Remove the vehicle (and its hopper contents) when the save is built.</summary>
    public bool Delete { get; set; }
    /// <summary>Canister key of the vehicle's hopper.</summary>
    public string HopperKey => $"garage/{Garage}/{Kind}/{Owner}";
}

/// <summary>
/// An object placed in the world (machine, solar panel, robot home, ...):
///   int32 id, string owner, float x, float y, float z, float yaw, 12 bytes, int32 kind
/// Kept byte for byte; only removed when <see cref="Delete"/> is set.
/// </summary>
public sealed class PlacedObject
{
    public int Id { get; init; }
    public required string Owner { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
    /// <summary>Structure kind, see <see cref="GameData.ObjectKinds"/>.</summary>
    public int Kind { get; init; }
    /// <summary>The whole record as stored in the save.</summary>
    public required byte[] Record { get; init; }
    public bool Delete { get; set; }

    /// <summary>True if the canister belongs to this object ("robot/&lt;id&gt;", "robotdock/&lt;id&gt;", ...).</summary>
    public bool OwnsCanister(string key)
    {
        int slash = key.IndexOf('/');
        return slash > 0 && key.AsSpan(slash + 1).SequenceEqual(Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
            && key.AsSpan(0, slash).IndexOfAnyExceptInRange('a', 'z') < 0;
    }
}

/// <summary>
/// The player-state block of the decompressed session data. Everything before it (terrain, regions)
/// and after it (robots, scores, landmarks) is kept byte for byte.
///
///   [statistics, see ReadStats]                          directly in front, patched in place
///   wallet        int32 n × (string owner, decimal dollars, decimal pendingKilograms)
///   inventories   int32 n × (string owner, int32, int32 m × (string tool, int32))
///   piles         int32 nextId, int32 n × (int32, string, 57 bytes)
///   buildings     int32 nextId, int32 n × (int32 id, string owner, 7 × float, int32 kind), see PlacedObject
///   hotbars       int32 n × (string owner, int32 selected, int32 m × string tool)
///   canisters     int32 n × (string key, double amount, double capacity)
///   conveyors     int32 nextId, int32 n × (int32, string, 48 bytes, byte k, k × 24 bytes, byte)
///                 (before the 2026-11-16 update: 48 bytes only, no k and no trailing byte)
///   rotations     int32 n × 24 bytes, int32, int32
///   tool levels   int32 n × (string owner, string equipped, int32 m × (string tool, int32 level, double))
///   upgrade tree  int32 n × (string owner, int32 m × (string node, int32 level))
///
/// Strings and decimals use the .NET BinaryWriter layout. Offsets move between saves, so the block is
/// located by trying every "team" wallet entry and accepting only a parse that re-serializes byte-identically.
/// </summary>
public sealed class SessionData
{
    const int MinStatsSize = 21;
    static readonly byte[] TeamKey = [4, (byte)'t', (byte)'e', (byte)'a', (byte)'m'];
    // Tool and upgrade ids. The game itself uses "nailbrush" and "logi.transfer", but mods add their own
    // (upper case, several dots, ':' or '-'), so any short printable ASCII name is accepted. False matches
    // are still ruled out by the byte-identical round trip of the whole block.
    static readonly Regex IdPattern = new(@"^[\x21-\x7e]([\x20-\x7e]{0,126}[\x21-\x7e])?$", RegexOptions.Compiled);

    public byte[] Raw { get; }
    public int Start { get; private set; }
    public int End { get; private set; }

    /// <summary>Lifetime statistics in front of the wallet (empty if the layout was not recognised).</summary>
    public List<StatValue> Stats { get; } = [];

    public List<WalletEntry> Wallet { get; } = [];
    public List<Inventory> Inventories { get; } = [];
    public List<Hotbar> Hotbars { get; } = [];
    public List<Canister> Canisters { get; } = [];
    public List<ToolLevelSet> ToolLevels { get; } = [];
    public List<UpgradeTree> Trees { get; } = [];
    /// <summary>Owned vehicles (empty if the save has none or the list was not recognised).</summary>
    public List<OwnedVehicle> Vehicles { get; } = [];
    /// <summary>Objects placed in the world, in save order.</summary>
    public List<PlacedObject> Objects { get; } = [];

    public int PileCount { get; private set; }
    public int BuildingCount => Objects.Count;
    public int ConveyorCount { get; private set; }

    /// <summary>Ids of the objects that are removed when the save is built (for side files like robot_poses.moon).</summary>
    public IReadOnlyList<int> DeletedObjectIds => [.. Objects.Where(o => o.Delete).Select(o => o.Id)];

    byte[] piles = [], conveyors = [], rotations = [];
    int nextObjectId;
    int vehicleListOffset = -1;
    bool legacyConveyors;

    // Since the game update of 2026-11-16 each conveyor ends with a byte count k, k extra 24-byte points
    // (belts with bends; straight belts have k = 0) and one more byte. Older saves have neither.
    static readonly bool[] ConveyorLayouts = [false, true];
    const int ConveyorBase = 48, ConveyorPoint = 24, MaxConveyorPoints = 64;

    SessionData(byte[] raw) => Raw = raw;

    public WalletEntry? Team => Wallet.FirstOrDefault(w => w.Owner == "team");

    public static SessionData Parse(byte[] raw)
    {
        var found = new List<SessionData>();
        var deepest = (Offset: -1, Section: "");
        int from = 0;
        while (true)
        {
            int i = raw.AsSpan(from).IndexOf(TeamKey);
            if (i < 0) break;
            i += from;
            foreach (int start in CandidateStarts(raw, i))
            foreach (bool legacy in ConveyorLayouts)
            {
                var parsed = TryParse(raw, start, legacy, ref deepest);
                if (parsed is not null && !found.Any(f => f.Start == parsed.Start)) found.Add(parsed);
            }
            from = i + 1;
        }

        return found.Count switch
        {
            1 => found[0],
            0 when deepest.Offset >= 0 => throw new InvalidDataException(
                Loc.T("ErrNoPlayerData") + "\n" + Loc.T("ErrStoppedAt", deepest.Section, deepest.Offset)),
            0 => throw new InvalidDataException(Loc.T("ErrNoPlayerData")),
            _ => throw new InvalidDataException(Loc.T("ErrAmbiguous", found.Count)),
        };
    }

    // The wallet is normally written with "team" first; also allow a few entries in front of it.
    static IEnumerable<int> CandidateStarts(byte[] raw, int teamIndex)
    {
        int p = teamIndex;
        for (int k = 0; k < 4; k++)
        {
            if (p - 4 >= 0) yield return p - 4;
            int prev = -1;
            for (int len = 1; len <= 64; len++)
            {
                int c = p - 32 - len - 1;
                if (c < 4) break;
                if (raw[c] == len && IsPrintable(raw.AsSpan(c + 1, len))) { prev = c; break; }
            }
            if (prev < 0) yield break;
            p = prev;
        }
    }

    // deepest: the furthest point any candidate reached after a readable wallet, for the error message.
    static SessionData? TryParse(byte[] raw, int start, bool legacyConveyors, ref (int Offset, string Section) deepest)
    {
        var r = new Reader(raw, start);
        try
        {
            var data = new SessionData(raw) { Start = start, legacyConveyors = legacyConveyors };
            data.Read(r);
            byte[] again = data.SerializeBlock();
            if (!again.AsSpan().SequenceEqual(raw.AsSpan(start, data.End - start))) return null;
            data.ReadStats();
            data.ReadVehicles();
            return data;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IndexOutOfRangeException or EndOfStreamException or DecoderFallbackException or OverflowException)
        {
            if (r.Section.Length > 0 && r.Pos - start > deepest.Offset) deepest = (r.Pos - start, r.Section);
            return null;
        }
    }

    void Read(Reader r)
    {
        int n = r.Count(64);
        if (n == 0) throw new FormatException();
        for (int k = 0; k < n; k++)
            Wallet.Add(new WalletEntry { Owner = r.Text(), Dollars = r.Decimal(), PendingKilograms = r.Decimal() });

        r.Section = "inventories";
        n = r.Count(64);
        for (int k = 0; k < n; k++)
        {
            var inv = new Inventory { Owner = r.Text(), Header = r.I32() };
            int m = r.Count(256);
            for (int t = 0; t < m; t++) inv.Tools.Add(new OwnedTool { Id = r.Id(IdPattern), Value = r.I32() });
            Inventories.Add(inv);
        }

        r.Section = "piles";
        int s = r.Pos;
        r.I32();
        PileCount = r.Count(10_000_000);
        for (int k = 0; k < PileCount; k++) { r.I32(); r.Text(); r.Skip(57); }
        piles = r.Slice(s);

        r.Section = "buildings";
        nextObjectId = r.I32();
        n = r.Count(10_000_000);
        for (int k = 0; k < n; k++)
        {
            s = r.Pos;
            int id = r.I32();
            string owner = r.Text();
            float x = r.F32(), y = r.F32(), z = r.F32();
            r.Skip(16);
            int kind = r.I32();
            Objects.Add(new PlacedObject { Id = id, Owner = owner, X = x, Y = y, Z = z, Kind = kind, Record = r.Slice(s) });
        }

        r.Section = "hotbars";
        n = r.Count(64);
        for (int k = 0; k < n; k++)
        {
            var bar = new Hotbar { Owner = r.Text(), Selected = r.I32() };
            int m = r.Count(64);
            for (int t = 0; t < m; t++)
            {
                string slot = r.Text();
                if (slot.Length > 0 && !IdPattern.IsMatch(slot)) throw new FormatException();
                bar.Slots.Add(slot);
            }
            Hotbars.Add(bar);
        }

        r.Section = "canisters";
        n = r.Count(1_000_000);
        for (int k = 0; k < n; k++)
            Canisters.Add(new Canister { Key = r.Text(), Amount = r.F64(), Capacity = r.F64() });

        r.Section = "conveyors";
        s = r.Pos;
        r.I32();
        ConveyorCount = r.Count(10_000_000);
        for (int k = 0; k < ConveyorCount; k++)
        {
            r.I32();
            r.Text();
            r.Skip(ConveyorBase);
            if (legacyConveyors) continue;
            int points = r.U8();
            if (points > MaxConveyorPoints) throw new FormatException();
            r.Skip(points * ConveyorPoint);
            r.U8();
        }
        conveyors = r.Slice(s);

        r.Section = "rotations";
        s = r.Pos;
        n = r.Count(10_000_000);
        r.Skip(n * 24);
        r.I32();
        r.I32();
        rotations = r.Slice(s);

        r.Section = "tool levels";
        n = r.Count(64);
        for (int k = 0; k < n; k++)
        {
            var set = new ToolLevelSet { Owner = r.Text(), Equipped = r.Text() };
            int m = r.Count(256);
            for (int t = 0; t < m; t++)
                set.Levels.Add(new ToolLevel { Id = r.Id(IdPattern), Level = r.I32(), Progress = r.F64() });
            ToolLevels.Add(set);
        }

        r.Section = "upgrade tree";
        n = r.Count(64);
        for (int k = 0; k < n; k++)
        {
            var tree = new UpgradeTree { Owner = r.Text() };
            int m = r.Count(1024);
            for (int t = 0; t < m; t++) tree.Nodes.Add(new TreeNode { Id = r.Id(IdPattern), Level = r.I32() });
            Trees.Add(tree);
        }

        End = r.Pos;
    }

    // Statistics directly in front of the wallet:
    //   bool 1 | double earned | int32 n × (string player, double earned) | double earned
    // Found by scanning backwards for a layout that ends exactly at the wallet; only patched in place.
    void ReadStats()
    {
        for (int p = Start - MinStatsSize; p >= Math.Max(0, Start - MinStatsSize - 1024); p--)
        {
            if (Raw[p] != 1) continue;
            try
            {
                var r = new Reader(Raw, p + 1);
                var offsets = new List<(string Kind, string? Player, int Offset)> { ("StatEarned", null, r.Pos) };
                if (!Finite(r.F64())) continue;
                int n = r.Count(16);
                for (int k = 0; k < n; k++)
                {
                    string who = r.Text();
                    offsets.Add(("StatEarnedBy", who, r.Pos));
                    if (!Finite(r.F64())) throw new FormatException();
                }
                offsets.Add(("StatEarned2", null, r.Pos));
                if (!Finite(r.F64()) || r.Pos != Start) continue;

                Stats.AddRange(offsets.Select(o => new StatValue(o.Kind, o.Player, o.Offset, BitConverter.ToDouble(Raw, o.Offset))));
                return;
            }
            catch (FormatException) { }
            catch (DecoderFallbackException) { }
        }

        static bool Finite(double v) => double.IsFinite(v) && v >= 0;
    }

    // Owned vehicles, somewhere after the block (game versions with per-vehicle upgrades):
    //   int32 n × (int32 garage, byte kind, string owner, string ownerName, byte, string driver,
    //              3 × float position, 4 × float rotation, double odometer, byte m, m × byte level)
    // The list is found by scanning the rest of the data for a run that matches this layout exactly;
    // if there is not exactly one, vehicles are left alone.
    const int MaxVehicles = 64, MaxVehicleUpgrades = 16, MaxVehicleLevel = 20;

    void ReadVehicles()
    {
        List<OwnedVehicle>? found = null;
        int foundAt = -1;
        for (int p = End; p + 4 <= Raw.Length; p++)
        {
            int n = BinaryPrimitives.ReadInt32LittleEndian(Raw.AsSpan(p));
            if (n is < 1 or > MaxVehicles) continue;
            var list = TryReadVehicles(p);
            if (list is null) continue;
            if (found is not null) return; // ambiguous
            found = list;
            foundAt = p;
        }
        if (found is null) return;
        Vehicles.AddRange(found);
        vehicleListOffset = foundAt;
    }

    List<OwnedVehicle>? TryReadVehicles(int p)
    {
        try
        {
            var r = new Reader(Raw, p);
            int n = r.Count(MaxVehicles);
            var list = new List<OwnedVehicle>(n);
            Span<float> f = stackalloc float[7];
            for (int k = 0; k < n; k++)
            {
                int recordOffset = r.Pos;
                int garage = r.I32();
                if (garage is < 0 or > 100_000) return null;
                int kind = r.U8();
                string owner = r.Text();
                string ownerName = r.Text();
                if (owner.Length == 0 || !IdPattern.IsMatch(owner)) return null;
                if (r.U8() > 1) return null;
                r.Text();
                for (int i = 0; i < 7; i++)
                {
                    f[i] = r.F32();
                    if (!float.IsFinite(f[i])) return null;
                }
                double norm = Math.Sqrt(f[3] * f[3] + f[4] * f[4] + f[5] * f[5] + f[6] * f[6]);
                if (Math.Abs(norm - 1) > 0.02) return null;
                double odometer = r.F64();
                if (!double.IsFinite(odometer) || odometer < 0) return null;
                int m = r.U8();
                if (m is < 1 or > MaxVehicleUpgrades) return null;
                int offset = r.Pos;
                byte[] levels = r.Bytes(m);
                if (levels.Any(l => l > MaxVehicleLevel)) return null;
                list.Add(new OwnedVehicle
                {
                    Garage = garage, Kind = kind, Owner = owner, OwnerName = ownerName,
                    Odometer = odometer, Levels = levels, LevelsOffset = offset,
                    RecordOffset = recordOffset, RecordLength = r.Pos - recordOffset,
                });
            }
            return list;
        }
        catch (Exception e) when (e is FormatException or DecoderFallbackException)
        {
            return null;
        }
    }

    byte[] SerializeBlock()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, new UTF8Encoding(false), leaveOpen: true))
        {
            w.Write(Wallet.Count);
            foreach (var e in Wallet) { w.Write(e.Owner); w.Write(e.Dollars); w.Write(e.PendingKilograms); }

            w.Write(Inventories.Count);
            foreach (var inv in Inventories)
            {
                w.Write(inv.Owner); w.Write(inv.Header); w.Write(inv.Tools.Count);
                foreach (var t in inv.Tools) { w.Write(t.Id); w.Write(t.Value); }
            }

            w.Write(piles);
            w.Write(nextObjectId); // ids of removed objects are not reused, like in the game
            var kept = Objects.Where(o => !o.Delete).ToList();
            w.Write(kept.Count);
            foreach (var o in kept) w.Write(o.Record);

            w.Write(Hotbars.Count);
            foreach (var bar in Hotbars)
            {
                w.Write(bar.Owner); w.Write(bar.Selected); w.Write(bar.Slots.Count);
                foreach (var slot in bar.Slots) w.Write(slot);
            }

            var deletedObjects = Objects.Where(o => o.Delete).ToList();
            var deletedHoppers = Vehicles.Where(v => v.Delete).Select(v => v.HopperKey).ToHashSet();
            var canisters = Canisters
                .Where(c => !deletedHoppers.Contains(c.Key) && !deletedObjects.Any(o => o.OwnsCanister(c.Key)))
                .ToList();
            w.Write(canisters.Count);
            foreach (var c in canisters) { w.Write(c.Key); w.Write(c.Amount); w.Write(c.Capacity); }

            w.Write(conveyors);
            w.Write(rotations);

            w.Write(ToolLevels.Count);
            foreach (var set in ToolLevels)
            {
                w.Write(set.Owner); w.Write(set.Equipped); w.Write(set.Levels.Count);
                foreach (var l in set.Levels) { w.Write(l.Id); w.Write(l.Level); w.Write(l.Progress); }
            }

            w.Write(Trees.Count);
            foreach (var tree in Trees)
            {
                w.Write(tree.Owner); w.Write(tree.Nodes.Count);
                foreach (var node in tree.Nodes) { w.Write(node.Id); w.Write(node.Level); }
            }
        }
        return ms.ToArray();
    }

    /// <summary>Returns new decompressed session data with all edits applied.</summary>
    public byte[] Build()
    {
        byte[] block = SerializeBlock();

        // Everything behind the block is kept, except for the vehicle levels (patched in place) and removed vehicles.
        byte[] tail = Raw.AsSpan(End).ToArray();
        foreach (var v in Vehicles)
            v.Levels.CopyTo(tail, v.LevelsOffset - End);
        var removed = Vehicles.Where(v => v.Delete).OrderBy(v => v.RecordOffset).ToList();
        if (removed.Count > 0)
        {
            using var t = new MemoryStream();
            int from = 0;
            void CopyTo(int to) { t.Write(tail, from, to - from); from = to; }
            CopyTo(vehicleListOffset - End);
            Span<byte> count = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(count, Vehicles.Count - removed.Count);
            t.Write(count);
            from += 4;
            foreach (var v in removed)
            {
                CopyTo(v.RecordOffset - End);
                from += v.RecordLength;
            }
            CopyTo(tail.Length);
            tail = t.ToArray();
        }

        var result = new byte[Start + block.Length + tail.Length];
        Raw.AsSpan(0, Start).CopyTo(result);
        block.CopyTo(result, Start);
        tail.CopyTo(result, Start + block.Length);

        foreach (var stat in Stats)
            BinaryPrimitives.WriteDoubleLittleEndian(result.AsSpan(stat.Offset), stat.Value);
        return result;
    }

    static bool IsPrintable(ReadOnlySpan<byte> s)
    {
        foreach (byte ch in s)
            if (ch is < 0x20 or > 0x7e) return false;
        return true;
    }

    sealed class Reader(byte[] data, int pos)
    {
        static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

        public int Pos { get; private set; } = pos;
        public string Section { get; set; } = "";
        readonly int start = pos;

        ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || Pos + n > data.Length) throw new FormatException();
            var span = data.AsSpan(Pos, n);
            Pos += n;
            return span;
        }

        public void Skip(int n) => Take(n);
        public byte U8() => Take(1)[0];
        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public double F64() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
        public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
        public byte[] Bytes(int n) => Take(n).ToArray();

        public int Count(int max)
        {
            int n = I32();
            if (n < 0 || n > max) throw new FormatException();
            return n;
        }

        public decimal Decimal()
        {
            var s = Take(16);
            int lo = BinaryPrimitives.ReadInt32LittleEndian(s), mid = BinaryPrimitives.ReadInt32LittleEndian(s[4..]);
            int hi = BinaryPrimitives.ReadInt32LittleEndian(s[8..]), flags = BinaryPrimitives.ReadInt32LittleEndian(s[12..]);
            if ((flags & 0x7F00FFFF) != 0 || ((flags >> 16) & 0xFF) > 28) throw new FormatException();
            return new decimal([lo, mid, hi, flags]);
        }

        public string Text()
        {
            int len = 0, shift = 0;
            while (true)
            {
                if (shift > 28) throw new FormatException();
                byte b = Take(1)[0];
                len |= (b & 0x7F) << shift;
                shift += 7;
                if (b < 0x80) break;
            }
            if (len > 512) throw new FormatException();
            string s = Strict.GetString(Take(len));
            foreach (char ch in s)
                if (char.IsControl(ch)) throw new FormatException();
            return s;
        }

        public string Id(Regex pattern)
        {
            string s = Text();
            if (!pattern.IsMatch(s)) throw new FormatException();
            return s;
        }

        public byte[] Slice(int from) => data.AsSpan(from, Pos - from).ToArray();

        public override string ToString() => $"@0x{Pos:X} (start 0x{start:X})";
    }
}
