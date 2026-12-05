namespace MoonSweeperEditor.Core;

public sealed record ToolInfo(string Id, string En, string De, bool Upgradable, bool AlwaysOwned)
{
    public string Name => Loc.Instance.Language == UiLanguage.German ? De : En;
}

/// <summary>A node of the upgrade tree. Category is a Loc key.</summary>
public sealed record NodeInfo(string Id, string Category, string En, string De)
{
    public string Name => Loc.Instance.Language == UiLanguage.German ? De : En;
}

/// <summary>A vehicle type. Vehicles without a hopper (the crew transport) have no hopper, suction or unload upgrades.</summary>
public sealed record VehicleKind(int Id, string En, string De, bool HasHopper)
{
    public string Name => Loc.Instance.Language == UiLanguage.German ? De : En;
}

/// <summary>
/// A type of placed object (the game's "structure kind"). CanDelete: removing it was checked against saves
/// from the game, i.e. everything the game stores for it is known and removed with it.
/// </summary>
public sealed record ObjectKind(int Id, string En, string De, bool CanDelete)
{
    public string Name => Loc.Instance.Language == UiLanguage.German ? De : En;
}

/// <summary>A per-vehicle upgrade. Max is the game's highest level; NeedsHopper: only on vehicles with a hopper.</summary>
public sealed record VehicleUpgradeInfo(string Id, string En, string De, int Max, bool NeedsHopper)
{
    public string Name => Loc.Instance.Language == UiLanguage.German ? De : En;
}

/// <summary>Ids taken from the game's string literals (global-metadata.dat).</summary>
public static class GameData
{
    public const int MaxToolLevel = 3;
    public const int MinToolLevel = 1;
    public const int MaxTreeLevel = 10;

    public static readonly IReadOnlyList<ToolInfo> Tools =
    [
        new("toothbrush", "Toothbrush", "Zahnbürste", true, true),
        new("nailbrush", "Nail brush", "Nagelbürste", true, false),
        new("hand_brush", "Hand brush", "Handfeger", true, false),
        new("household_broom", "Household broom", "Haushaltsbesen", true, false),
        new("wide_broom", "Wide broom", "Breiter Besen", true, false),
        new("extra_wide_broom", "Extra wide broom", "Extra breiter Besen", true, false),
        new("building_tool", "Building tool", "Bauwerkzeug", false, false),
    ];

    public static readonly IReadOnlyList<NodeInfo> Nodes =
    [
        new("clean.width", "CatClean", "Sweep width", "Kehrbreite"),
        new("clean.depth", "CatClean", "Sweep depth", "Kehrtiefe"),
        new("clean.reach", "CatClean", "Reach", "Reichweite"),
        new("clean.surge", "CatClean", "Surge", "Kehrschub"),
        new("clean.compactor", "CatClean", "Compactor", "Verdichter"),
        new("clean.autopack", "CatClean", "Auto-pack", "Auto-Verpacken"),
        new("eco.payout", "CatEco", "Payout", "Auszahlung"),
        new("eco.bounty", "CatEco", "Bounty", "Prämie"),
        new("eco.discount", "CatEco", "Discount", "Rabatt"),
        new("eco.exchange", "CatEco", "Exchange rate", "Wechselkurs"),
        new("gear.belt", "CatGear", "Belt", "Gürtel"),
        new("gear.boots", "CatGear", "Boots", "Stiefel"),
        new("gear.jetpack", "CatGear", "Jetpack", "Jetpack"),
        new("gear.nightvision", "CatGear", "Night vision", "Nachtsicht"),
        new("suit.stride", "CatSuit", "Stride", "Laufschritt"),
        new("suit.jump", "CatSuit", "Jump", "Sprungkraft"),
        new("suit.lamp", "CatSuit", "Helmet lamp", "Helmlampe"),
        new("suit.exo", "CatSuit", "Exoskeleton", "Exoskelett"),
        new("logi.transfer", "CatLogi", "Transfer", "Transfer"),
        new("logi.tether", "CatLogi", "Tether", "Halteseil"),
        new("logi.throw", "CatLogi", "Throw", "Werfen"),
        new("logi.express", "CatLogi", "Express", "Express"),
    ];

    // Vehicle type ids as stored in the save (also in the hopper key "garage/<garage>/<kind>/<owner>").
    // Names are the game's own English and German texts.
    public static readonly IReadOnlyList<VehicleKind> VehicleKinds =
    [
        new(0, "Push sweeper", "Handkehrmaschine", true),
        new(1, "Ride-on sweeper", "Aufsitzkehrmaschine", true),
        new(4, "Crew transport", "Crew-Transporter", false),
        new(20, "Lunar sweeper", "Mondkehrmaschine", true),
        new(21, "Mega vacuum rover", "Mega-Saugrover", true),
    ];

    // Per-vehicle upgrades in the order the save stores their levels (the save has no ids, only this order;
    // the ids here are for the editor only). Max levels checked on fully upgraded vehicles in the game.
    public static readonly IReadOnlyList<VehicleUpgradeInfo> VehicleUpgrades =
    [
        new("vehicle.motor", "Tuned Motors", "Getunte Motoren", 3, false),
        new("vehicle.hopper", "Big Hopper", "Großer Bunker", 3, true),
        new("vehicle.turbo", "Turbo Kit", "Turbo-Kit", 2, false),
        new("vehicle.cruise", "Cruise Control", "Tempomat", 1, false),
        new("vehicle.sweepers", "Suction Control", "Saugregelung", 3, true),
        new("vehicle.unload", "Quick Release", "Schnellentleerung", 2, true),
        new("vehicle.lights", "Floodlights", "Flutlichter", 2, false),
    ];

    public static VehicleKind? FindVehicleKind(int id) => VehicleKinds.FirstOrDefault(k => k.Id == id);

    // Structure kinds as stored in the save (last int32 of each placed object). Values are the game's own
    // constants (JoonasKind = 99, SolarTrackerKind = 95, ...), names its English and German texts.
    // Removable: kinds whose whole state is the object record, canisters "<name>/<id>" and robot_poses.moon.
    // Solar panels, presses, pressure chambers and capsule catchers also have lists behind the block
    // (not handled yet); the garage owns the vehicles.
    public static readonly IReadOnlyList<ObjectKind> ObjectKinds =
    [
        new(10, "Packager", "Verpacker", true),
        new(91, "Robot vacuum Mk I", "Saugroboter Mk I", true),
        new(92, "Robot vacuum Mk II", "Saugroboter Mk II", true),
        new(93, "Solar post", "Solarmast", false),
        new(94, "Solar twin", "Solarzwilling", false),
        new(95, "Solar tracker", "Solartracker", false),
        new(96, "Pressure chamber", "Druckkammer", false),
        new(97, "Stone press", "Steinpresse", false),
        new(98, "Garage", "Garage", false),
        new(99, "J.O.O.N.A.S.", "J.O.O.N.A.S.", true),
        new(100, "Capsule catcher", "Kapselfänger", false),
    ];

    public static ObjectKind? FindObjectKind(int id) => ObjectKinds.FirstOrDefault(k => k.Id == id);

    /// <summary>Highest level of upgrade <paramref name="index"/> on a vehicle of type <paramref name="kind"/>
    /// (0 = the vehicle does not have this upgrade).</summary>
    public static int VehicleUpgradeMax(int kind, int index)
    {
        if (index >= VehicleUpgrades.Count) return 0;
        var up = VehicleUpgrades[index];
        return up.NeedsHopper && FindVehicleKind(kind) is { HasHopper: false } ? 0 : up.Max;
    }

    public static string ToolName(string id) => Tools.FirstOrDefault(t => t.Id == id)?.Name ?? id;

    public static string NodeName(string id) => Nodes.FirstOrDefault(n => n.Id == id)?.Name ?? id;
    public static bool IsGameTool(string id) => Tools.Any(t => t.Id == id);
    public static bool IsGameNode(string id) => Nodes.Any(n => n.Id == id);

    /// <summary>Loc key of the storage type behind a canister key such as "robot/12".</summary>
    public static string CanisterKindKey(string key) => key.Split('/')[0] switch
    {
        "garagesilo" => "KindSilo",
        "garage" => "KindGarage",
        "robotdock" => "KindDock",
        "robot" => "KindRobot",
        "catcher" => "KindCatcher",
        var other => other,
    };
}
