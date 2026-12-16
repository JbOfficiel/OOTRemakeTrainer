namespace Trainer.Core.Cheats;

public static class CheatCatalog
{
    public static readonly string[] Categories = { "Joueur", "Inventaire", "Progression", "Monde" };

    public static List<Cheat> Create() => new()
    {
        new LifeCheat(),
        new MagicCheat(),
        new RupeeCheat(),
        new AmmoCheat(),
        new SkulltulaCheat(),
        new TimerCheat(),
        new EponaCheat(),
        new InvisibilityCheat(),
        new SmallKeyCheat(),
        new DungeonMapCheat(),
    };

    /// <summary>Default hotkeys: Ctrl+F1.. (modifiers: 1 Alt, 2 Ctrl, 4 Shift).</summary>
    public static readonly Dictionary<string, (uint mods, uint vk)> DefaultKeys = new()
    {
        ["life"] = (2, 0x70), ["magic"] = (2, 0x71), ["rupees"] = (2, 0x72), ["ammo"] = (2, 0x73),
        ["skulltulas"] = (2, 0x74), ["timers"] = (2, 0x75), ["epona"] = (2, 0x76), ["invisible"] = (2, 0x77), ["keys"] = (2, 0x78), ["dungeonmap"] = (2, 0x79), ["disableall"] = (2, 0x7B),
    };
}
