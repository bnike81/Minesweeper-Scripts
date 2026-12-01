using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// EnemyInstance - Stats, HP, clic joueur, mort, feedback visuel.
/// Les animations sont dans EnemyAnimator.
/// Les comportements IA sont dans EnemyBehaviour.
///
/// FIX v5 :
///   PlayerAttackSequence — quand TurnManager est actif, la contre-attaque
///   legacy (beh.CounterAttack) est SUPPRIMEE. Le TurnManager gere les
///   attaques ennemies via EnemyTurnSequence → TakeTurn.
///   Cela elimine les doubles attaques et les blocages de mouvement.
/// </summary>
public class EnemyInstance : MonoBehaviour,
    IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
{
    // Registre statique — remplace FindObjectsOfType<EnemyInstance>()
    public static readonly System.Collections.Generic.List<EnemyInstance> All
        = new System.Collections.Generic.List<EnemyInstance>();

    private void Awake()
    {
        if (!All.Contains(this)) All.Add(this);

        // v13 Jour 11 : init FSM
        _sm = new EnemyStateMachine(gameObject.name);
        _sm.OnPhaseChanged += OnEnemyPhaseChanged;
    }

    /// v13 Jour 11 FIX : callback passif — ne synchronise PAS les flags legacy.
    /// Les flags (_isDead, _isAnimating, _isAttacking) restent controles par
    /// leur code d origine (Die, HitShake, attack handlers, etc.).
    /// Ce callback est reserve au logging/debug futur.
    private void OnEnemyPhaseChanged(EnemyPhase prev, EnemyPhase next)
    {
        // Pas d effet de bord. La FSM est passive — un observer.
        // Pour tracer un evenement specifique de phase, ajouter ici.
    }
    private void OnDestroy() { All.Remove(this); }

    // =========================================================================
    // Inspector
    // =========================================================================

    [Header("=== Feedback visuel ===")]
    [SerializeField, Range(0.1f, 2f)] private float _attackDelay = 0.5f;

    [Header("=== Label nom ===")]
    [SerializeField] private float _labelOffsetY = 0.6f;
    [SerializeField] private float _labelFontSize = 2f;
    private TMPro.TextMeshPro _nameLabel;

    // =========================================================================
    // Etat
    // =========================================================================

    private CellContent _enemyType;
    private int _gridX, _gridY;
    // HP en DEMI-CŒURS (1 cœur = 2 demis), comme le héros. Permet aux flèches/javelots
    // (et au futur) d infliger 0.5. Le mêlée convertit ses cœurs en demis (×2).
    private int _maxHalves, _currentHalves;
    private Vector3 _originalPos;
    private Color _originalColor = Color.white;
    private SpriteRenderer _sr;
    private bool _isDead = false;
    private bool _isAnimating = false;
    private bool _isAttacking = false;
    private bool _wolfFacingRight = true;

    // v13 Jour 11 : machine d etat
    private EnemyStateMachine _sm;
    public EnemyStateMachine SM => _sm;
    public EnemyPhase CurrentPhase => _sm != null ? _sm.CurrentPhase : EnemyPhase.NotSpawned;

    // Proprietes publiques
    public bool IsDead => _isDead;
    public bool IsAnimating { get => _isAnimating; set => _isAnimating = value; }
    public bool IsAttacking => _isAttacking;
    public CellContent EnemyType => _enemyType;
    public int GridX => _gridX;
    public int GridY => _gridY;
    public Vector3 OriginalPos => _originalPos;
    public Color OriginalColor => _originalColor;
    public bool FacingRight => _wolfFacingRight;

    public void UpdateFacing()
    {
        var hero = HeroController.Instance;
        if (hero != null)
            _wolfFacingRight = hero.GridPosition.x >= _gridX;
    }

    /// v13 Jour 11 : transition courte vers une phase donnee.
    public bool TryTransition(EnemyPhase phase, string reason = "")
    {
        return _sm != null && _sm.TryTransitionTo(phase, reason);
    }
    public int GetDamage() => GetAttackDamage();

    /// <summary>
    /// Met a jour la position grille de l ennemi (appele par EnemyBehaviour.MoveTowardHero).
    /// </summary>
    public void SetGridPosition(int x, int y)
    {
        _gridX = x;
        _gridY = y;
        _originalPos = transform.position;

        // Piege deposable (piege a loup) : notifier une eventuelle entree sur une case piegee.
        BattlefieldEffectRegistry.NotifyEnemyEntered(this, x, y);

        // Fumigene (chantier ③ 3c) : poser ou retirer le statut « cecite » selon que
        // la nouvelle case soit dans un nuage ou non.
        //
        // POURQUOI UN APPEL DIRECT et pas le crochet generique OnEnemyEntered du
        // registre : le registre indexe un effet par UNE case, celle ou il a ete
        // pose, alors qu'un fumigene couvre 3x3 — les huit cases autour du centre ne
        // sont pas dans son index. Et il ne notifie que les ENTREES, jamais les
        // sorties, alors qu'ici il faut aussi retirer le statut quand l'ennemi
        // quitte le nuage.
        SmokeEffect.Refresh(this);
    }

    // =========================================================================
    // Piege a loup (effet deposable) - etat de piegeage
    //
    // ─── CHANTIER ③ 3b : L ENTRAVE EST UN STATUT ──────────────────────────────
    //
    // Avant, l entrave existait sous DEUX formes selon le camp :
    //
    //   heros  : une phase de machine a etats (HeroPhase.Trapped), posee par le
    //            piege lui-meme via SetLockedPhase.
    //   ennemi : deux champs ici — _activeTrap et TrapStruggleCount.
    //
    // Un seul effet de jeu, deux mecanismes sans rapport. Desormais les deux
    // camps portent le meme statut « entrave » (StatusHolder), et c est lui qui
    // repond a « cette creature peut-elle agir ».
    //
    // CE QUI RESTE ICI, ET POURQUOI : la REFERENCE au piege. EnemyBehaviour en a
    // besoin pour appeler WolfTrapEffect.ResolveStruggle — le jet de 50 %, les
    // degats et la destruction du piege sont des regles du PIEGE, pas du statut.
    // Un statut dit « ne peut pas agir » ; il ne sait pas comment on s en libere.
    //
    // CE QUI DISPARAIT : TrapStruggleCount. Il etait remis a zero a chaque
    // SetTrapped/ClearTrap et n etait JAMAIS relu, nulle part — un compteur mort
    // depuis que la resolution du debattement est passee dans WolfTrapEffect.
    // =========================================================================

    private DeployableEffect _activeTrap;
    private StatusHolder _status;

    /// <summary>L'ennemi est-il actuellement pris dans un piege ?</summary>
    /// <remarks>
    /// Repond d'apres le STATUT, pas d'apres _activeTrap : c'est le statut qui
    /// fait autorite sur « peut-il agir », pour le heros comme pour les ennemis.
    /// Lecture seule — on ne cree pas le porteur ici : un ennemi jamais entrave
    /// n'a pas besoin de composant.
    /// </remarks>
    public bool IsTrapped
    {
        get
        {
            if (_status == null) _status = GetComponent<StatusHolder>();
            return _status != null && _status.Has(StatusCatalog.Entrave);
        }
    }

    /// <summary>Piege courant (null si libre). Caste en WolfTrapEffect pour la resolution.</summary>
    public DeployableEffect ActiveTrap => _activeTrap;

    /// <summary>
    /// L'ennemi est-il aveugle — incapable de percevoir le heros ? (chantier ③ 3c)
    ///
    /// Remplace SmokeEffect.IsBlinded(GridX, GridY) chez les appelants. La
    /// difference n'est pas cosmetique : on demande son etat a la CREATURE au lieu
    /// de deduire son etat de la case ou elle se tient. Un sort, une fleche ou une
    /// malediction peuvent donc aveugler sans fumee, ce qui etait impossible avant.
    ///
    /// Pose et retire par SmokeEffect.Refresh, appele a chaque changement de case et
    /// a chaque naissance ou dissipation de nuage. Lecture seule, sans creation de
    /// porteur : un ennemi qui n'a jamais rien subi n'a pas besoin du composant.
    /// </summary>
    public bool IsBlinded
    {
        get
        {
            if (_status == null) _status = GetComponent<StatusHolder>();
            return _status != null && _status.BlocksPerception;
        }
    }

    /// <summary>Marque l'ennemi comme piege (appele par le piege a l'arrivee).</summary>
    public void SetTrapped(DeployableEffect trap)
    {
        _activeTrap = trap;
        _status = StatusHolder.For(gameObject);   // cree le porteur a la demande
        if (_status != null) _status.Apply(StatusCatalog.EntraveData);
    }

    /// <summary>Libere l'ennemi (piege casse / desamorce).</summary>
    public void ClearTrap()
    {
        _activeTrap = null;
        if (_status == null) _status = GetComponent<StatusHolder>();
        if (_status != null) _status.Remove(StatusCatalog.Entrave);
    }

    /// <summary>Degat de piege (DEMI-COEURS), sans sequence d'attaque joueur : shake + degats.</summary>
    public void ReceiveTrapDamage(int halfHearts)
    {
        if (_isDead) return;
        StartCoroutine(HitShake());
        TakeDamage(Mathf.Max(0, halfHearts));
    }

    // Barre de vie — cœurs (si sprites assignés dans EnemyDatabase) ou barre legacy sinon
    private SpriteRenderer _healthBarBgRenderer;
    private SpriteRenderer _healthBarFillRenderer;
    private SpriteRenderer[] _heartRenderers;
    private bool _useHearts;
    private Sprite _hFull, _hHalf, _hEmpty;

    // =========================================================================
    // Init
    // =========================================================================

    private void CreateNameLabel()
    {
        var go = new GameObject("NameLabel");
        go.transform.SetParent(transform, false);
        // Hauteur globale (EnemyDatabase) si dispo, sinon l offset par instance.
        float labelY = EnemyDatabase.Instance != null
            ? EnemyDatabase.Instance.enemyLabelHeight : _labelOffsetY;
        go.transform.localPosition = new Vector3(0f, labelY, -0.1f);

        _nameLabel = go.AddComponent<TMPro.TextMeshPro>();
        _nameLabel.text = GetEnemyName();
        _nameLabel.fontSize = _labelFontSize;
        _nameLabel.alignment = TMPro.TextAlignmentOptions.Center;
        _nameLabel.color = Color.white;
        _nameLabel.fontStyle = TMPro.FontStyles.Bold;

        // Sorting au dessus des ennemis
        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.sortingLayerName = "CellContent";
            mr.sortingOrder = 15;
        }
    }

    private void ShowLabel()
    {
        if (_nameLabel == null) return;
        _nameLabel.text = GetEnemyName();
        // Hauteur globale (EnemyDatabase) si dispo, sinon l offset par instance.
        float labelY = EnemyDatabase.Instance != null
            ? EnemyDatabase.Instance.enemyLabelHeight : _labelOffsetY;
        _nameLabel.transform.localPosition = new Vector3(0f, labelY, -0.1f);
        _nameLabel.gameObject.SetActive(true);
    }

    private void HideLabel()
    {
        if (_nameLabel == null) return;
        _nameLabel.gameObject.SetActive(false);
    }

    public void Initialize(CellContent enemyType, int gridX = -1, int gridY = -1)
    {
        _enemyType = enemyType;
        _gridX = gridX;
        _gridY = gridY;
        _maxHalves = GetMaxHP(enemyType) * 2;   // GetMaxHP = cœurs → demis
        _currentHalves = _maxHalves;
        _originalPos = transform.position;

        _sr = GetComponent<SpriteRenderer>()
           ?? GetComponentInChildren<SpriteRenderer>();
        if (_sr != null) _originalColor = _sr.color;

        // Fumigene (chantier ③ 3c) : un ennemi peut APPARAITRE dans un nuage deja
        // pose — on revele une case couverte par la fumee. Tous les chemins de
        // spawn (CellView, UnderGroundCellView, BeachCellView, ForestCellView,
        // ArenaEnemyPlacer) passent les coordonnees ICI et n'appellent jamais
        // SetGridPosition ensuite, donc sans cette ligne un tel ennemi ne serait
        // jamais aveugle.
        SmokeEffect.Refresh(this);

        SetupHealthBar();
        CreateNameLabel();
        HideLabel();

        UpdateFacing();

        // Deleguer a EnemyBehaviour si present
        var beh = GetComponent<EnemyBehaviour>();
        if (beh != null)
        {
            // L initiative a la revelation (eclaireur) est pilotee par ArcherWatcher +
            // TurnManager (tour ennemi d abord). Rien a souscrire ici.
            beh.StartBehaviour();
        }
        else
        {
            // Fallback sans EnemyBehaviour
            StartCoroutine(FallbackAttackDelay());
        }
        // v13 Jour 11 : passage NotSpawned → Idle apres init
        if (_sm != null) _sm.TryTransitionTo(EnemyPhase.Idle, "EnemyInstance.Setup");
    }

    private IEnumerator FallbackAttackDelay()
    {
        yield return WaitCache.Get(_attackDelay);
        if (!_isDead) EnemyAttack();
    }

    // =========================================================================
    // Clic joueur → attaque
    // =========================================================================

    public void OnPointerClick(PointerEventData eventData)
    {
        if (_isDead) return;
        if (eventData.button != PointerEventData.InputButton.Left) return;
        if (_isAttacking) return;

        // ── FIX v6 : empecher le clic pendant le tour ennemi ──
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive && !tm.IsHeroTurn)
        {
            Debug.Log("<color=#00AAFF>[EnemyInstance]</color> Clic BLOQUE — pas le tour du heros");
            return;
        }

        var heroState = HeroState.Instance;
        var hero = HeroController.Instance;
        if (hero == null) return;

        // Calcul distance Chebyshev via la grille active (offset-aware)
        var grid = ActiveGrid.Current;
        Vector2Int heroGrid;
        if (grid != null)
            heroGrid = grid.WorldToGrid(hero.transform.position);
        else
        {
            float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
            heroGrid = new Vector2Int(
                Mathf.RoundToInt(hero.transform.position.x / cs),
                Mathf.RoundToInt(hero.transform.position.y / cs));
        }
        int dist = Mathf.Max(
            Mathf.Abs(heroGrid.x - _gridX),
            Mathf.Abs(heroGrid.y - _gridY));

        Debug.Log($"<color=#FF8800>[EI.OnPointerClick]</color> " +
                  $"hero=({heroGrid.x},{heroGrid.y}) enemy=({_gridX},{_gridY}) " +
                  $"dist={dist} state={tm?.State}");

        // ─── dist 1 : attaque directe ───
        if (dist == 1)
        {
            Debug.Log("<color=#FF8800>[EI.OnPointerClick]</color> → RequestAttack direct (dist=1)");
            var combat = HeroCombat.Instance;
            if (combat != null && !combat.IsAnimating)
            {
                if (heroState != null) heroState.IsUILocked = true;
                combat.RequestAttack(this);
            }
            return;
        }

        // ─── dist 2 : deplacement + attaque ───
        if (dist == 2)
        {
            Debug.Log("<color=#FF8800>[EI.OnPointerClick]</color> → MoveToAndAttack (dist=2)");
            // Le pathfinder va chercher la case adjacente a l ennemi la plus proche,
            // deplacer le hero, puis attaquer.
            hero.MoveToAndAttack(this);
            return;
        }

        // ─── dist > 2 : trop loin ───
        Debug.Log("<color=#FF8800>[EI.OnPointerClick]</color> → Trop loin (dist>2)");
        EventBus.Publish(new OnNotification
        {
            Message = "Trop loin !",
            Type = NotificationType.Warning
        });
    }

    // =========================================================================
    // Recoit une attaque du joueur
    // =========================================================================

    /// <summary>Attaque du héros en CŒURS entiers (mêlée). Convertie en demi-cœurs.</summary>
    public void ReceiveAttack(int hearts)
    {
        if (_isDead) return;
        StartCoroutine(PlayerAttackSequence(Mathf.Max(0, hearts) * 2));
    }

    /// <summary>Attaque du héros en DEMI-CŒURS (flèche/javelot, peut valoir 0.5 = 1 demi).</summary>
    public void ReceiveAttackHalfHearts(int halfHearts)
    {
        if (_isDead) return;
        StartCoroutine(PlayerAttackSequence(Mathf.Max(0, halfHearts)));
    }

    /// <summary>Tir à distance du héros. Si le héros est HORS de la perception de cet ennemi,
    /// on pose un marqueur d ENQUÊTE (tour « ! » + fuir/enquêter) ; sinon comportement normal.
    /// shotOrigin = case d où vient le tir (position du héros).</summary>
    public void ReceiveRangedAttack(int halfHearts, Vector2Int shotOrigin)
    {
        if (_isDead) return;

        var beh = GetComponent<EnemyBehaviour>();
        var hero = HeroController.Instance;
        if (beh != null && hero != null)
        {
            var data = EnemyDatabase.Instance?.Get(_enemyType);
            int perc = data != null ? data.perceptionRadius : 3;
            var behType = data != null ? data.behavior : EnemyBehaviorType.Melee;
            int dx = hero.GridPosition.x - GridX;
            int dy = hero.GridPosition.y - GridY;
            if (!EnemyBehaviour.InPerception(behType, dx, dy, perc))
                beh.MarkInvestigation(shotOrigin);
        }

        StartCoroutine(PlayerAttackSequence(Mathf.Max(0, halfHearts)));
    }

    /// Sequence de degats quand le heros attaque cet ennemi.
    /// v5  : pas de contre-attaque legacy quand TurnManager actif.
    /// v11 : HitShake + HitFlash en parallele, MAIS yieldees (attendre la fin).
    ///       Feedback visuel garanti pour TOUS les ennemis (crabe, ours, etc.)

    private IEnumerator PlayerAttackSequence(int dmgHalves)
    {
        _isAnimating = true;
        _isAttacking = true;

        UpdateFacing();

        // Orienter le heros vers l ennemi
        var hero = HeroController.Instance;
        if (hero != null)
        {
            bool enemyOnRight = transform.position.x > hero.transform.position.x;
            hero.SetIdleFacing(enemyOnRight);
        }

        // v11 : feedback visuel — flash + shake en parallele, mais attendus
        var flashCo = StartCoroutine(HitFlash());
        var shakeCo = StartCoroutine(HitShake());
        TakeDamage(dmgHalves);

        // Attendre que le shake soit fini (le plus long des deux)
        yield return shakeCo;

        // PAS de contre-attaque automatique : un ennemi blessé (mêlée OU à distance) suit son
        // comportement normal via le tour par tour (TakeTurn) — ex. un mêlée ne frappe qu au
        // contact. L action du héros publie OnHeroActionComplete, ce qui active le combat et
        // enchaîne le tour ennemi ; l ennemi réagit alors selon sa perception/ses règles.

        _isAnimating = false;
        _isAttacking = false;
    }

    // =========================================================================
    // Attaque ennemie → heros
    // =========================================================================

    public void EnemyAttackDamage() => EnemyAttack();

    private void EnemyAttack()
    {
        if (_isDead) return;
        var gm = GameManager.Instance;
        if (gm == null || !gm.IsPlaying) return;
        var ps = PlayerStats.Instance;
        if (ps == null || !ps.IsAlive) return;

        // Degats en DEMI-COEURS (1 = 0.5 HP). Defense (en coeurs) convertie en demis.
        int dmgHalves = GetAttackHalfHearts();
        int defenseHalves = (Equipment.Instance?.Defense ?? 0) * 2;
        int finalHalves = Mathf.Max(0, dmgHalves - defenseHalves);

        // ─── v13 FIX : publier TOUJOURS pour feedback visuel ───
        // Meme si finalHalves=0 (defense totale), on publie pour que :
        //  - HeroCombat joue l animation hurt (flinch)
        //  - HeartBarUI shake meme sans perte de PV
        //  - La notification s affiche
        EventBus.Publish(new OnPlayerDamaged
        {
            DamageHalfHearts = finalHalves,
            Damage = finalHalves / 2,   // info legacy (ignoree par PlayerStats si DamageHalfHearts>0)
            CurrentHP = 0,
            MaxHP = 0
        });

        string msg = finalHalves > 0
            ? GetEnemyName() + " attaque ! -" + FormatHearts(finalHalves) + " PV"
            : GetEnemyName() + " attaque ! (bloque)";

        EventBus.Publish(new OnNotification
        {
            Message = msg,
            Type = NotificationType.Damage
        });
    }

    // =========================================================================
    // Degats et mort
    // =========================================================================

    private void TakeDamage(int dmgHalves)
    {
        _currentHalves = Mathf.Max(0, _currentHalves - dmgHalves);
        ShowHealthFlash();   // cœurs visibles un court instant au dégât, puis cachés (sauf hover)

        EventBus.Publish(new OnNotification
        {
            Message = GetEnemyName() + " -" + FormatHearts(dmgHalves)
                    + " PV (" + FormatHearts(_currentHalves) + "/" + (_maxHalves / 2) + ")",
            Type = NotificationType.Info
        });

        if (_currentHalves <= 0) Die();
    }

    private void Die()
    {
        if (_isDead) return;
        _isDead = true;

        // S'il etait pris dans un piege, le piege se detruit avec lui.
        if (_activeTrap != null) { _activeTrap.Remove(); _activeTrap = null; }

        int xp = GetXPValue();
        EventBus.Publish(new OnXPGained { Amount = xp });
        EventBus.Publish(new OnNotification
        {
            Message = GetEnemyName() + " vaincu ! +" + xp + " XP",
            Type = NotificationType.Item
        });

        // Actualiser la grille ACTIVE : elle vide la case et recalcule ses nombres.
        //
        // Chantier ②, phase 2b. Avant, cet endroit testait CaveManager.IsInCave et
        // envoyait tout le reste à GridManager — donc, EN ARÈNE, la mort d un ennemi
        // était notifiée à la grille de SURFACE aux coordonnées de l arène : elle y
        // vidait une case et y recalculait les adjacences, pendant qu ArenaGrid, elle,
        // n apprenait jamais la mort. C est la cause de la resynchronisation de
        // rattrapage d ArenaGrid (ResyncEnemyContent) et de son commentaire « selon la
        // version de EnemyInstance.Die la grille d arène n est pas toujours prévenue ».
        //
        // OnEnemyDefeated étant désormais dans IGridContext, un seul appel suffit et
        // chaque grille fait ce qui la concerne — y compris ne rien faire en intérieur.
        ActiveGrid.Current?.OnEnemyDefeated(_gridX, _gridY);

        StartCoroutine(DeathAnimation());

        // v13 Jour 11 FIX : transition FSM APRES avoir lance l animation,
        // pour ne pas risquer d interrompre quoi que ce soit.
        if (_sm != null) _sm.TryTransitionTo(EnemyPhase.Dead, "EnemyInstance.Die");
    }

    // NotifyEnemyDefeatedToActiveGrid() a été SUPPRIMÉE ici (chantier ②, phase 2b).
    //
    // Elle aiguillait sur le type concret de la grille active avec un switch, en
    // portant le commentaire « OnEnemyDefeated n est pas dans IGridContext » — ce
    // qui n est plus vrai. Et surtout : elle n était appelée de NULLE PART. C était
    // du code mort qui doublonnait, en mieux, ce que faisait réellement Die().
    // Son seul apport propre — vider la case — est déjà fait par chaque
    // implémentation de OnEnemyDefeated. Die() appelle maintenant directement
    // ActiveGrid.Current?.OnEnemyDefeated(...).

    // =========================================================================
    // Feedback visuel
    // =========================================================================

    private IEnumerator HitFlash()
    {
        if (_sr == null) yield break;
        _sr.color = Color.red;
        yield return WaitCache.Get(0.08f);
        _sr.color = _originalColor;
    }

    /// Shake de recul quand l ennemi recoit des degats.
    /// v11 : amplitude augmentee pour meilleure lisibilite pixel art.

    private IEnumerator HitShake()
    {
        var orig = _originalPos;
        float amp = 0.10f; // v11 : augmente de 0.06 → 0.10
        for (int i = 0; i < 4; i++) // v11 : 4 iterations au lieu de 3
        {
            transform.position = orig + new Vector3(amp, 0f, 0f);
            yield return WaitCache.Get(0.04f);
            transform.position = orig + new Vector3(-amp, 0f, 0f);
            yield return WaitCache.Get(0.04f);
        }
        transform.position = orig;
    }

    private IEnumerator DeathAnimation()
    {
        var beh = GetComponent<EnemyBehaviour>();
        // Desactiver comportement
        if (beh != null) beh.enabled = false;

        if (_sr != null)
        {
            float t = 0f;
            while (t < 0.4f)
            {
                t += Time.deltaTime;
                _sr.color = Color.Lerp(_originalColor, Color.clear, t / 0.4f);
                transform.localScale = Vector3.Lerp(Vector3.one, Vector3.zero, t / 0.4f);
                yield return null;
            }
        }
        Destroy(gameObject);
    }

    // =========================================================================
    // Hover
    // =========================================================================

    private readonly List<GameObject> _perceptionOverlays = new List<GameObject>();
    private static Sprite _sharedOverlaySprite;
    public void OnPointerEnter(PointerEventData e)
    {
        if (_isDead) return;
        if (_sr != null) _sr.color = Color.Lerp(_originalColor, Color.yellow, 0.3f);
        ShowLabel();
        ShowPerceptionOverlay();
        // La barre de vie en cœurs n est visible qu au survol (et au flash de dégât).
        _hovered = true;
        RefreshHealthBar();
        SetHealthBarVisible(true);
    }

    public void OnPointerExit(PointerEventData e)
    {
        if (!_isDead && _sr != null)
            _sr.color = _originalColor;
        HideLabel();
        HidePerceptionOverlay();
        _hovered = false;
        if (_healthFlashCo == null) SetHealthBarVisible(false); // sinon le flash cachera à sa fin
    }

    /// Affiche un overlay rouge semi-transparent sur les cases dans le rayon de perception
    /// de l ennemi. La FORME depend du comportement (meme regle que l IA, via
    /// EnemyBehaviour.InPerception) : losange Manhattan pour melee/ranged, carre Chebyshev
    /// a coins coupes pour FlyingMelee. Utilise perceptionFogColor de EnemyDatabase.
    private void ShowPerceptionOverlay()
    {
        HidePerceptionOverlay();

        var data = EnemyDatabase.Instance?.Get(EnemyType);
        int radius = data?.perceptionRadius ?? 3;
        EnemyBehaviorType behavior = data?.behavior ?? EnemyBehaviorType.Melee;
        Color overlayColor = data?.perceptionFogColor
            ?? new Color(1f, 0f, 0f, 0.15f);

        // Creer le sprite partage si necessaire
        if (_sharedOverlaySprite == null)
        {
            var tex = new Texture2D(4, 4);
            var px = new Color[16];
            for (int i = 0; i < 16; i++) px[i] = Color.white;
            tex.SetPixels(px);
            tex.Apply();
            _sharedOverlaySprite = Sprite.Create(
                tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
        }

        float cellSize = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;

        // ─── v13 FIX FINAL : utiliser WorldToGrid pour obtenir la case
        // reellement sous le sprite, en tenant compte de l offset grille ───
        var activeGrid = ActiveGrid.Current;

        int centerX, centerY;
        if (activeGrid != null)
        {
            var centerGrid = activeGrid.WorldToGrid(transform.position);
            centerX = centerGrid.x;
            centerY = centerGrid.y;

            // Securite : si hors bornes, retomber sur les coords logiques
            if (!activeGrid.IsInBounds(centerX, centerY))
            {
                centerX = _gridX;
                centerY = _gridY;
            }
        }
        else
        {
            centerX = _gridX;
            centerY = _gridY;
        }
        // ─── fin FIX ───

        for (int dx = -radius; dx <= radius; dx++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                if (dx == 0 && dy == 0) continue;
                // Meme forme que l IA : losange (melee/ranged) ou carre a coins coupes (flying).
                if (!EnemyBehaviour.InPerception(behavior, dx, dy, radius)) continue;

                int cx = centerX + dx;
                int cy = centerY + dy;

                if (activeGrid == null) continue;
                if (!activeGrid.IsInBounds(cx, cy)) continue;

                var cell = activeGrid.GetCell(cx, cy);
                if (cell == null || !cell.IsRevealed) continue;

                // Ne pas overlay les cases montagne/eau
                if (cell.IsMountainReserved || cell.IsCoastWater) continue;

                // Ne pas overlay les murs cave
                if (activeGrid is UndergroundGrid ug && !ug.IsFloor(cx, cy)) continue;

                // ─── v13 FIX : utiliser GridToWorld pour appliquer l offset ───
                Vector3 worldPos = activeGrid.GridToWorld(cx, cy, -0.04f);

                var go = new GameObject("PerceptionOverlay");
                go.transform.position = worldPos;
                go.transform.localScale = new Vector3(cellSize, cellSize, 1f);

                var overlaysr = go.AddComponent<SpriteRenderer>();
                overlaysr.sprite = _sharedOverlaySprite;
                overlaysr.color = overlayColor;
                overlaysr.sortingLayerName = "CellContent";
                overlaysr.sortingOrder = 5;

                _perceptionOverlays.Add(go);
            }
        }
    }
    private void HidePerceptionOverlay()

    {
        for (int i = _perceptionOverlays.Count - 1; i >= 0; i--)
        {
            if (_perceptionOverlays[i] != null)
                Destroy(_perceptionOverlays[i]);
        }
        _perceptionOverlays.Clear();
    }
    // =========================================================================
    // Barre de vie
    // =========================================================================

    private void SetupHealthBar()
    {
        // Mode cœurs si les sprites globaux sont assignés (EnemyDatabase), sinon barre legacy.
        var db = EnemyDatabase.Instance;
        _hFull = db != null ? db.heartFull : null;
        _hHalf = db != null ? db.heartHalf : null;
        _hEmpty = db != null ? db.heartEmpty : null;
        _useHearts = (_hFull != null && _hEmpty != null);

        if (_useHearts) SetupHeartBar(db);
        else SetupFillBar();

        SetHealthBarVisible(false);
    }

    /// Rangée de petits cœurs au-dessus de l ennemi (mêmes sprites que la HP bar du héros).
    private void SetupHeartBar(EnemyDatabase db)
    {
        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        float barY = cs * (db != null ? db.enemyHeartHeight : 0.52f);
        int hearts = Mathf.Max(1, _maxHalves / 2);
        float size = cs * (db != null ? db.enemyHeartSize : 0.16f);
        float spacing = size * 1.02f;                   // légèrement espacés
        float totalW = spacing * (hearts - 1);
        float startX = -totalW * 0.5f;                  // rangée centrée

        _heartRenderers = new SpriteRenderer[hearts];
        for (int i = 0; i < hearts; i++)
        {
            var go = new GameObject("Heart_" + i);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(startX + spacing * i, barY, -0.03f);
            go.transform.localScale = new Vector3(size, size, 1f);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = _hFull;
            sr.sortingLayerName = "CellContent";
            sr.sortingOrder = 12;
            _heartRenderers[i] = sr;
        }
    }

    /// Barre verte legacy (fallback si les sprites cœur ne sont pas assignés).
    private void SetupFillBar()
    {
        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        float barY = cs * (EnemyDatabase.Instance != null ? EnemyDatabase.Instance.enemyHeartHeight : 0.52f);
        float barW = cs * 0.85f;
        float barH = cs * 0.08f;

        var bgGO = new GameObject("HealthBarBG");
        bgGO.transform.SetParent(transform, false);
        bgGO.transform.localPosition = new Vector3(0f, barY, -0.02f);
        bgGO.transform.localScale = new Vector3(barW, barH, 1f);
        _healthBarBgRenderer = bgGO.AddComponent<SpriteRenderer>();
        _healthBarBgRenderer.sprite = GetWhiteSprite();
        _healthBarBgRenderer.color = new Color(0.15f, 0.15f, 0.15f, 0.9f);
        _healthBarBgRenderer.sortingLayerName = "CellContent";
        _healthBarBgRenderer.sortingOrder = 11;

        var fillGO = new GameObject("HealthBarFill");
        fillGO.transform.SetParent(transform, false);
        fillGO.transform.localPosition = new Vector3(0f, barY, -0.03f);
        fillGO.transform.localScale = new Vector3(barW, barH * 0.75f, 1f);
        _healthBarFillRenderer = fillGO.AddComponent<SpriteRenderer>();
        _healthBarFillRenderer.sprite = GetWhiteSprite();
        _healthBarFillRenderer.color = Color.green;
        _healthBarFillRenderer.sortingLayerName = "CellContent";
        _healthBarFillRenderer.sortingOrder = 12;

        _barFullWidth = barW;
    }

    private float _barFullWidth = 1f;

    // Met à jour les SPRITES/remplissage sans toucher la VISIBILITÉ (pilotée par hover/flash).
    private void RefreshHealthBar()
    {
        if (_useHearts)
        {
            if (_heartRenderers == null) return;
            // Cœur n°i : reste = demis − 2i → ≥2 plein, ==1 demi, ≤0 vide.
            for (int i = 0; i < _heartRenderers.Length; i++)
            {
                if (_heartRenderers[i] == null) continue;
                int reste = _currentHalves - (2 * i);
                _heartRenderers[i].sprite =
                    reste >= 2 ? _hFull
                  : reste == 1 ? (_hHalf != null ? _hHalf : _hFull)
                  : _hEmpty;
            }
            return;
        }

        // Fallback barre legacy
        if (_healthBarFillRenderer == null) return;
        float ratio = _maxHalves > 0 ? (float)_currentHalves / _maxHalves : 0f;
        var s = _healthBarFillRenderer.transform.localScale;
        _healthBarFillRenderer.transform.localScale =
            new Vector3(_barFullWidth * ratio, s.y, s.z);
        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        float barY = cs * (EnemyDatabase.Instance != null ? EnemyDatabase.Instance.enemyHeartHeight : 0.52f);
        _healthBarFillRenderer.transform.localPosition = new Vector3(
            _barFullWidth * (ratio - 1f) * 0.5f, barY, -0.03f);
        _healthBarFillRenderer.color = Color.Lerp(Color.red, Color.green, ratio);
    }

    // Visibilité de la barre de vie : cachée par défaut, montrée au HOVER et brièvement
    // à chaque dégât reçu (flash), puis re-cachée si on ne survole pas.
    private bool _hovered;
    private Coroutine _healthFlashCo;

    private void ShowHealthFlash()
    {
        RefreshHealthBar();
        SetHealthBarVisible(true);
        if (_healthFlashCo != null) StopCoroutine(_healthFlashCo);
        _healthFlashCo = StartCoroutine(HealthFlashRoutine());
    }

    private IEnumerator HealthFlashRoutine()
    {
        float dur = EnemyDatabase.Instance != null
            ? EnemyDatabase.Instance.enemyHeartDamageFlash : 1.2f;
        yield return WaitCache.Get(dur);
        _healthFlashCo = null;
        if (!_hovered) SetHealthBarVisible(false); // on garde affiché tant qu on survole
    }

    private void SetHealthBarVisible(bool v)
    {
        if (_healthBarBgRenderer != null) _healthBarBgRenderer.enabled = v;
        if (_healthBarFillRenderer != null) _healthBarFillRenderer.enabled = v;
        if (_heartRenderers != null)
            foreach (var h in _heartRenderers)
                if (h != null) h.enabled = v;
    }

    // Sprite blanc partage — cree une seule fois pour TOUS les ennemis
    private static Sprite _sharedWhiteSprite;
    private static Sprite GetWhiteSprite()
    {
        if (_sharedWhiteSprite != null) return _sharedWhiteSprite;
        var tex = new Texture2D(2, 2);
        tex.SetPixels(new[] { Color.white, Color.white, Color.white, Color.white });
        tex.Apply();
        _sharedWhiteSprite = Sprite.Create(tex,
            new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 2f);
        return _sharedWhiteSprite;
    }

    // =========================================================================
    // Donnees par type
    // =========================================================================

    private int GetMaxHP(CellContent t)
    {
        // Lire depuis EnemyDatabase si disponible
        var db = EnemyDatabase.Instance;
        var data = db?.Get(t);
        if (data != null) return data.maxHP;

        // Fallback hardcode
        return t switch
        {
            CellContent.Enemy_Wolf => 2,
            CellContent.Enemy_Bear => 6,
            CellContent.Enemy_Mercenary => 3,
            CellContent.Enemy_BanditSword => 3,
            CellContent.Enemy_BanditArcher => 2,
            _ => 2
        };
    }

    private int GetAttackDamage()
    {
        var db = EnemyDatabase.Instance;
        var data = db?.Get(_enemyType);
        if (data != null) return data.attackDmg;
        return _enemyType switch
        {
            CellContent.Enemy_Bear => 2,
            CellContent.Enemy_Spider => 4,
            CellContent.Enemy_Bat => 3,
            CellContent.Enemy_GoblinLance => 6,
            CellContent.Enemy_GoblinMasse => 8,
            _ => 1
        };
    }

    /// <summary>Degats d attaque en DEMI-COEURS (1 = 0.5 HP). Priorite au champ
    /// attackDamageHearts (coeurs, pas de 0.5) ; sinon on retombe sur attackDmg (coeurs) x2.
    /// Minimum 1 demi des que l ennemi inflige quelque chose (pas d attaque a 0).</summary>
    private int GetAttackHalfHearts()
    {
        var data = EnemyDatabase.Instance?.Get(_enemyType);
        if (data != null)
        {
            if (data.attackDamageHearts > 0f)
                return Mathf.Max(1, Mathf.RoundToInt(data.attackDamageHearts * 2f));
            return Mathf.Max(1, data.attackDmg) * 2;
        }
        return Mathf.Max(1, GetAttackDamage()) * 2; // fallback legacy (coeurs) → demis
    }

    /// <summary>Formate des demi-coeurs en coeurs lisibles : 1→"0.5", 2→"1", 3→"1.5".</summary>
    private static string FormatHearts(int halves)
    {
        return (halves / 2f).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    private int GetXPValue()
    {
        var db = EnemyDatabase.Instance;
        var data = db?.Get(_enemyType);
        if (data != null) return data.xpReward;
        return _enemyType switch
        {
            CellContent.Enemy_Bear => 30,
            CellContent.Enemy_BanditSword => 20,
            CellContent.Enemy_BanditArcher => 25,
            CellContent.Enemy_Spider => 15,
            CellContent.Enemy_Bat => 12,
            CellContent.Enemy_GoblinLance => 25,
            CellContent.Enemy_GoblinMasse => 30,
            _ => 10
        };
    }

    private string GetEnemyName()
    {
        var db = EnemyDatabase.Instance;
        var data = db?.Get(_enemyType);
        if (data != null && !string.IsNullOrEmpty(data.displayName))
            return data.displayName;
        return _enemyType switch
        {
            CellContent.Enemy_Wolf => "Loup",
            CellContent.Enemy_Bear => "Ours",
            CellContent.Enemy_Mercenary => "Mercenaire",
            CellContent.Enemy_BanditSword => "Bandit",
            CellContent.Enemy_BanditArcher => "Archer",
            CellContent.Enemy_Spider => "Araignee",
            CellContent.Enemy_Bat => "Chauve-Souris",
            CellContent.Enemy_GoblinLance => "Goblin Lance",
            CellContent.Enemy_GoblinMasse => "Goblin Masse",
            _ => "Ennemi"
        };
    }
}
