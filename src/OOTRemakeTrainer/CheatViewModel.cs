using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Trainer.Core.Cheats;

namespace OOTRemakeTrainer;

public sealed class CheatViewModel : INotifyPropertyChanged
{
    readonly Cheat _cheat;
    readonly Action _onChanged;

    public string Id => _cheat.Id;
    public string Kind => _cheat.Kind;
    public string Tab => _cheat.Category;
    public string Name => _cheat.Name;
    public string Description => _cheat.Description;
    public bool IsPlanned => _cheat.IsPlanned;
    public bool CanToggle => !_cheat.IsPlanned;
    public string CategoryHeader { get; }
    public Visibility HeaderVisibility { get; set; } = Visibility.Collapsed;

    public CheatViewModel(Cheat cheat, Action onChanged)
    {
        _cheat = cheat; _onChanged = onChanged;
        CategoryHeader = cheat.Category.ToUpperInvariant();
        if (cheat.IsPlanned) { _stateLabel = "EN DÉVELOPPEMENT"; _statusBrush = Dim; _rowOpacity = 0.62; }
    }

    public bool Enabled
    {
        get => _cheat.Enabled;
        set { if (_cheat.IsPlanned) value = false; if (_cheat.Enabled == value) { OnPropertyChanged(); return; } _cheat.Enabled = value; OnPropertyChanged(); _onChanged(); }
    }

    public bool HasSlider => _cheat.HasSlider;
    public Visibility SliderVisibility => _cheat.HasSlider ? Visibility.Visible : Visibility.Collapsed;
    public double SliderMin => _cheat.SliderMin;
    public double SliderMax => _cheat.SliderMax;
    public double SliderStep => _cheat.SliderMax - _cheat.SliderMin > 10 ? 1 : 0.05;
    public string SliderLabel => _cheat.SliderLabel;
    public double SliderValue
    {
        get => _cheat.SliderValue;
        set { value = Math.Round(value / SliderStep) * SliderStep; if (Math.Abs(_cheat.SliderValue - value) < 1e-9) return; _cheat.SliderValue = value; OnPropertyChanged(); OnPropertyChanged(nameof(SliderText)); _onChanged(); }
    }
    public string SliderText => SliderStep >= 1 ? $"×{_cheat.SliderValue:0}" : $"×{_cheat.SliderValue:0.00}";

    string _hotkey = "—";
    public string Hotkey { get => _hotkey; set { _hotkey = value; OnPropertyChanged(); } }

    string _mechanism = "";
    public string Mechanism { get => _mechanism; private set { if (_mechanism != value) { _mechanism = value; OnPropertyChanged(); } } }
    string _status = "";
    public string Status { get => _status; private set { if (_status != value) { _status = value; OnPropertyChanged(); } } }
    Brush _statusBrush = Dim;
    public Brush StatusBrush { get => _statusBrush; private set { if (_statusBrush != value) { _statusBrush = value; OnPropertyChanged(); } } }
    string _stateLabel = "INACTIF";
    public string StateLabel { get => _stateLabel; private set { if (_stateLabel != value) { _stateLabel = value; OnPropertyChanged(); } } }
    public string BadgeLabel => _cheat.Proof switch { Proof.Verified => "VÉRIFIÉ EN JEU", Proof.Unverified => "NON VÉRIFIÉ EN JEU", _ => "AUCUN EFFET EN JEU" };
    public Brush BadgeBrush => _cheat.Proof switch { Proof.Verified => Ok, Proof.Unverified => Warn, _ => Dim };
    public string ProofText => _cheat.ProofText;
    string _compat = "";
    public string Compatibility { get => _compat; private set { if (_compat != value) { _compat = value; OnPropertyChanged(); } } }
    Brush _compatBrush = Dim;
    public Brush CompatBrush { get => _compatBrush; private set { if (_compatBrush != value) { _compatBrush = value; OnPropertyChanged(); } } }
    Visibility _rowVisibility = Visibility.Visible;
    public Visibility RowVisibility { get => _rowVisibility; set { if (_rowVisibility != value) { _rowVisibility = value; OnPropertyChanged(); } } }
    double _rowOpacity = 1;
    public double RowOpacity { get => _rowOpacity; private set { if (_rowOpacity != value) { _rowOpacity = value; OnPropertyChanged(); } } }

    static readonly Brush Ok = Frozen(0x3F, 0xCF, 0x7A), Warn = Frozen(0xCD, 0xBB, 0x93), Err = Frozen(0xE5, 0x33, 0x3C), Dim = Frozen(0x6A, 0x60, 0x56), Info = Frozen(0x9C, 0xB4, 0xD8);
    static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    public void Refresh(bool attached)
    {
        OnPropertyChanged(nameof(Enabled));
        Mechanism = _cheat.Mechanism;
        (Compatibility, CompatBrush) = !attached || _cheat.Compatible == null ? ("Compatibilité : jeu non connecté", Dim)
            : _cheat.Compatible == true ? ("Compatible avec la version en cours — " + _cheat.Compatibility, Ok)
            : ("Incompatible avec la version en cours — " + _cheat.Compatibility + " (cheat désactivé sans écriture)", Err);
        if (_cheat.IsPlanned) { StateLabel = "EN DÉVELOPPEMENT"; StatusBrush = Dim; Status = "Pas encore disponible : ce cheat ne peut pas être activé tant que son mécanisme n'est pas implémenté."; return; }
        if (!_cheat.Enabled) { StateLabel = "INACTIF"; StatusBrush = Dim; Status = ""; return; }
        if (!attached) { StateLabel = "EN ATTENTE"; StatusBrush = Warn; Status = "Jeu non connecté"; return; }
        (StateLabel, StatusBrush) = _cheat.State switch
        {
            CheatState.Active => ("ACTIF", Ok),
            CheatState.Waiting => ("EN ATTENTE", Warn),
            CheatState.Unsupported => ("INDISPONIBLE", Dim),
            CheatState.Error => ("ERREUR", Err),
            _ => ("EN ATTENTE", Info),
        };
        Status = _cheat.Status;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnPropertyChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
