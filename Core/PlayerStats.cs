using UnityEngine;

/// <summary>
/// PlayerStats — Gère PV, XP et niveau du joueur.
/// Reçoit les événements de dégâts/XP via EventBus.
/// Publie les événements de level up, mort, soin.
/// </summary>
public class PlayerStats : MonoBehaviour
{
    public static PlayerStats Instance { get; private set; }

    // ─── Inspector ────────────────────────────────────────────────────────────
    [Header("═══ Stats de Base ═══")]
    [Tooltip("PV maximaux de départ, en CŒURS entiers (stocké en demi-cœurs : ×2)")]
    [SerializeField] private int _maxHP = 5;

    [Tooltip("PV actuels au démarrage, en CŒURS (0 = max)")]
    [SerializeField] private int _startHP = 0;

    [Header("═══ XP & Niveaux ═══")]
    [Tooltip("Courbe XP : XP requis = base × level^exponent")]
    [SerializeField] private int _xpBase = 30;

    [SerializeField] private float _xpExponent = 1.4f;

    [Tooltip("Niveau maximum atteignable")]
    [SerializeField] private int _maxLevel = 10;

    [Header("═══ État Courant (Lecture seule) ═══")]
    // Vérité HP = DEMI-CŒURS (1 cœur = 2 demis). Tout l interne compte en demis ;
    // on ne reconvertit en cœurs qu a l affichage (barre + texte).
    [SerializeField, ReadOnly] private int _currentHalves;
    [SerializeField, ReadOnly] private int _currentMaxHalves;
    [SerializeField, ReadOnly] private int _currentXP;
    [SerializeField, ReadOnly] private int _currentLevel;
    [SerializeField, ReadOnly] private int _xpToNextLevel;
    [SerializeField, ReadOnly] private int _totalDamageTakenHalves;
    [SerializeField, ReadOnly] private int _flagsAvailable;
    [SerializeField, ReadOnly] private int _bonusFlags;

    // ─── Propriétés ───────────────────────────────────────────────────────────
    // Vérité en demi-cœurs
    public int CurrentHalves => _currentHalves;
    public int MaxHalves => _currentMaxHalves;
    // Cœurs entiers (le max est toujours entier ; CurrentHP = cœurs PLEINS, arrondi bas)
    public int MaxHP => _currentMaxHalves / 2;
    public int CurrentHP => _currentHalves / 2;
    public bool HasHalfHeart => (_currentHalves % 2) == 1;      // un demi-cœur en cours ?
    public float CurrentHearts => _currentHalves / 2f;          // ex. 3.5 — pour l affichage
    public int CurrentXP => _currentXP;
    public int CurrentLevel => _currentLevel;
    public int XPToNextLevel => _xpToNextLevel;
    public int FlagsAvailable => _flagsAvailable;
    public bool IsAlive => _currentHalves > 0;
    public float HPPercent => _currentMaxHalves > 0 ? (float)_currentHalves / _currentMaxHalves : 0f;
    public float XPPercent => _xpToNextLevel > 0 ? (float)_currentXP / _xpToNextLevel : 1f;

    // ─── Lifecycle ────────────────────────────────────────────────────────────
    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
        EventBus.Subscribe<OnPlayerDamaged>(OnDamaged);
        EventBus.Subscribe<OnPlayerHealed>(OnHealed);
        EventBus.Subscribe<OnXPGained>(OnXPGained);
        EventBus.Subscribe<OnItemCollected>(OnItemCollected);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
        EventBus.Unsubscribe<OnPlayerDamaged>(OnDamaged);
        EventBus.Unsubscribe<OnPlayerHealed>(OnHealed);
        EventBus.Unsubscribe<OnXPGained>(OnXPGained);
        EventBus.Unsubscribe<OnItemCollected>(OnItemCollected);
    }

    // ─── Initialisation ───────────────────────────────────────────────────────
    private void OnRunStarted(OnRunStarted evt) => ResetStats();

    public void ResetStats()
    {
        _currentMaxHalves = _maxHP * 2;
        int startHearts = _startHP > 0 ? Mathf.Min(_startHP, _maxHP) : _maxHP;
        _currentHalves = startHearts * 2;
        _currentXP = 0;
        _currentLevel = 1;
        _totalDamageTakenHalves = 0;

        // Mode Debug — appliquer XP exponent dev
        var gmc = GameModeConfig.Instance;
        if (gmc != null && gmc.IsDebug)
            _xpExponent = gmc.DebugXpExponent;
        _flagsAvailable = 3; // Flags de base
        _bonusFlags = 0;

        ComputeXPToNextLevel();
        EventBus.Publish(new OnHUDRefreshRequest());

    }

    // ─── Dégâts ───────────────────────────────────────────────────────────────
    private void OnDamaged(OnPlayerDamaged evt)
    {
        if (!IsAlive) return;
        // Ignore les events deja traites (HP reel fourni = nos HP actuels)
        if (evt.CurrentHP > 0 && evt.MaxHP > 0) return;

        // Degats en DEMI-COEURS : priorite au champ demi, sinon on retombe sur Damage (coeurs) x2.
        int dmgHalves = evt.DamageHalfHearts > 0 ? evt.DamageHalfHearts : evt.Damage * 2;

        _currentHalves = Mathf.Max(0, _currentHalves - dmgHalves);
        _totalDamageTakenHalves += dmgHalves;

        if (dmgHalves > 0)
        {
            EventBus.Publish(new OnNotification
            {
                Message = "-" + FormatHearts(dmgHalves) + " PV",
                Type = NotificationType.Damage
            });
        }

        // Mort des que la jauge atteint 0 demi (dernier demi-coeur + n importe quel coup → mort).
        if (_currentHalves <= 0) TriggerDeath();
        else EventBus.Publish(new OnHUDRefreshRequest());
    }

    /// <summary>Formate un nombre de demi-coeurs en coeurs lisibles : 1→"0.5", 2→"1", 3→"1.5".
    /// Culture invariante (point decimal) pour rester stable quelle que soit la langue.</summary>
    private static string FormatHearts(int halves)
    {
        return (halves / 2f).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    // ─── Soins ────────────────────────────────────────────────────────────────
    private void OnHealed(OnPlayerHealed evt)
    {
        if (!IsAlive) return;

        // evt.Amount est en COEURS → converti en demis. (Guard : si l event porte deja le HP
        // reel, c est notre propre re-broadcast d affichage, on ne re-soigne pas.)
        if (evt.CurrentHP > 0 && evt.MaxHP > 0) return;

        int oldHalves = _currentHalves;
        _currentHalves = Mathf.Min(_currentMaxHalves, _currentHalves + evt.Amount * 2);
        int actualHalves = _currentHalves - oldHalves;

        if (actualHalves > 0)
        {
            EventBus.Publish(new OnPlayerHealed
            {
                Amount = actualHalves / 2,
                CurrentHP = _currentHalves,   // >0 → marque l event comme deja traite
                MaxHP = _currentMaxHalves
            });
            EventBus.Publish(new OnNotification
            {
                Message = "+" + FormatHearts(actualHalves) + " PV",
                Type = NotificationType.Item
            });
            EventBus.Publish(new OnHUDRefreshRequest());
        }
    }

    public void Heal(int amountHearts)
    {
        if (amountHearts <= 0) return;
        int oldHalves = _currentHalves;
        _currentHalves = Mathf.Min(_currentMaxHalves, _currentHalves + amountHearts * 2);
        int actualHalves = _currentHalves - oldHalves;
        if (actualHalves <= 0) return;

        EventBus.Publish(new OnPlayerHealed
        {
            Amount = actualHalves / 2,
            CurrentHP = _currentHalves,       // >0 → deja traite (pas de double soin via OnHealed)
            MaxHP = _currentMaxHalves
        });
        EventBus.Publish(new OnHUDRefreshRequest());
    }

    public void AddBonusFlags(int amount)
    {
        _bonusFlags += amount;
        _flagsAvailable += amount;
        EventBus.Publish(new OnHUDRefreshRequest());
    }

    public void IncreaseMaxHP(int amountHearts)
    {
        _currentMaxHalves += amountHearts * 2;
        _currentHalves += amountHearts * 2; // Soin en prime pour la fontaine (coeurs entiers)
        EventBus.Publish(new OnHUDRefreshRequest());
    }

    // XP & Level Up
    private void OnXPGained(OnXPGained evt)
    {
        if (_currentLevel >= _maxLevel) return;

        _currentXP += evt.Amount;

        // NOTE : on ne republie PAS OnXPGained ici pour eviter la boucle infinie
        // Le HUD se met a jour via OnHUDRefreshRequest en fin de methode

        // Verifier level up — grouper les niveaux pour éviter cascade ExtendGrid
        int levelBefore = _currentLevel;
        while (_currentXP >= _xpToNextLevel && _currentLevel < _maxLevel)
        {
            _currentXP -= _xpToNextLevel;
            _currentLevel++;
            ComputeXPToNextLevel();
        }

        // Publier UN seul OnLevelUp au niveau final (pas un par niveau)
        if (_currentLevel > levelBefore)
        {
            EventBus.Publish(new OnLevelUp { OldLevel = levelBefore, NewLevel = _currentLevel });
            EventBus.Publish(new OnNotification
            {
                Message = _currentLevel > levelBefore + 1
                    ? $"NIVEAU {_currentLevel} ! (+{_currentLevel - levelBefore})"
                    : $"NIVEAU {_currentLevel} !",
                Type = NotificationType.LevelUp
            });
        }

        EventBus.Publish(new OnHUDRefreshRequest());
    }

    private void ComputeXPToNextLevel()
    {
        _xpToNextLevel = Mathf.RoundToInt(_xpBase * Mathf.Pow(_currentLevel, _xpExponent));
    }

    // ─── Collecte d'objets ────────────────────────────────────────────────────
    private void OnItemCollected(OnItemCollected evt)
    {
        switch (evt.ItemId)
        {
            case nameof(CellContent.Treasure_Campfire):
                Heal(1);
                break;

            case nameof(CellContent.Treasure_Flower):
                _bonusFlags++;
                _flagsAvailable++;
                EventBus.Publish(new OnNotification { Message = "+1 Drapeau !", Type = NotificationType.Item });
                EventBus.Publish(new OnHUDRefreshRequest());
                break;

            case nameof(CellContent.Treasure_Fountain):
                IncreaseMaxHP(1);
                EventBus.Publish(new OnNotification { Message = "PV Max +1 !", Type = NotificationType.Item });
                break;

            case nameof(CellContent.Treasure_Scroll):
                // GridManager gèrera la révélation 3×3
                EventBus.Publish(new OnNotification { Message = "Parchemin ! Zone révélée.", Type = NotificationType.Item });
                break;

            case nameof(CellContent.Treasure_Chest):
                // Loot aléatoire : sera géré par TreasureManager (Phase 5)
                EventBus.Publish(new OnNotification { Message = "Coffre découvert !", Type = NotificationType.Item });
                break;
        }
    }

    // ─── Mort ─────────────────────────────────────────────────────────────────
    private void TriggerDeath()
    {
        EventBus.Publish(new OnPlayerDied());
        GameManager.Instance?.TriggerGameOver();
    }

    // ─── Debug ────────────────────────────────────────────────────────────────
    [ContextMenu("Test: Infliger 1 cœur")]
    private void DebugDamage()
        => EventBus.Publish(new OnPlayerDamaged { Damage = 1, CurrentHP = 0, MaxHP = 0 });

    [ContextMenu("Test: Infliger 1 demi-cœur")]
    private void DebugDamageHalf()
        => EventBus.Publish(new OnPlayerDamaged { DamageHalfHearts = 1, CurrentHP = 0, MaxHP = 0 });

    [ContextMenu("Test: Soigner 1 cœur")]
    private void DebugHeal() => Heal(1);

    [ContextMenu("Test: +20 XP")]
    private void DebugXP()
        => EventBus.Publish(new OnXPGained { Amount = 20, TotalXP = _currentXP + 20 });
}