using UnityEngine;
using UnityEngine.EventSystems;
using TMPro;

/// <summary>
/// CellViewBase — socle universel de toutes les cases.
/// Gère : état hidden/revealed/flagged, chiffres adjacents, flag, clic.
/// Indépendant du biome — chaque biome hérite de cette classe.
/// </summary>
public class CellViewBase : MonoBehaviour, IPointerClickHandler, ICellView
{
    // =========================================================================
    // Inspector — Base (commun à tous les biomes)
    // =========================================================================

    [Header("=== Renderers ===")]
    [SerializeField] protected SpriteRenderer _bgRenderer;
    [SerializeField] protected SpriteRenderer _iconRenderer;
    [SerializeField] protected SpriteRenderer _numberRenderer;

    [Header("=== Sprites Base ===")]
    [SerializeField] protected Sprite _flagSprite;

    // Sprites sol — définis et assignés par chaque biome dans Initialize()
    protected Sprite _groundRevealedSprite;
    protected Sprite _hiddenGroundSprite;

    [Header("=== Chiffres ===")]
    [SerializeField] private Sprite _number1Sprite;
    [SerializeField] private Sprite _number2Sprite;
    [SerializeField] private Sprite _number3Sprite;
    [SerializeField] private Sprite _number4Sprite;
    [SerializeField] private Sprite _number5Sprite;
    [SerializeField] private Sprite _number6Sprite;
    [SerializeField] private Sprite _number7Sprite;
    [SerializeField] private Sprite _number8Sprite;

    [Header("=== Animation ===")]
    [SerializeField] private float _revealAnimDuration = 0.12f;
    [SerializeField] private bool _showDebugOnHover = false;

    // =========================================================================
    // État interne
    // =========================================================================

    protected Cell _cell;
    private bool _isInitialized;

    public int X => _cell?.X ?? 0;
    public int Y => _cell?.Y ?? 0;

    /// <summary>
    /// En arène (mode stage), le clic est géré par HeroController (le héros
    /// s approche puis révèle). StageVisuals met ce drapeau à true pour que la vue
    /// ne déclenche pas EN PLUS une révélation directe sur GridManager (présent en
    /// TestArena), ce qui ferait un double chemin sur la mauvaise grille.
    /// Défaut false : comportement de l aventure inchangé.
    /// </summary>
    public bool SuppressDirectClick { get; set; } = false;

    // =========================================================================
    // Init
    // =========================================================================

    // ─── Archer auto-reveal ───────────────────────────────────────────────────

    private void OnEnable()
    {
    }

    private void OnDisable()
    {
    }



    // ─── Initialisation ───────────────────────────────────────────────────────

    public virtual void Initialize(Cell cell)
    {
        _cell = cell;
        _isInitialized = true;
        Refresh();
    }

    public void Refresh()
    {
        if (_cell != null && _cell.IsMountainReserved)
        {
            SetBg(null); // pas de ground
            HideNumber();
            return;
        }
        if (!_isInitialized || _cell == null) return;
        switch (_cell.State)
        {
            case CellState.Hidden: ShowHidden(); break;
            case CellState.Flagged: ShowFlagged(); break;
            case CellState.Revealed: ShowRevealed(); break;
        }
    }

    // =========================================================================
    // États
    // =========================================================================

    protected virtual void ShowHidden()
    {
        SetBg(_hiddenGroundSprite);
        HideIcon();
        HideNumber();
    }

    protected virtual void ShowFlagged()
    {
        SetBg(_hiddenGroundSprite);
        HideNumber();
        SetIcon(_flagSprite);
    }

    protected virtual void ShowRevealed()
    {
        SetBg(_groundRevealedSprite);

        if (_cell.Content == CellContent.Empty || _cell.Content == CellContent.Number)
        {
            HideIcon();
            ShowNumber(_cell.AdjacentDangerCount);
        }
        else
        {
            HideNumber();
            ShowContentIcon();
        }
    }

    // =========================================================================
    // Chiffres adjacents
    // =========================================================================

    protected void ShowNumber(int count)
    {
        if (count <= 0) { HideNumber(); return; }
        var numSprite = GetNumberSprite(count);
        if (numSprite != null && _numberRenderer != null)
        {
            _numberRenderer.sprite = numSprite;
            _numberRenderer.enabled = true;
        }
        else HideNumber();
    }

    // =========================================================================
    // Icône contenu (override dans les sous-classes pour ennemis/trésors)
    // =========================================================================

    protected virtual void ShowContentIcon()
    {
        HideIcon();
    }

    // =========================================================================
    // Clic
    // =========================================================================

    public void OnPointerClick(PointerEventData eventData)
    {
        // 6k1c : vues de foret et de plage (elles heritent d ici) — c est par la
        // que passait la revelation apres la mort.
        if (HeroState.HeroIsDead) return;   // 6k1c : un mort ne reagit a rien

        if (_cell == null) return;

        // Grille ACTIVE, et non plus GridManager en dur (chantier ②, phase 2b).
        // Ces vues de biome (forêt / plage / montagne) sont réutilisées par l arène,
        // qui instancie les mêmes prefabs de case : il faut donc révéler et marquer
        // sur la grille où l on joue, et pas sur celle de l aventure.
        var gm = ActiveGrid.Current;
        if (gm == null) return;

        if (eventData.button == PointerEventData.InputButton.Left)
        {
            // En arène, c est HeroController qui gère le clic GAUCHE.
            //
            // Phase 2b : ce garde couvrait tout OnPointerClick, donc il coupait aussi
            // le clic DROIT — il était impossible de poser un drapeau en arène, alors
            // qu ArenaGrid.RevealCell testait déjà cell.IsFlagged, un test que rien ne
            // pouvait rendre vrai. Il ne bloque plus que le clic gauche.
            if (SuppressDirectClick) return;

            // Révélation DIRECTE d'une case cachée (clic sur la case, sans le héros) =
            // débridage dev. Après l'apparition du héros, réservée au CHEAT GameModeConfig
            // (ÉPÉE uniquement). Sinon → on ne révèle pas ici : le HeroController gère
            // (approche/saut pour l'épée ; tir pour arc/javelot).
            if (!_cell.IsRevealed
                && HeroController.Instance != null
                && HeroController.Instance.HasAppeared
                && !DirectRevealCheatAllowed())
            {
                return;
            }
            gm.RevealCell(_cell.X, _cell.Y);
        }
        else if (eventData.button == PointerEventData.InputButton.Right)
        {
            // Drapeau autorise seulement HORS DANGER (Sur) ou pendant NOTRE tour
            // (TourJoueur). En Repere / TourEnnemi, le clic droit est reserve a la
            // reaction parade/esquive et ne doit PAS poser de drapeau.
            // (En arene ou sans TurnManager : comportement d'origine conserve.)
            var tm = TurnManager.Instance;
            if (tm != null
                && tm.ThreatLevel != CombatThreatLevel.Sur
                && tm.ThreatLevel != CombatThreatLevel.TourJoueur)
                return;

            gm.ToggleFlag(_cell.X, _cell.Y);
        }
    }

    /// <summary>Révélation directe au clic (sans héros) autorisée ? = CHEAT dev
    /// GameModeConfig « Sword Reveal Anywhere », ÉPÉE uniquement (jamais arc/javelot).
    /// N'affecte pas l'arène (SuppressDirectClick gère ce cas en amont).</summary>
    private static bool DirectRevealCheatAllowed()
    {
        var gmc = GameModeConfig.Instance;
        if (gmc == null || !gmc.CheatSwordRevealAnywhere) return false;
        var hc = HeroCombat.Instance;
        if (hc != null && hc.IsRangedEquipped) return false; // épée uniquement
        return true;
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    protected void SetBg(Sprite sprite)
    {
        if (_bgRenderer == null) return;
        _bgRenderer.sprite = sprite;
        var c = _bgRenderer.color; c.a = 1f;
        _bgRenderer.color = c;
    }

    protected void SetIcon(Sprite sprite)
    {
        if (_iconRenderer == null) return;
        _iconRenderer.sprite = sprite;
        _iconRenderer.enabled = sprite != null;
    }

    protected void HideIcon()
    {
        if (_iconRenderer != null) _iconRenderer.enabled = false;
    }

    protected void HideNumber()
    {
        if (_numberRenderer != null) _numberRenderer.enabled = false;
    }

    private Sprite GetNumberSprite(int n) => n switch
    {
        1 => _number1Sprite,
        2 => _number2Sprite,
        3 => _number3Sprite,
        4 => _number4Sprite,
        5 => _number5Sprite,
        6 => _number6Sprite,
        7 => _number7Sprite,
        8 => _number8Sprite,
        _ => null
    };
}
