using Trainer.Core.Memory;

namespace Trainer.Core.Longshot;

/// <summary>Drives <see cref="LifeGuard"/>: finds the instruction (cache, else calibration in the background), installs
/// the redirection, keeps its target on Link's current heart value, and removes it.</summary>
public sealed class DamageBlocker
{
    readonly ProcessMemory _m;
    readonly LifeGuard _g;
    readonly Func<ulong?> _cacheGet;
    readonly Action<ulong> _cacheSet;
    Task? _task;
    DateTime _retry = DateTime.MinValue;
    bool _siteKnown;

    public DamageBlocker(ProcessMemory m, Func<ulong?> cacheGet, Action<ulong> cacheSet)
    { _m = m; _g = new LifeGuard(m); _cacheGet = cacheGet; _cacheSet = cacheSet; }

    public bool Installed => _g.Installed;
    public uint Blocked => _g.Blocked;
    public bool Busy => _task is { IsCompleted: false };
    public string LastError { get; private set; } = "";

    /// <summary>Asks for damage blocking on the heart value at <paramref name="lifeHost"/>. Returns true once installed.</summary>
    public bool Want(ulong lifeHost, Action<string> log)
    {
        if (_g.Installed) { _g.SetTarget(lifeHost); return true; }
        if (Busy || DateTime.UtcNow < _retry) return false;
        if (!_siteKnown && _m.MainImage.Base != 0 && _cacheGet() is { } rva && _g.Analyse(_m.MainImage.Base + rva))
        {
            _siteKnown = true;
            log($"Blocage des dégâts : instruction retrouvée depuis le cache de cette version ({_g.Info})");
        }
        if (_siteKnown) { if (!_g.Install(lifeHost, log)) { LastError = "installation refusée"; _retry = DateTime.UtcNow.AddSeconds(30); } return _g.Installed; }

        _task = Task.Run(() =>
        {
            log("Blocage des dégâts : recherche de l'instruction d'écriture des cœurs (point d'arrêt matériel, moins d'une seconde)…");
            ulong rip = LifeGuard.Calibrate(_m, lifeHost, 2000, log);
            if (rip != 0 && _g.Analyse(rip))
            {
                _siteKnown = true;
                if (_m.MainImage.Base != 0) _cacheSet(rip - _m.MainImage.Base);
                log($"Blocage des dégâts : instruction identifiée — {_g.Info}");
            }
            else
            {
                LastError = rip == 0 ? "aucune écriture observée" : "instruction inattendue";
                log($"Blocage des dégâts indisponible ({LastError}) : la vie est corrigée en quelques millisecondes à la place");
                _retry = DateTime.UtcNow.AddSeconds(60);
            }
        });
        return false;
    }

    /// <summary>Stops protecting any value (Link's hearts no longer validated: loading, area change…).</summary>
    public void ClearTarget() { if (_g.Installed) _g.SetTarget(0); }

    public void Release(Action<string>? log) => _g.Remove(log);
}
