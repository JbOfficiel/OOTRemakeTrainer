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
        new PlannedCheat("epona", "Carottes d'Epona illimitées",
            "Les carottes (accélérations) d'Epona ne s'épuisent plus, sans changer son comportement ni ses animations.",
            "Non disponible : le compteur de carottes n'est pas une donnée de sauvegarde (aucune entrée GameData) ; il vit dans l'acteur d'Epona, " +
            "qui n'a pas pu être analysé (la sauvegarde de test n'a pas Epona). Activable dès qu'il aura été localisé et vérifié en jeu.", "Monde"),
    };

    /// <summary>Default hotkeys: Ctrl+F1.. (modifiers: 1 Alt, 2 Ctrl, 4 Shift).</summary>
    public static readonly Dictionary<string, (uint mods, uint vk)> DefaultKeys = new()
    {
        ["life"] = (2, 0x70), ["magic"] = (2, 0x71), ["rupees"] = (2, 0x72), ["ammo"] = (2, 0x73),
        ["skulltulas"] = (2, 0x74), ["timers"] = (2, 0x75), ["disableall"] = (2, 0x7B),
    };
}
