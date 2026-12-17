using Trainer.Core.Memory;

namespace Trainer.Core.Longshot;

/// <summary>Drives <see cref="LifeGuard"/>: finds the instruction (cache, else calibration in the background), installs
/// the redirection, keeps its target on Link's current heart value, and removes it. When a heart loss gets through all the
/// same, the instruction is looked for again and the redirection moved.</summary>
public sealed class DamageBlocker
{
    const int ListenMs = 1200, MaxConfirmations = 3;

    readonly ProcessMemory _m;
    LifeGuard _g;
    readonly Func<ulong?> _cacheGet;
    readonly Action<ulong> _cacheSet;
    Task<(ulong rip, int writes)>? _task;
    DateTime _retry = DateTime.MinValue, _nextCheck = DateTime.MinValue;
    bool _siteKnown, _missed;
    int _confirmed;

    public DamageBlocker(ProcessMemory m, Func<ulong?> cacheGet, Action<ulong> cacheSet)
    { _m = m; _g = new LifeGuard(m); _cacheGet = cacheGet; _cacheSet = cacheSet; }

    public bool Installed => _g.Installed;
    public uint Blocked => _g.Blocked;
    public bool Busy => _task is { IsCompleted: false };
    public string LastError { get; private set; } = "";

    /// <summary>Asks for damage blocking on the heart value at <paramref name="lifeHost"/>. Returns true once installed.</summary>
    public bool Want(ulong lifeHost, Action<string> log)
    {
        if (_task is { IsCompleted: true } done) { _task = null; Conclude(done, log); }
        if (_g.Installed)
        {
            _g.SetTarget(lifeHost);
            if (_missed && !Busy && _confirmed < MaxConfirmations && DateTime.UtcNow >= _nextCheck)
            {
                _missed = false;
                log("Blocage des dégâts : un coup est passé, l'instruction est recherchée à nouveau…");
                Listen(lifeHost, log);
            }
            return true;
        }
        if (Busy || DateTime.UtcNow < _retry) return false;
        if (!_siteKnown && _m.MainImage.Base != 0 && _cacheGet() is { } rva && _g.Analyse(_m.MainImage.Base + rva))
        {
            _siteKnown = true;
            log($"Blocage des dégâts : instruction retrouvée depuis le cache de cette version ({_g.Info})");
        }
        if (_siteKnown) { if (!_g.Install(lifeHost, log)) { LastError = "installation refusée"; _retry = DateTime.UtcNow.AddSeconds(30); } return _g.Installed; }

        log("Blocage des dégâts : recherche de l'instruction d'écriture des cœurs (point d'arrêt matériel, environ une seconde)…");
        Listen(lifeHost, log);
        return false;
    }

    /// <summary>Link lost hearts although the redirection was in place on them.</summary>
    public void Missed() { if (_g.Installed) _missed = true; }

    void Listen(ulong lifeHost, Action<string> log) => _task = Task.Run(() => LifeGuard.Calibrate(_m, lifeHost, ListenMs, log));

    /// <summary>Uses the result of a listening. Runs on the cheat thread, like everything that installs or removes.</summary>
    void Conclude(Task<(ulong rip, int writes)> t, Action<string> log)
    {
        var (rip, writes) = t.IsCompletedSuccessfully ? t.Result : (0UL, 0);
        rip = _g.Original(rip);
        bool enough = writes >= LifeGuard.MinWrites;
        if (_g.Installed)
        {
            if (!enough) { _missed = true; _nextCheck = DateTime.UtcNow.AddSeconds(15); return; }
            if (rip == _g.Site + (ulong)_g.SiteLength)
            {
                _confirmed++; _nextCheck = DateTime.UtcNow.AddSeconds(60);
                log("Blocage des dégâts : l'instruction en place est bien la bonne, rien n'est changé");
                return;
            }
            var better = new LifeGuard(_m);
            if (!better.Analyse(rip)) { _confirmed++; _nextCheck = DateTime.UtcNow.AddSeconds(60); log("Blocage des dégâts : instruction inattendue, rien n'est changé"); return; }
            _g.Remove(log);
            if (_g.Installed) { _nextCheck = DateTime.UtcNow.AddSeconds(15); _missed = true; return; }
            _g = better;
        }
        else if (!enough || !_g.Analyse(rip))
        {
            LastError = writes == 0 ? "aucune écriture observée" : !enough ? "jeu en pause ou en chargement" : "instruction inattendue";
            log($"Blocage des dégâts pas encore possible ({LastError}) : la vie est corrigée en quelques millisecondes en attendant");
            _retry = DateTime.UtcNow.AddSeconds(enough ? 60 : 15);
            return;
        }
        _siteKnown = true;
        if (_m.MainImage.Base != 0) _cacheSet(rip - _m.MainImage.Base);
        log($"Blocage des dégâts : instruction identifiée — {_g.Info} ({writes} écritures)");
    }

    /// <summary>Stops protecting any value (Link's hearts no longer validated: loading, area change…).</summary>
    public void ClearTarget() { if (_g.Installed) _g.SetTarget(0); }

    public void Release(Action<string>? log) => _g.Remove(log);
}
