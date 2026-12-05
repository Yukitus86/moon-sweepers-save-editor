using System.ComponentModel;
using System.Runtime.CompilerServices;
using MoonSweeperEditor.Core;

namespace MoonSweeperEditor;

/// <summary>
/// Base for editable rows; every change marks the editor as dirty. Translated labels are computed on read,
/// so <see cref="RaiseAll"/> after a language switch refreshes them.
/// </summary>
public abstract class Row : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public static event Action? AnyChanged;

    /// <summary>While true, writes from bindings are ignored (item containers are being rebuilt).</summary>
    public static bool Frozen { get; set; }

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Frozen || EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        AnyChanged?.Invoke();
        return true;
    }

    protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void RaiseAll() => Raise(string.Empty);
}

/// <summary>Hotbar / equipped-tool choice; "" is the empty slot.</summary>
public sealed record Choice(string Id)
{
    public string Name => Id.Length == 0 ? Loc.T("EmptySlot")
        : GameData.IsGameTool(Id) ? GameData.ToolName(Id) : GameData.ToolName(Id) + " · Mod";
    public override string ToString() => Name;
}

public sealed class WalletRow(WalletEntry e) : Row
{
    decimal dollars = e.Dollars, pending = e.PendingKilograms;

    public string Owner { get; } = e.Owner;
    public bool IsTeam => Owner == "team";
    public bool IsOther => !IsTeam;
    public string Label => IsTeam ? Loc.T("TeamAccount") : Loc.T("PlayerAccount", Owner);
    public decimal Dollars { get => dollars; set => Set(ref dollars, Math.Max(0, value)); }
    public decimal PendingKilograms { get => pending; set => Set(ref pending, Math.Max(0, value)); }
}

public sealed class StatRow(StatValue s) : Row
{
    double value = s.Value;

    public int Offset { get; } = s.Offset;
    public string Label => s.Label;
    public double Value { get => value; set => Set(ref this.value, Math.Max(0, value)); }
}

public sealed class ToolRow : Row
{
    bool owned;
    int level;

    public required string Id { get; init; }
    public bool Upgradable { get; init; }
    public bool AlwaysOwned { get; init; }

    public string Name => GameData.ToolName(Id);
    /// <summary>Added by a mod: not part of the game's own tool list.</summary>
    public bool IsMod => !GameData.IsGameTool(Id);
    public string? ModTip => IsMod ? Loc.T("ModToolTip") : null;
    public bool CanToggle => !AlwaysOwned;
    public string OwnedHint => AlwaysOwned ? Loc.T("StarterTool") : "";
    public IReadOnlyList<int> LevelOptions { get; } = Enumerable.Range(GameData.MinToolLevel, GameData.MaxToolLevel).ToList();

    public bool Owned { get => owned; set => Set(ref owned, value); }
    public int Level { get => level; set => Set(ref level, Math.Clamp(value, GameData.MinToolLevel, GameData.MaxToolLevel)); }

    int shownLevel;

    /// <summary>True once the user picked another level. The save's own value (which mods may push past 3)
    /// is only replaced then.</summary>
    public bool LevelChanged => level != shownLevel;

    internal void InitState(bool isOwned, int savedLevel)
    {
        owned = isOwned;
        level = shownLevel = Math.Clamp(savedLevel, GameData.MinToolLevel, GameData.MaxToolLevel);
    }
}

public sealed class NodeRow : Row
{
    int level;

    public required string Id { get; init; }
    public required string CategoryKey { get; init; }

    public string Category => IsMod ? "" : Loc.T(CategoryKey);
    public string Name => GameData.NodeName(Id);
    /// <summary>Added by a mod: not part of the game's own upgrade tree.</summary>
    public bool IsMod => !GameData.IsGameNode(Id);
    public string? ModTip => IsMod ? Loc.T("ModNodeTip") : null;
    public int Level
    {
        get => level;
        set { if (Set(ref level, Math.Clamp(value, 0, GameData.MaxTreeLevel))) Raise(nameof(LevelText)); }
    }
    public string LevelText => level == 0 ? Loc.T("NotBought") : Loc.T("LevelN", level);

    int savedLevel;

    /// <summary>True once the user picked another level; untouched nodes (including mod nodes) stay as saved.</summary>
    public bool LevelChanged => level != savedLevel;

    internal void InitLevel(int lvl) => level = savedLevel = lvl;
}

/// <summary>One owned vehicle with its upgrade levels.</summary>
public sealed class VehicleRow : Row
{
    bool delete;

    public VehicleRow(OwnedVehicle v)
    {
        Kind = v.Kind;
        OwnerName = v.OwnerName.Replace("**", "").Trim();
        for (int i = 0; i < v.Levels.Length; i++) Upgrades.Add(new VehicleUpgradeRow(v.Kind, i, v.Levels[i]));
    }

    public int Kind { get; }
    public string OwnerName { get; }
    public List<VehicleUpgradeRow> Upgrades { get; } = [];

    public string Name => GameData.FindVehicleKind(Kind)?.Name ?? Loc.T("VehicleUnknown", Kind);
    public string Subtitle => OwnerName.Length > 0 ? Loc.T("VehicleOwner", OwnerName) : "";
    /// <summary>Remove the vehicle when saving.</summary>
    public bool Delete { get => delete; set => Set(ref delete, value); }

    public void MaxAll()
    {
        foreach (var u in Upgrades) u.Level = u.Max;
    }
}

/// <summary>One object placed in the world; only kinds known to be safe can be marked for removal.</summary>
public sealed class ObjectRow(PlacedObject o) : Row
{
    bool delete;

    public int Id { get; } = o.Id;
    public int Kind { get; } = o.Kind;
    public string Name => GameData.FindObjectKind(Kind)?.Name ?? Loc.T("ObjectUnknown", Kind);
    public string Position { get; } = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{o.X:0.0}, {o.Y:0.0}, {o.Z:0.0}");
    public bool CanDelete => GameData.FindObjectKind(Kind)?.CanDelete == true;
    public string Note => CanDelete ? (delete ? Loc.T("ObjectWillBeRemoved") : "") : Loc.T("ObjectNotSupported");
    public bool Delete
    {
        get => delete;
        set { if (Set(ref delete, value && CanDelete)) Raise(nameof(Note)); }
    }
}

/// <summary>World filter entry; Kind null means all.</summary>
public sealed record ObjectKindChoice(int? Kind)
{
    public string Name => Kind is not { } k ? Loc.T("All") : GameData.FindObjectKind(k)?.Name ?? Loc.T("ObjectUnknown", k);
    public override string ToString() => Name;
}

public sealed class VehicleUpgradeRow : Row
{
    readonly int index, savedLevel;
    int level;

    public VehicleUpgradeRow(int kind, int index, int saved)
    {
        this.index = index;
        // Unknown upgrades (a later game version with more than 7) can't go higher than the save has them;
        // a saved level above the known maximum is taken as the maximum.
        Max = Math.Max(saved, index < GameData.VehicleUpgrades.Count ? GameData.VehicleUpgradeMax(kind, index) : 0);
        level = savedLevel = saved;
    }

    public int Max { get; }
    public bool Available => Max > 0;
    public string Name => index < GameData.VehicleUpgrades.Count ? GameData.VehicleUpgrades[index].Name : $"#{index + 1}";
    public string Note => Available ? "" : Loc.T("VehicleNoHopper");

    public int Level
    {
        get => level;
        set { if (Set(ref level, Math.Clamp(value, 0, Max))) Raise(nameof(LevelText)); }
    }
    public string LevelText => Available ? Loc.T("VehicleLevel", level, Max) : "–";

    /// <summary>True once the user picked another level; untouched upgrades stay as saved.</summary>
    public bool LevelChanged => level != savedLevel;
}

public sealed class CanisterRow(Canister c) : Row
{
    double amount = c.Amount;

    public string Key { get; } = c.Key;
    public string KindKey { get; } = GameData.CanisterKindKey(c.Key);
    public string Kind => Loc.T(KindKey);
    public double Capacity { get; } = c.Capacity;
    public double Amount
    {
        get => amount;
        set { if (Set(ref amount, Math.Clamp(value, 0, Math.Max(0, Capacity)))) Raise(nameof(Fill)); }
    }
    public string Fill => Capacity > 0 ? (amount / Capacity).ToString("P0", Loc.Instance.Culture) : "–";
}

public sealed class HotbarSlotRow(int index, string tool) : Row
{
    string tool = tool;

    public string Label => Loc.T("HotbarSlot", index + 1);
    public string Tool { get => tool; set => Set(ref tool, value ?? ""); }
}

/// <summary>Storage filter entry; KindKey "" means all.</summary>
public sealed record KindChoice(string KindKey)
{
    public string Name => KindKey.Length == 0 ? Loc.T("All") : Loc.T(KindKey);
    public override string ToString() => Name;
}
