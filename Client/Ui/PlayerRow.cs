using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AionDPS.Ui;

/// <summary>
/// One row in the main window's player list. Deliberately a plain mutable view model (not a
/// record) so the DataGrid can update fields in place as new DamageEvents arrive, without
/// rebuilding the whole row -- matches how a live meter actually behaves (numbers tick up),
/// not how a one-shot report would.
/// </summary>
public sealed class PlayerRow : INotifyPropertyChanged
{
    private long _damage;
    private double? _dps;
    private long? _relicAp;
    private int _rank;
    private double _sharePercent;
    private double _shareOfTop;
    private long _damageTaken;
    private bool _showShareBar = true;
    private bool _showDamageTaken = true;
    private long _healDone;
    private bool _showDetail;
    private bool _showRelicAp;
    private string _defenseDisplay = "";
    private string _pvpDisplay = "";

    private string _name = "?";
    private string _className = "?";
    private int _level;
    private string _faction = "";
    private bool _isEnemy;
    private bool _isOpponent;
    private bool _startsOpponents;

    public int ObjectId { get; }

    private bool _isKo;

    /// <summary>The player is down (their hit points read 0): the Monsters theme greys the line and marks it "K.O." (Stacy, 2026-11-21).</summary>
    public bool IsKo
    {
        get => _isKo;
        set
        {
            if (_isKo != value)
            {
                _isKo = value;
                OnPropertyChanged();
            }
        }
    }

    private bool _isSelf;

    /// <summary>The local player's row: a skin dresses it with its own images (Ui/Skin).</summary>
    public bool IsSelf
    {
        get => _isSelf;
        set { if (_isSelf != value) { _isSelf = value; OnPropertyChanged(); } }
    }

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); OnPropertyChanged(nameof(NameDisplay)); }
    }

    private int _deaths;

    /// <summary>Deaths in the fight shown, in the damage-taken mode (0 elsewhere).</summary>
    public int Deaths
    {
        get => _deaths;
        set { _deaths = value; OnPropertyChanged(); OnPropertyChanged(nameof(NameDisplay)); }
    }

    /// <summary>The name, followed by a skull and the count when the player died.</summary>
    public string NameDisplay => Deaths > 0 ? $"{Name}  ☠{(Deaths > 1 ? Deaths.ToString() : "")}" : Name;

    public string ClassName
    {
        get => _className;
        set { _className = value; OnPropertyChanged(); OnPropertyChanged(nameof(ClassBrush)); OnPropertyChanged(nameof(ClassGradient)); }
    }

    /// <summary>Redraws the bar after the class colours changed (settings preview).</summary>
    public void RefreshClassColor()
    {
        OnPropertyChanged(nameof(ClassBrush));
        OnPropertyChanged(nameof(ClassGradient));
    }

    /// <summary>The class's colour (see <see cref="ClassColors"/>) - the row's share bar.</summary>
    public System.Windows.Media.Brush ClassBrush => ClassColors.For(ClassName);

    /// <summary>The overlay's bar: the class's colour with a subtle gradient, a quarter lighter on the
    /// left (the "modern classic" look, 2026-10-15).</summary>
    public System.Windows.Media.Brush ClassGradient
    {
        get
        {
            if (ClassBrush is not System.Windows.Media.SolidColorBrush { Color: var c })
            {
                return ClassBrush;
            }

            byte Lighter(byte channel) => (byte)(channel + (255 - channel) / 4);
            var gradient = new System.Windows.Media.LinearGradientBrush(
                System.Windows.Media.Color.FromArgb(c.A, Lighter(c.R), Lighter(c.G), Lighter(c.B)), c, 0);
            gradient.Freeze();
            return gradient;
        }
    }

    public int Level
    {
        get => _level;
        set { _level = value; OnPropertyChanged(); }
    }

    /// <summary>"Elyos"/"Asmodian", or empty while nothing has placed this player on a side yet.
    /// Derived, never read from the log -- see Combat/FactionResolver.</summary>
    public string Faction
    {
        get => _faction;
        set { _faction = value; OnPropertyChanged(); }
    }

    /// <summary>Drives the row's background. Kept separate from <see cref="Faction"/> because the
    /// two answer different questions: a faction can be known while the side is not (nobody has
    /// registered a character yet), and a side can be known while the faction has no name.</summary>
    public bool IsEnemy
    {
        get => _isEnemy;
        set { _isEnemy = value; OnPropertyChanged(); }
    }

    /// <summary>In the PvP tab: a player of the other side (outside the group), listed under the group's own rows.</summary>
    public bool IsOpponent
    {
        get => _isOpponent;
        set { _isOpponent = value; OnPropertyChanged(); }
    }

    /// <summary>The first opponent row of the PvP tab: a small separator is drawn above it.</summary>
    public bool StartsOpponents
    {
        get => _startsOpponents;
        set { _startsOpponents = value; OnPropertyChanged(); }
    }

    public long Damage
    {
        get => _damage;
        set { _damage = value; OnPropertyChanged(); OnPropertyChanged(nameof(DamageCompact)); }
    }

    /// <summary>The damage in the compact overlay's short form (91.60M, 412.3K).</summary>
    public string DamageCompact => Compact(Damage);

    /// <summary>Null renders as "n/a" in the grid -- see DpsCalculator's remarks on why a single
    /// hit (or otherwise zero elapsed time) must not show a fabricated rate.</summary>
    public double? Dps
    {
        get => _dps;
        set { _dps = value; OnPropertyChanged(); OnPropertyChanged(nameof(DpsDisplay)); OnPropertyChanged(nameof(DpsCompact)); OnPropertyChanged(nameof(BarHeal)); }
    }

    public string DpsCompact => Dps is double d ? Compact((long)Math.Round(d)) : "-";

    /// <summary>Short form for the compact overlay: 1.24B, 91.60M, 412.3K, 2.8K, 950.</summary>
    public static string Compact(long value) => Math.Abs(value) switch
    {
        >= 1_000_000_000 => (value / 1e9).ToString("0.00", System.Globalization.CultureInfo.CurrentCulture) + "B",
        >= 1_000_000 => (value / 1e6).ToString("0.00", System.Globalization.CultureInfo.CurrentCulture) + "M",
        >= 1_000 => (value / 1e3).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + "K",
        _ => value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture),
    };

    public string DpsDisplay => Dps is double d ? d.ToString("F0") : "n/a";

    /// <summary>AP the relics currently in this player's bag will pay out once exchanged (see
    /// Data/RelicApDatabase) -- shown on its own, not folded into the session's real AP total,
    /// because the two are not the same kind of number: this is a projection, not AP already
    /// earned, and it's what decides who still needs relics handed to them before the group
    /// exchanges.</summary>
    public long? RelicAp
    {
        get => _relicAp;
        set { _relicAp = value; OnPropertyChanged(); OnPropertyChanged(nameof(ApDisplay)); OnPropertyChanged(nameof(HasSecondaryInfo)); OnPropertyChanged(nameof(HasDetailInfo)); NotifyBar(); }
    }

    /// <summary>Mirror MeterSettings.ShowRelicAp - see ShowDamageTaken's own remarks.</summary>
    public bool ShowRelicAp
    {
        get => _showRelicAp;
        set { _showRelicAp = value; OnPropertyChanged(); OnPropertyChanged(nameof(ApDisplay)); OnPropertyChanged(nameof(HasSecondaryInfo)); OnPropertyChanged(nameof(HasDetailInfo)); NotifyBar(); }
    }

    /// <summary>Per the user: only the relic share, not the combined total -- this line's whole
    /// purpose is deciding who still needs relics handed to them before the group exchanges them,
    /// and a number that mixes in already-earned AP obscures exactly that. Blank once the relics
    /// are exchanged (RelicAp drops back to 0/null), same as any player who never picked one up,
    /// or whenever the setting is off.</summary>
    public string ApDisplay => ShowRelicAp && RelicAp is long relic && relic > 0
        ? $"Relic AP: {relic:N0}"
        : "";

    /// <summary>1-based position by damage within the rows currently shown, independent of how
    /// the user sorted the grid; 0 (blank) until the first refresh ranks the row.</summary>
    public int Rank
    {
        get => _rank;
        set { _rank = value; OnPropertyChanged(); OnPropertyChanged(nameof(RankDisplay)); }
    }

    public string RankDisplay => Rank > 0 ? Rank.ToString() : "";

    /// <summary>This row's share of the shown rows' combined damage, 0-100 - what the bar under the
    /// Damage/DPS line visualises.</summary>
    public double SharePercent
    {
        get => _sharePercent;
        set { _sharePercent = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShareDisplay)); }
    }

    public string ShareDisplay => SharePercent.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + "%";

    /// <summary>This row's damage against the top row's, 0-100 - the compact overlay's background
    /// bar, so the leader's bar is always full.</summary>
    public double ShareOfTop
    {
        get => _shareOfTop;
        set { _shareOfTop = value; OnPropertyChanged(); }
    }

    /// <summary>Damage this player RECEIVED inside the shown window (from the selected target
    /// only when one is picked) - the tank/aggro question the dealt-damage columns cannot answer.</summary>
    public long DamageTaken
    {
        get => _damageTaken;
        set { _damageTaken = value; OnPropertyChanged(); OnPropertyChanged(nameof(TakenDisplay)); OnPropertyChanged(nameof(HasSecondaryInfo)); OnPropertyChanged(nameof(HasDetailInfo)); NotifyBar(); }
    }

    public string TakenDisplay => (ShowDamageTaken || ShowDetail) && DamageTaken > 0 ? (ShowDetail ? $"🛡 {Compact(DamageTaken)}" : $"↓ {DamageTaken:N0}") : "";

    /// <summary>Healing done inside the shown window - the detailed rows' "✚" figure (0 in the Heal and Taken windows).</summary>
    public long HealDone
    {
        get => _healDone;
        set { _healDone = value; OnPropertyChanged(); OnPropertyChanged(nameof(HealDisplay)); OnPropertyChanged(nameof(HasSecondaryInfo)); OnPropertyChanged(nameof(HasDetailInfo)); NotifyBar(); }
    }

    /// <summary>Detailed rows: under the name, "✚ healing" and "🛡 damage received" (the Heal and Taken windows are the same data, written in the bar).</summary>
    public bool ShowDetail
    {
        get => _showDetail;
        set { _showDetail = value; OnPropertyChanged(); OnPropertyChanged(nameof(HealDisplay)); OnPropertyChanged(nameof(TakenDisplay)); OnPropertyChanged(nameof(HasSecondaryInfo)); OnPropertyChanged(nameof(HasDetailInfo)); NotifyBar(); }
    }

    private int _debuffCount;

    /// <summary>Debuffs from monsters running on this player (healers' cleanse mark, 0 = no mark): see Aion2PartyDebuffs.</summary>
    public int DebuffCount
    {
        get => _debuffCount;
        set
        {
            if (_debuffCount == value)
            {
                return;
            }

            _debuffCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDebuff));
            OnPropertyChanged(nameof(DebuffTip));
        }
    }

    public bool HasDebuff => _debuffCount > 0;

    public string DebuffTip => _debuffCount > 1 ? $"{_debuffCount} debuffs" : "Debuff";

    public string HealDisplay => ShowDetail && HealDone > 0 ? $"✚ {Compact(HealDone)}" : "";

    /// <summary>The compact overlay's detail figures, written IN the bar (Stacy, 2026-12-06): what is ticked among healing, damage received and deaths.</summary>
    public bool HasDetailInfo => BarHeal.Length > 0 || BarTaken.Length > 0 || BarDeaths.Length > 0;

    /// <summary>What the detailed rows show, ticked in the settings: 1 healing, 2 damage received, 4 deaths.</summary>
    public int DetailParts
    {
        get => _detailParts;
        set
        {
            if (_detailParts == value)
            {
                return;
            }

            _detailParts = value;
            NotifyBar();
        }
    }

    private int _detailParts = DetailHeal | DetailDeaths;
    private int _detailDeaths;

    public const int DetailHeal = 1, DetailTaken = 2, DetailDeaths = 4;

    /// <summary>Deaths of the player in the fight shown, for the detailed rows (every mode; <see cref="Deaths"/> is the damage-taken mode's own).</summary>
    public int DetailDeathCount
    {
        get => _detailDeaths;
        set
        {
            if (_detailDeaths == value)
            {
                return;
            }

            _detailDeaths = value;
            NotifyBar();
        }
    }

    // Healing per second over the same span as the DPS (Stacy, 2026-12-09: "le heal par seconde et pas le heal total"); the total when no rate is known.
    public string BarHeal => ShowDetail && (_detailParts & DetailHeal) != 0 && HealDone > 0
        ? (Dps is double d && d > 0 && Damage > 0 ? $"✚ {Compact((long)Math.Round(HealDone * d / Damage))}/s" : $"✚ {Compact(HealDone)}")
        : "";
    public string BarTaken => ShowDetail && (_detailParts & DetailTaken) != 0 && DamageTaken > 0 ? $"🛡 {Compact(DamageTaken)}" : "";
    public string BarDeaths => ShowDetail && (_detailParts & DetailDeaths) != 0 && _detailDeaths > 0 ? $"☠ {_detailDeaths}" : "";

    private void NotifyBar()
    {
        OnPropertyChanged(nameof(BarHeal));
        OnPropertyChanged(nameof(BarTaken));
        OnPropertyChanged(nameof(BarDeaths));
        OnPropertyChanged(nameof(HasDetailInfo));
    }

    /// <summary>Whether the second info line (AP/Taken/Defense/Pvp) has anything to show at all -
    /// per the user, that line should default to invisible (and its Auto row collapse to zero
    /// height with it) rather than sit there empty, since AP/Taken/Defense are all opt-in settings
    /// now and most rows will have none of them on.</summary>
    public bool HasSecondaryInfo =>
        ApDisplay.Length > 0 || HealDisplay.Length > 0 || TakenDisplay.Length > 0 || DefenseDisplay.Length > 0 || PvpDisplay.Length > 0;

    /// <summary>Mirror MeterSettings.ShowShareBars/ShowDamageTaken - set on every refresh so a
    /// changed setting reaches rows that already exist.</summary>
    public bool ShowShareBar
    {
        get => _showShareBar;
        set { _showShareBar = value; OnPropertyChanged(); }
    }

    public bool ShowDamageTaken
    {
        get => _showDamageTaken;
        set { _showDamageTaken = value; OnPropertyChanged(); OnPropertyChanged(nameof(TakenDisplay)); OnPropertyChanged(nameof(HasSecondaryInfo)); OnPropertyChanged(nameof(HasDetailInfo)); NotifyBar(); }
    }

    /// <summary>Avoided-attack tally ("D 3 · P 12 · B 8 (41%)", see Combat/DefenseStats) - blank
    /// when nothing was aimed at this player in the shown window, or when the setting is off.</summary>
    public string DefenseDisplay
    {
        get => _defenseDisplay;
        set { _defenseDisplay = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSecondaryInfo)); OnPropertyChanged(nameof(HasDetailInfo)); NotifyBar(); }
    }

    /// <summary>Kills/deaths/biggest hit against players (see Combat/PvpStats) - only filled in
    /// PVP mode, blank otherwise.</summary>
    public string PvpDisplay
    {
        get => _pvpDisplay;
        set { _pvpDisplay = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSecondaryInfo)); OnPropertyChanged(nameof(HasDetailInfo)); NotifyBar(); }
    }

    public PlayerRow(int objectId)
    {
        ObjectId = objectId;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
