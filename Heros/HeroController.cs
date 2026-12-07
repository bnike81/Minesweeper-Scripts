using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeroController - Input, mouvement fluide, sprites.
/// Le pathfinding est delegue a HeroPathfinder.
///
/// CORRECTIONS CAVE (chapitre 3) :
///   1. Update() utilise ActiveGrid.Current.WorldToGrid() pour la conversion
///      des clics souris — tient compte du _worldOriginY de l'UndergroundGrid.
///   2. GridToWorld() utilise ActiveGrid.Current.GridToWorld() pour le mouvement
///      fluide — le héros se déplace dans le bon espace monde en cave.
///   3. PathfindAndMove/ApproachAndReveal/NavigateLoop acceptent IGridContext
///      au lieu de GridManager — fonctionnent sur surface ET en cave.
///
/// JOUR 12 : migration API FSM-first (BeginMove/EndMove/BeginCalc/EndCalc).
/// Les setters legacy restent valides pour les resets massifs et le proxy.
/// </summary>
public class HeroController : MonoBehaviour, ISaveable
{
    public static HeroController Instance { get; private set; }

    // -------------------------------------------------------------------------
    // Inspector
    // -------------------------------------------------------------------------

    [Header("=== Sprites Idle ===")]
    [SerializeField] private Sprite _idleFront;
    [SerializeField] private Sprite _idleBack;
    [SerializeField] private Sprite _idleRight;
    [SerializeField] private Sprite _idleLeft;

    [Header("=== Sprites Course (6 frames) ===")]
    [SerializeField] private Sprite[] _runFront = new Sprite[6];
    [SerializeField] private Sprite[] _runBack = new Sprite[6];
    [SerializeField] private Sprite[] _runRight = new Sprite[6];
    [SerializeField] private Sprite[] _runLeft = new Sprite[6];

    [Header("=== Mouvement ===")]
    [SerializeField, Range(1f, 12f)] private float _moveSpeed = 5f;
    [SerializeField, Range(0.04f, 0.2f)] private float _frameTime = 0.08f;

    [Header("=== Debug ===")]
    [SerializeField] private bool _debugPath = false;

    // -------------------------------------------------------------------------
    // Etat
    // -------------------------------------------------------------------------

    private static readonly List<HeroMoveSegment> _moveSegments = new List<HeroMoveSegment>(8);
    private static readonly Collider2D[] _physicsBuffer = new Collider2D[32];

    private SpriteRenderer _sr;
    private Vector2Int _gridPos;
    private Vector2Int _lastDir = Vector2Int.down;
    private float _cellStep = GridGeometry.CellStep;
    private int _runFrame = 0;
    /// <summary>True pendant MoveToAndAttack — supprime OnHeroActionComplete du deplacement.</summary>
    private bool _suppressActionComplete = false;
    private float _frameTimer = 0f;
    private Mouse _mouse;
    private Camera _cam;
    private HeroState _state;
    private HeroPathfinder _pf;

    // -------------------------------------------------------------------------
    // Proprietes publiques
    // -------------------------------------------------------------------------

    public Vector2Int GridPosition => _gridPos;
    public Vector2Int LastDir => _lastDir;
    public bool HasAppeared => _state != null && _state.HasAppeared;
    public bool IsMoving => _state != null && _state.IsMoving;
    public bool IsLocked
    {
        get => _state != null && _state.IsUILocked;
        set { if (_state != null) _state.IsUILocked = value; }
    }

    /// <summary>
    /// LE point de passage unique de la case du heros. Toute ecriture de _gridPos
    /// passe par ici — y compris l'apparition, la teleportation en grotte et les
    /// deplacements.
    ///
    /// ─── POURQUOI C'EST DEVENU LE SEUL CHEMIN (chantier ③ 3c) ───
    ///
    /// _gridPos etait ecrit directement a cinq endroits, dont les DEUX vrais
    /// chemins de deplacement (fin de MoveToCell, et chaque segment de
    /// MoveAlongSegments). SetGridPosition, lui, n'etait appele que par le
    /// placement en arene et les atterrissages de saut.
    ///
    /// Tant que c'etait une simple affectation, ca ne se voyait pas. Mais des qu'un
    /// systeme doit REAGIR au changement de case — ici la dissimulation dans le
    /// fumigene — un crochet pose sur SetGridPosition aurait manque tous les
    /// deplacements normaux. Les quatre ecritures directes ont donc ete routees
    /// ici ; aucune ne faisait autre chose qu'affecter _gridPos, donc le
    /// comportement est inchange.
    ///
    /// Les chantiers suivants (secteurs, sauvegarde, quetes) auront besoin de ce
    /// point unique : c'est la qu'on saura ou se trouve le heros.
    /// </summary>
    public void SetGridPosition(Vector2Int pos)
    {
        _gridPos = pos;

        // Fumigene : poser ou retirer le statut « dissimulation » selon que la
        // nouvelle case soit dans un nuage ou non.
        SmokeEffect.RefreshHero();
    }

    public void RestoreIdleSprite() => SetIdleSprite();

    /// <summary>
    /// Téléporte le héros à une position (cave ou retour main grid).
    /// Appelé par CaveManager.EnterCave() et CaveManager.ExitCave().
    /// </summary>
    public void TeleportToCave(int gridX, int gridY, Vector3 worldPos)
    {
        SetGridPosition(new Vector2Int(gridX, gridY));   // 3c : etait _gridPos = ...
        transform.position = worldPos;
        _state.IsMoving = false;
        _state.IsCalculating = false;
        _state.IsUILocked = false;
        _activeTrap = null;
        StopAllCoroutines();
        SetIdleSprite();
    }

    /// <summary>
    /// Déplace le héros vers une case adjacente à l'entrée cave.
    /// </summary>
    public void ApproachCaveEntrance(int entranceGridX, int entranceGridY)
    {
        if (_state == null || !_state.CanMove) return;
        var gm = ActiveGrid.Current;
        if (gm == null) return;
        var target = new Vector2Int(entranceGridX, entranceGridY);
        _state.CollectOnArrival = false;
        StartCoroutine(ApproachAndReveal(_gridPos, target, gm));
    }

    // ── Grille active ─────────────────────────────────────────────────────────
    private IGridContext GetActiveGrid() => ActiveGrid.Current;

    public void SetIdleFacing(bool faceRight)
    {
        _lastDir = faceRight ? Vector2Int.right : Vector2Int.left;
        SetIdleSprite();
    }

    public void SetIdleSprite()
    {
        // 6k1b : SetIdleFacing et RestoreIdleSprite passent tous deux par ici.
        // C est donc le point ou l on empeche un mort de reprendre un sprite
        // vivant — ForceReset, fin d attaque, retour de zone, peu importe l appelant.
        if (_state != null && _state.IsDead)
        {
            HeroCombat.Instance?.ShowDeadIdle();
            return;
        }

        if (_sr == null) return;
        var d = DominantDir(_lastDir);
        Sprite s = d == Vector2Int.down ? _idleFront
                 : d == Vector2Int.up ? _idleBack
                 : d == Vector2Int.right ? _idleRight : _idleLeft;
        if (s != null) _sr.sprite = s;
    }

    // -------------------------------------------------------------------------
    // Lifecycle
    // -------------------------------------------------------------------------

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void Start()
    {
        _sr = GetComponent<SpriteRenderer>();
        _mouse = Mouse.current;
        _cam = Camera.main ?? FindObjectOfType<Camera>();
        _cellStep = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        _state = HeroState.Instance ?? FindObjectOfType<HeroState>();
        _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();

        if (_state == null) Debug.LogError("[Hero] HeroState manquant sur le GO!");
        if (_pf == null) Debug.LogError("[Hero] HeroPathfinder manquant sur le GO!");

        if (_sr != null) _sr.enabled = false;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnGridGenerated>(OnGridGen);
        EventBus.Subscribe<OnFirstClick>(OnFirstClick);
        SaveSystem.Register(this);              // chantier 6b
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnGridGenerated>(OnGridGen);
        EventBus.Unsubscribe<OnFirstClick>(OnFirstClick);
        SaveSystem.Unregister(this);            // chantier 6b
        Disarm();                               // chantier 6h3 : pas d abonnement orphelin
    }

    private void OnGridGen(OnGridGenerated e)
    {
        _cellStep = ActiveGrid.Current?.CellStep ?? _cellStep;
        if (_state != null && _state.HasAppeared)
            transform.position = GridToWorld(_gridPos);
    }

    private void OnFirstClick(OnFirstClick e)
    {
        if (_state == null || _state.HasAppeared) return;
        _state.HasAppeared = true;
        SetGridPosition(new Vector2Int(e.X, e.Y));       // 3c : etait _gridPos = ...
        transform.position = GridToWorld(_gridPos);
        if (_sr != null) _sr.enabled = true;
        SetIdleSprite();
    }

    // =========================================================================
    // INPUT
    // =========================================================================

    private void Update()
    {
        if (_state == null || !_state.HasAppeared) return;

        // 6k1c : la barriere est ICI, tout en haut, et pas plus bas sur CanMove.
        //
        // Deux actions de cette methode sont volontairement « independantes de
        // CanMove » et passaient donc avant lui : se debattre dans un piege, et
        // le clic sur le heros qui bascule l overlay de visee ou de pose. Un
        // cadavre pouvait encore faire les deux. Tout le dispatch de clic du
        // heros s arrete donc des la premiere ligne.
        if (_state.IsDead) return;

        if (_mouse == null) { _mouse = Mouse.current; return; }
        if (!_mouse.leftButton.wasPressedThisFrame) return;
        if (IsOverUI()) return;

        // Piege actif - clics pour se debattre
        if (_activeTrap != null)
        {
            bool still = _activeTrap.OnHeroStruggle();
            if (!still)
            {
                _activeTrap = null;
                _state.IsUILocked = false;
                _state.IsMoving = false;
                _state.IsCalculating = false;
            }
            return;
        }

        // Clic sur le HÉROS = bascule de l'overlay. Autorisé À TOUT MOMENT (même tour ennemi,
        // indépendant de CanMove) :
        //   - catégorie Armes (arc/javelot) -> overlay de visée
        //   - catégorie Objets (déposables) -> overlay de pose
        // L'auto-désactivation au déplacement est gérée dans chaque overlay.
        var hcOverlayTgl = HeroCombat.Instance;
        if (hcOverlayTgl != null)
        {
            bool canAim = hcOverlayTgl.Category == HeroCombat.SelectionCategory.Weapons
                          && hcOverlayTgl.IsRangedEquipped;
            bool canDeploy = hcOverlayTgl.Category == HeroCombat.SelectionCategory.Objects;
            if (canAim || canDeploy)
            {
                if (_cam == null) _cam = Camera.main ?? FindObjectOfType<Camera>();
                var agTgl = ActiveGrid.Current;
                if (_cam != null && agTgl != null)
                {
                    var spTgl = _mouse.position.ReadValue();
                    var wpTgl = _cam.ScreenToWorldPoint(new Vector3(
                        spTgl.x, spTgl.y, Mathf.Abs(_cam.transform.position.z)));
                    if (agTgl.WorldToGrid(wpTgl) == _gridPos)
                    {
                        if (canDeploy) hcOverlayTgl.ToggleDeployOverlay();
                        else hcOverlayTgl.ToggleAimOverlay();
                        return;
                    }
                }
            }
        }

        if (!_state.CanMove) return;

        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) { Debug.LogError("[Hero] HeroPathfinder null!"); return; }
        }

        if (_cam == null) _cam = Camera.main ?? FindObjectOfType<Camera>();
        if (_cam == null) return;

        float camZ = Mathf.Abs(_cam.transform.position.z);
        var sp = _mouse.position.ReadValue();
        var wp = _cam.ScreenToWorldPoint(new Vector3(sp.x, sp.y, camZ));

        // ── CORRECTION 1 ─────────────────────────────────────────────────────
        // Utiliser la grille ACTIVE pour convertir les coords monde → grille.
        // En cave, ActiveGrid.Current est UndergroundGrid — sa méthode WorldToGrid
        // soustrait _worldOriginY et donne les bonnes coordonnées locales.
        // En surface, ActiveGrid.Current est GridManager — comportement identique à avant.

        var activeGrid = ActiveGrid.Current;
        if (activeGrid == null) return;

        var targetGridPos = activeGrid.WorldToGrid(wp);
        int tx = targetGridPos.x;
        int ty = targetGridPos.y;

        if (!activeGrid.IsInBounds(tx, ty))
        {
            // LOG v13
            Debug.Log($"<color=#88FFFF>[HeroClick]</color> ({tx},{ty}) hors bornes — ignore");
            return;
        }

        var target = new Vector2Int(tx, ty);
        if (target == _gridPos)
        {
            // Clic sur le héros : en arc/javelot, bascule l'overlay de visée (état mémorisé).
            // En épée, ne fait rien (comme avant).
            var hcOverlay = HeroCombat.Instance;
            if (hcOverlay != null && hcOverlay.IsRangedEquipped
                && hcOverlay.Category == HeroCombat.SelectionCategory.Weapons)
                hcOverlay.ToggleAimOverlay();
            return;
        }

        var cell = activeGrid.GetCell(tx, ty);
        bool isCave = activeGrid is UndergroundGrid;

        // LOG v13 — snapshot du clic
        bool hasEnemyPhys = HasEnemyAt(tx, ty);
        int chebyDist = Mathf.Max(Mathf.Abs(tx - _gridPos.x), Mathf.Abs(ty - _gridPos.y));
        Debug.Log($"<color=#88FFFF>[HeroClick]</color> hero={_gridPos} target=({tx},{ty}) " +
                  $"cheby={chebyDist} cell.IsRevealed={(cell?.IsRevealed ?? false)} " +
                  $"cell.IsEnemy={(cell?.IsEnemy ?? false)} HasEnemyAt={hasEnemyPhys} " +
                  $"grid={activeGrid.GetType().Name} state={TurnManager.Instance?.State}");

        // ── Dispatch unifie (bloc existant) ──
        if (isCave && activeGrid is UndergroundGrid ugCheck && !ugCheck.IsFloor(tx, ty))
        {
            Debug.Log("<color=#88FFFF>[HeroClick]</color> → mur cave, ignore");
            return;
        }

        // ── Categorie OBJETS : pose d'un objet deposable (piege a loup) ──────
        //   - case de pose valide (adjacente/losange) → pose (action gratuite, 1/tour)
        //   - case revelee praticable (non ennemi)    → deplacement normal (fin de tour)
        //   - sinon (cache / ennemi / infranchissable) → rien (pas de reveal/tir en mode objet)
        var hcCat = HeroCombat.Instance;
        if (hcCat != null && hcCat.Category == HeroCombat.SelectionCategory.Objects)
        {
            // Categorie OBJETS :
            //   - overlay AFFICHE = mode POSE : clic sur case valide -> pose (puis overlay off).
            //     TryPlaceDeployable logue la raison d'un echec via [DeployDiag].
            //   - overlay MASQUE = mode DEPLACEMENT : clic sur sol revele praticable non-ennemi
            //     -> deplacement normal (rengaine + marche), piege garde en main. Cache/ennemi -> rien.
            if (hcCat.DeployOverlayEnabled)
            {
                hcCat.TryPlaceDeployable(target, activeGrid.GridToWorld(tx, ty));
                return;
            }
            bool moveOk = cell != null && cell.IsRevealed && !cell.IsEnemy
                          && !HasEnemyAt(tx, ty)
                          && !cell.IsMountainReserved && !cell.IsCoastWater;
            if (!moveOk) return;  // mode objet sans overlay : uniquement le deplacement
            // sinon : on laisse filer vers le deplacement normal plus bas.
        }

        // ── Tir à distance : arme à distance équipée + cible à portée + terrain visable ──
        //   Montagnes non visables ; mur cave déjà filtré ci-dessus ; mer, arbres et
        //   cases cachées visables. Hors portée / montagne → on laisse le clic normal.
        var ranged = HeroCombat.Instance;
        if (ranged != null && ranged.IsRangedEquipped
            && ranged.Category == HeroCombat.SelectionCategory.Weapons)
        {
            // Sous-étape 4 : on TIRE sur une case CACHÉE (brouillard / arbre) OU sur un
            // ENNEMI, à portée (MANHATTAN — losange). Terrain NON visable → clic NORMAL :
            //   - sol RÉVÉLÉ (sans ennemi) / item → déplacement / ramassage
            //   - MONTAGNE → non visable
            //   - MER vide → non visable (un volant au-dessus est un ENNEMI, donc visable)
            //   - HORS PORTÉE → clic normal (approche mêlée possible)
            // Mur cave déjà filtré plus haut.
            bool mountainTgt = cell != null && cell.IsMountainReserved;
            bool enemyTgt = hasEnemyPhys || (cell != null && cell.IsRevealed && cell.IsEnemy);
            bool hiddenTgt = cell != null && !cell.IsRevealed && !cell.IsCoastWater; // brouillard/arbre
            // Portée MANHATTAN (losange) : les diagonales coûtent plus → tirs plus faibles en biais.
            int aimDist = Mathf.Abs(tx - _gridPos.x) + Mathf.Abs(ty - _gridPos.y);
            bool inRange = aimDist <= ranged.CurrentWeaponRange;
            if ((enemyTgt || hiddenTgt) && !mountainTgt && inRange)
            {
                Debug.Log("<color=#88FFFF>[HeroClick]</color> → TIR " + ranged.CurrentWeapon
                          + " sur (" + tx + "," + ty + ") dist=" + aimDist
                          + " (enemy=" + enemyTgt + " hidden=" + hiddenTgt + ")");
                EventBus.Publish(new OnHeroActionPerformed());
                ranged.FireRanged(target, activeGrid.GridToWorld(tx, ty));
                return;
            }

            // Arme à distance équipée : une case CACHÉE non tirée (hors portée, montagne,
            // mer vide) ne doit JAMAIS être révélée par approche/saut — le tir est la seule
            // interaction avec le hidden. La révélation par déplacement est réservée à
            // l'ÉPÉE. (La révélation « n'importe où » au clic = confort dev → futur cheat
            // GameModeConfig, épée uniquement.)
            if (cell == null || !cell.IsRevealed)
                return;
            // Case révélée (sol / item) → flux normal : déplacement / ramassage.
        }

        if (cell != null && cell.IsRevealed && cell.IsEnemy)
        {
            Debug.Log("<color=#88FFFF>[HeroClick]</color> → cell.IsEnemy, delegate EnemyInstance");
            return;
        }

        if (HasEnemyAt(tx, ty))
        {
            Debug.Log("<color=#88FFFF>[HeroClick]</color> → HasEnemyAt, delegate EnemyInstance");
            return;
        }

        // 4. Montagne / eau : bloquer sur les cases montagne (surface uniquement)
        if (cell != null && (cell.IsMountainReserved || cell.IsCoastWater)) return;

        // Signaler une action hero au systeme de ronde
        EventBus.Publish(new OnHeroActionPerformed());

        // ── Combat : rengainer avant de bouger ───────────────────────────────
        var combat = HeroCombat.Instance;
        if (combat != null && combat.IsInCombat)
        {
            var gridCapture = activeGrid;
            var isCaveFlee = isCave; // capture pour lambda
            combat.RequestFlee(() =>
            {
                if (cell == null || !cell.IsRevealed)
                {
                    if (isCaveFlee)
                    {
                        // Safe first click dans le flee aussi
                        var ugFlee = gridCapture as UndergroundGrid;
                        var cmFlee = CaveManager.Instance;
                        int ciFlee = cmFlee != null ? cmFlee.ActiveCaveIndex : 0;
                        if (ugFlee != null && !ugFlee.DangersPlacedForCave(ciFlee))
                        {
                            CaveConfig ccFlee = null;
                            var spFlee = cmFlee?.GetSpawner(ciFlee);
                            if (spFlee != null) ccFlee = spFlee.Config;
                            if (ccFlee == null)
                            {
                                var cgFlee = FindObjectOfType<CaveGenerator>(true);
                                ccFlee = cgFlee?._config;
                            }
                            if (ccFlee != null)
                            {
                                var (minY, maxY) = cmFlee != null ? cmFlee.GetCaveYRange(ciFlee) : (0, -1);
                                ugFlee.PlaceDangers(target.x, target.y, ccFlee, minY, maxY);
                                ugFlee.MarkDangersPlaced(ciFlee);
                            }
                        }
                    }
                    // Surface ET cave : approche + reveal depuis adjacent
                    StartCoroutine(ApproachAndReveal(_gridPos, target, gridCapture));
                }
                else
                {
                    _state.CollectOnArrival = HeroInteraction.Instance != null
                        && HeroInteraction.Instance.HasGroundItemAt(target);
                    StartCoroutine(PathfindAndMove(_gridPos, target, gridCapture));
                }
            });
            return;
        }

        // ── Clic hors combat ─────────────────────────────────────────────────
        if (cell == null || !cell.IsRevealed)
        {
            _state.CollectOnArrival = false;

            // Cave : safe first click (placer dangers avant tout reveal)
            if (isCave)
            {
                var ugrid = activeGrid as UndergroundGrid;
                var cmgr = CaveManager.Instance;
                int caveIdx = cmgr != null ? cmgr.ActiveCaveIndex : 0;
                if (ugrid != null && !ugrid.DangersPlacedForCave(caveIdx))
                {
                    CaveConfig cconfig = null;
                    var caveSpawner = cmgr?.GetSpawner(caveIdx);
                    if (caveSpawner != null) cconfig = caveSpawner.Config;
                    if (cconfig == null)
                    {
                        var cg = FindObjectOfType<CaveGenerator>(true);
                        cconfig = cg?._config;
                    }
                    if (cconfig != null)
                    {
                        var (minY, maxY) = cmgr != null ? cmgr.GetCaveYRange(caveIdx) : (0, -1);
                        ugrid.PlaceDangers(tx, ty, cconfig, minY, maxY);
                        ugrid.MarkDangersPlaced(caveIdx);
                    }
                }
            }

            // Surface ET cave : approche + reveal depuis adjacent
            StartCoroutine(ApproachAndReveal(_gridPos, target, activeGrid));
            return;
        }

        _state.CollectOnArrival = HeroInteraction.Instance != null
                               && HeroInteraction.Instance.HasGroundItemAt(target);
        StartCoroutine(PathfindAndMove(_gridPos, target, activeGrid));
    }

    // =========================================================================
    // DEPLACEMENT VERS CASE REVELEE
    // IGridContext au lieu de GridManager — fonctionne surface ET cave
    // =========================================================================

    private IEnumerator PathfindAndMove(Vector2Int start, Vector2Int target, IGridContext gm)
    {
        if (_state.IsCalculating) yield break;
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) { Debug.LogError("[Hero] HeroPathfinder null!"); yield break; }
        }
        _state.BeginCalc("PathfindAndMove start");

        _pf.BuildBlockedCache();

        // Un seul chemin : _pf fonctionne via IGridContext → surface + cave
        Vector2Int adj = _pf.IsBlocked(target, gm, _gridPos)
            ? _pf.FindNearestFree(target, start, gm)
            : target;

        if (adj == start) { _state.EndCalc("PathfindAndMove adj=start"); yield break; }

        yield return null;

        var path = _pf.RunAStar(start, adj, gm, _gridPos);

        if (path != null && path.Count > 0)
        {
            _state.EndCalc("PathfindAndMove path found");
            var segs = BuildSegments(start, path);
            yield return StartCoroutine(MoveAlongSegments(segs));
            yield break;
        }

        _state.EndCalc("PathfindAndMove no direct path");
        yield return StartCoroutine(NavigateLoop(start, adj, gm));
    }

    private IEnumerator NavigateLoop(Vector2Int start, Vector2Int target, IGridContext gm)
    {
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) yield break;
        }
        var current = start;
        int maxJumps = 5;
        int jumps = 0;

        if (!_pf.IsRevealed(current, gm))
        {
            var near = _pf.FindNearestRevealedFrom(current, gm, current);
            if (near.HasValue)
            {
                var j = HeroJump.Instance;
                if (j != null)
                {
                    j.TryJumpToRevealed(current, near.Value, gm);
                    yield return new WaitUntil(() => !j.IsJumping);
                    current = _gridPos;
                }
            }
        }

        while (current != target && jumps <= maxJumps)
        {
            _pf.BuildBlockedCache();
            var path = _pf.RunAStar(current, target, gm, current);

            if (path != null && path.Count > 0)
            {
                var segs = BuildSegments(current, path);
                yield return StartCoroutine(MoveAlongSegments(segs));
                break;
            }

            if (_debugPath) Debug.Log("[Hero] Pas de chemin depuis " + current);

            var landing = _pf.FindJumpLanding(current, target, gm, current);
            if (!landing.HasValue)
            {
                _pf.LogNoJump(current, target, gm);
                EventBus.Publish(new OnNotification
                {
                    Message = "Inaccessible depuis ici !",
                    Type = NotificationType.Warning
                });
                break;
            }

            var jump = HeroJump.Instance;
            if (jump == null) break;

            var launchpad = _pf.PendingLaunchpad;
            if (launchpad.HasValue && launchpad.Value != current)
            {
                Debug.Log("[Hero] Courir vers launchpad " + launchpad.Value);
                var lpPath = _pf.RunAStar(current, launchpad.Value, gm, current);
                if (lpPath != null && lpPath.Count > 0)
                {
                    yield return StartCoroutine(MoveAlongSegments(BuildSegments(current, lpPath)));
                    current = _gridPos;
                    _pf.BuildBlockedCache();
                }
            }
            else if (Mathf.Max(Mathf.Abs(landing.Value.x - current.x),
                               Mathf.Abs(landing.Value.y - current.y)) > jump.MaxJumpDistance)
            {
                var lp = _pf.FindLaunchPadFor(current, landing.Value, gm,
                    current, jump.MaxJumpDistance);
                if (lp.HasValue && lp.Value != current)
                {
                    var lpPath = _pf.RunAStar(current, lp.Value, gm, current);
                    if (lpPath != null && lpPath.Count > 0)
                    {
                        yield return StartCoroutine(MoveAlongSegments(BuildSegments(current, lpPath)));
                        current = _gridPos;
                        _pf.BuildBlockedCache();
                    }
                }
            }

            Debug.Log("[Hero] Saut auto vers " + landing.Value);
            bool jumped = jump.TryJumpToRevealed(current, landing.Value, gm);
            if (!jumped) { Debug.Log("[Hero] Saut refuse"); break; }

            yield return new WaitUntil(() => !jump.IsJumping);
            current = _gridPos;
            _pf.BuildBlockedCache();
            jumps++;
            yield return null;
        }
    }

    // =========================================================================
    // APPROCHE + DECOUVERTE (case non revelee)
    // IGridContext au lieu de GridManager
    // =========================================================================

    private IEnumerator ApproachAndReveal(Vector2Int start, Vector2Int target, IGridContext gm)
    {
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) yield break;
        }

        // ─── v13 Jour 5 : phase composite Revealing englobe tout le flow ───
        var hs = HeroState.Instance;
        hs?.TryTransition(HeroPhase.Revealing, "ApproachAndReveal start");

        _pf.BuildBlockedCache();

        // ── Voyage-révélation « n'importe où » = CHEAT dev (ÉPÉE uniquement). ──
        // Jeu réel (cheat OFF) : pas de marche automatique vers un launch pad lointain ;
        // l'épée ne révèle que ce qui est à portée de saut + adjacent depuis la position
        // ACTUELLE (distToTarget calculé ci-dessous sans déplacement). Arc/javelot ne
        // passent jamais ici (bloqués au clic), mais on garde la garde explicite.
        bool rangedEquipped = HeroCombat.Instance != null && HeroCombat.Instance.IsRangedEquipped;

        // Le cheat de voyage-révélation est désormais limité à la SURFACE.
        //
        // Pourquoi : sur la grille d aventure, cliquer loin fait traverser un
        // terrain largement ouvert — c est pratique en développement. Dans une
        // grotte, le décor est un labyrinthe : le héros partait faire le tour de
        // tout le réseau révélé pour atteindre une case de lancement adjacente à
        // la case cliquée. Le chemin était légal — UndergroundGrid.IsBlocked
        // interdit bien les murs, les cases non révélées et les ennemis — mais le
        // résultat était un énorme détour que personne ne voulait.
        //
        // Hors surface on retombe donc sur le comportement du JEU RÉEL : l épée ne
        // révèle que ce qui est à portée de saut + adjacent depuis la position
        // ACTUELLE, et une case trop lointaine est simplement inaccessible.
        //
        // Pour désactiver ce cheat PARTOUT, décoche « Cheat Sword Reveal Anywhere »
        // sur GameModeConfig dans la scène Core.
        bool onSurface = ActiveGrid.Layer == GridLayer.Surface;

        bool cheatTravel = !rangedEquipped
                           && onSurface
                           && GameModeConfig.Instance != null
                           && GameModeConfig.Instance.CheatSwordRevealAnywhere;

        if (cheatTravel)
        {
            var launchPad = _pf.FindBestLaunchPad(start, target, gm);

            if (!launchPad.HasValue)
            {
                EventBus.Publish(new OnNotification
                {
                    Message = "Inaccessible depuis ici !",
                    Type = NotificationType.Warning
                });
                hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (inaccessible)");
                yield break;
            }

            var lp = launchPad.Value;

            _suppressActionComplete = true;

            if (lp != start)
            {
                var path = _pf.RunAStar(start, lp, gm, _gridPos);
                if (path != null && path.Count > 0)
                    yield return StartCoroutine(MoveAlongSegments(BuildSegments(start, path)));
            }

            _suppressActionComplete = false;

            yield return WaitCache.Get(0.06f);
        }

        int distToTarget = Mathf.Max(
            Mathf.Abs(target.x - _gridPos.x),
            Mathf.Abs(target.y - _gridPos.y));

        if (distToTarget <= 1)
        {
            var result = gm.RevealCell(target.x, target.y);

            if (gm is UndergroundGrid)
                UndergroundCellView.RefreshAllViews();

            var cell = gm.GetCell(target.x, target.y);
            bool hasEnemy = cell != null && (cell.IsEnemy || cell.IsBoss);

            if (hasEnemy)
            {
                SetIdleSprite();
                hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (ennemi revele)");
                // Reveler un ennemi EST une action de tour : on publie OnHeroActionComplete
                // pour que, si le combat est deja actif, le tour ennemi se declenche et que
                // l ennemi revele rejoigne la reaction (sinon il restait sans reagir). Hors
                // combat, OnHeroActionDone est bloque par le garde _pendingActivation (DAC).
                if (TurnManager.Instance != null)
                    EventBus.Publish(new OnHeroActionComplete());
                yield break;
            }

            if (TurnManager.Instance != null && TurnManager.Instance.IsActive)
            {
                var stam = StaminaManager.Instance;
                if (stam != null && stam.MaxAffordableSteps() <= 0)
                {
                    SetIdleSprite();
                    hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (stamina)");
                    yield break;
                }
                stam?.ConsumeMove(1);
            }

            _suppressActionComplete = true;

            // Note : pendant Revealing (phase composite), le setter IsMoving ne
            // declenche pas de transition FSM — seul le flag legacy est maj
            // pour l anim de sprite. On garde le setter direct ici.
            _state.IsMoving = true;
            var from = GridToWorld(_gridPos);
            var to = GridToWorld(target);
            float dur = Vector3.Distance(from, to) / _moveSpeed;
            float elapsed = 0f;
            _lastDir = DominantDir(target - _gridPos);

            while (elapsed < dur)
            {
                elapsed += Time.deltaTime;
                transform.position = Vector3.Lerp(from, to, Mathf.Clamp01(elapsed / dur));
                _frameTimer += Time.deltaTime;
                if (_frameTimer >= _frameTime)
                {
                    _frameTimer = 0f;
                    _runFrame = (_runFrame + 1) % 6;
                    ApplyRunSprite(_lastDir, _runFrame);
                }
                yield return null;
            }

            transform.position = to;
            SetGridPosition(target);                     // 3c : etait _gridPos = ...
            _state.IsMoving = false;
            _runFrame = 0;
            SetIdleSprite();

            if (HeroInteraction.Instance != null)
            {
                var trap = HeroInteraction.Instance.CheckTrap(_gridPos);
                if (trap != null) _activeTrap = trap;
            }
            if (_activeTrap == null)
                HeroInteraction.Instance?.TryCollect(_gridPos);

            _suppressActionComplete = false;

            // ─── v13 Jour 5 : sortir de Revealing AVANT de publier action complete ───
            hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (case vide)");

            if (TurnManager.Instance != null)
                EventBus.Publish(new OnHeroActionComplete());
        }
        else
        {
            var jump = HeroJump.Instance;
            int maxJump = jump != null ? jump.MaxJumpDistance : 3;

            if (distToTarget <= maxJump && jump != null)
            {
                jump.TryJump(_gridPos, target, gm);
                // La fin de Revealing sera gere par HeroJump a l atterrissage
                // (ou on peut le faire ici si HeroJump ne gere pas la SM)
                hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (jump lance)");
            }
            else
            {
                EventBus.Publish(new OnNotification
                {
                    Message = "Trop loin pour sauter !",
                    Type = NotificationType.Warning
                });
                hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (trop loin)");
            }
        }
    }


    // =========================================================================
    // DEPLACEMENT + ATTAQUE (clic ennemi a distance)
    // =========================================================================

    /// <summary>
    /// Deplace le heros vers une case adjacente a l ennemi puis lance l attaque.
    /// Appelee par EnemyInstance.OnPointerClick quand dist > 1.
    /// </summary>
    public void MoveToAndAttack(EnemyInstance enemy)
    {
        if (enemy == null || enemy.IsDead) return;
        if (_state == null) return;

        // 6k1c : la SEULE entree d action du heros qui ne consultait pas CanMove.
        // Elle testait IsMoving, IsJumping, IsAnimating et le tour ennemi, mais
        // pas le blocage — donc pas la mort. Cliquer un ennemi a deux cases
        // faisait marcher un cadavre, et la marche repose le sprite de course
        // puis l idle. C est exactement ce que Benoit voyait.
        if (!_state.CanMove) return;

        if (_state.IsMoving || _state.IsJumping) return;
        if (HeroCombat.Instance != null && HeroCombat.Instance.IsAnimating) return;

        // Bloquer pendant le tour ennemi
        if (TurnManager.Instance != null
            && TurnManager.Instance.State == TurnState.EnemyTurn) return;

        StartCoroutine(MoveToAndAttackCoroutine(enemy));
    }

    private IEnumerator MoveToAndAttackCoroutine(EnemyInstance enemy)
    {
        var enemyPos = new Vector2Int(enemy.GridX, enemy.GridY);
        var gm = ActiveGrid.Current;
        if (gm == null) { Debug.Log("<color=#FF00FF>[M2A]</color> gm null → break"); yield break; }

        Debug.Log($"<color=#FF00FF>[M2A]</color> START hero={_gridPos} enemy={enemyPos} " +
                  $"grid={gm.GetType().Name}");

        // Trouver la case adjacente libre la plus proche du heros
        Vector2Int? adjTarget = null;
        float bestDist = float.MaxValue;
        Vector2Int[] dirs = { Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right,
                              new Vector2Int(1,1), new Vector2Int(1,-1),
                              new Vector2Int(-1,1), new Vector2Int(-1,-1) };

        int candidatesChecked = 0;
        int candidatesRejected = 0;

        // ─── v13 FIX : preferer les cases alignees axially ───
        // Score pour chaque candidat = (dist * 10) + penalty_diagonale
        // Plus le score est bas, mieux c est.
        int bestScore = int.MaxValue;
        foreach (var d in dirs)
        {
            var n = enemyPos + d;
            if (!gm.IsInBounds(n.x, n.y)) { candidatesRejected++; continue; }

            var c = gm.GetCell(n.x, n.y);
            bool blocked = gm.IsBlocked(n.x, n.y);
            if (blocked && c != null && c.IsRevealed) { candidatesRejected++; continue; }
            if (c != null && c.IsRevealed && (c.IsEnemy || c.IsBoss) && n != _gridPos)
            { candidatesRejected++; continue; }

            candidatesChecked++;
            int chebyDist = Mathf.Max(Mathf.Abs(n.x - _gridPos.x),
                                       Mathf.Abs(n.y - _gridPos.y));

            // Penalty : +3 si la case n est PAS alignee avec le hero
            // (ni meme ligne ni meme colonne)
            int penalty = 0;
            bool alignedWithHero = (n.x == _gridPos.x) || (n.y == _gridPos.y);
            if (!alignedWithHero) penalty += 3;

            // Penalty : +1 si la case n est PAS alignee avec l ennemi
            // (pour preferer les cardinales de l ennemi)
            bool alignedWithEnemy = (d.x == 0) || (d.y == 0);
            if (!alignedWithEnemy) penalty += 1;

            int score = chebyDist * 10 + penalty;

            Debug.Log($"<color=#FF00FF>[M2A]</color>   candidate={n} " +
                      $"revealed={(c?.IsRevealed ?? false)} blocked={blocked} " +
                      $"dist={chebyDist} alignH={alignedWithHero} " +
                      $"alignE={alignedWithEnemy} score={score}");

            if (score < bestScore)
            {
                bestScore = score;
                bestDist = chebyDist;
                adjTarget = n;
            }
        }

        Debug.Log($"<color=#FF00FF>[M2A]</color> candidates ok={candidatesChecked} " +
                  $"rejected={candidatesRejected} adjTarget={adjTarget} bestDist={bestDist}");

        if (adjTarget == null)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → PAS DE PASSAGE");
            EventBus.Publish(new OnNotification
            { Message = "Pas de passage !", Type = NotificationType.Warning });
            yield break;
        }

        if (adjTarget.Value == _gridPos)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → adjTarget == heroPos → RequestAttack direct (pas de move)");
            HeroCombat.Instance?.RequestAttack(enemy);
            yield break;
        }

        // Pathfinding vers la case adjacente
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) { Debug.Log("<color=#FF00FF>[M2A]</color> _pf null → break"); yield break; }
        }

        _pf.BuildBlockedCache();
        var path = _pf.RunAStar(_gridPos, adjTarget.Value, gm, _gridPos);

        int pathCount = path?.Count ?? 0;
        Debug.Log($"<color=#FF00FF>[M2A]</color> path count={pathCount} toward {adjTarget}");

        if (path == null || path.Count == 0)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → PAS DE CHEMIN A*");
            EventBus.Publish(new OnNotification
            { Message = "Pas de chemin !", Type = NotificationType.Warning });
            yield break;
        }

        // ... reste de la coroutine INCHANGE (stamina check, flee, move, attack) ...

        // Verifier stamina si en combat
        if (TurnManager.Instance != null && TurnManager.Instance.IsActive)
        {
            var sm = StaminaManager.Instance;
            if (sm != null)
            {
                int needed = sm.MoveCost(path.Count) + 1;
                if (sm.Current < needed)
                {
                    Debug.Log("<color=#FF00FF>[M2A]</color> → PAS ASSEZ ENDURANCE");
                    EventBus.Publish(new OnNotification
                    { Message = "Pas assez d'endurance !", Type = NotificationType.Warning });
                    yield break;
                }
            }
        }

        var combat = HeroCombat.Instance;
        if (combat != null && combat.IsInCombat)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> IsInCombat → rengaine avant move");
            bool sheathDone = false;
            combat.RequestFlee(() => sheathDone = true);
            float timeout = 3f;
            while (!sheathDone && timeout > 0f)
            {
                timeout -= Time.deltaTime;
                yield return null;
            }
            if (!sheathDone) { Debug.Log("<color=#FF00FF>[M2A]</color> rengaine TIMEOUT → break"); yield break; }
        }

        Debug.Log($"<color=#FF00FF>[M2A]</color> → MOVE vers {adjTarget} ({pathCount} segments)");
        _suppressActionComplete = true;
        yield return StartCoroutine(MoveAlongSegments(BuildSegments(_gridPos, path)));
        _suppressActionComplete = false;

        if (enemy == null || enemy.IsDead)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> enemy mort apres move → break");
            SetIdleSprite();
            if (TurnManager.Instance != null)
                EventBus.Publish(new OnHeroActionComplete());
            yield break;
        }

        int finalDist = Mathf.Max(Mathf.Abs(_gridPos.x - enemy.GridX),
                                   Mathf.Abs(_gridPos.y - enemy.GridY));
        Debug.Log($"<color=#FF00FF>[M2A]</color> apres move: hero={_gridPos} finalDist={finalDist}");

        if (finalDist > 1)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → finalDist>1 → break sans attaque");
            SetIdleSprite();
            if (TurnManager.Instance != null)
                EventBus.Publish(new OnHeroActionComplete());
            yield break;
        }

        yield return null;
        if (combat != null && !combat.IsAnimating)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → ATTAQUE");
            combat.RequestAttack(enemy);
        }
    }

    // =========================================================================
    // MOUVEMENT FLUIDE
    // =========================================================================

    private IEnumerator MoveAlongSegments(List<HeroMoveSegment> segments)
    {
        _state.BeginMove("MoveAlongSegments start");

        // ── Stamina : tronquer le trajet (combat uniquement) ────────────────
        bool _staminaActive = TurnManager.Instance != null && TurnManager.Instance.IsActive;
        var stam = _staminaActive ? StaminaManager.Instance : null;
        if (stam != null && segments.Count > 0)
        {
            int totalCells = 0;
            foreach (var seg in segments)
            {
                var diff = seg.To - seg.From;
                totalCells += Mathf.Max(Mathf.Abs(diff.x), Mathf.Abs(diff.y));
            }

            int affordable = stam.MaxAffordableSteps();
            if (affordable <= 0 && totalCells > 0)
            {
                _state.EndMove("MoveAlongSegments stamina epuise");
                _runFrame = 0;
                SetIdleSprite();
                EventBus.Publish(new OnNotification
                { Message = "Épuisé !", Type = NotificationType.Warning });
                yield break;
            }

            if (totalCells > affordable)
            {
                var truncated = new List<HeroMoveSegment>();
                int remaining = affordable;
                foreach (var s in segments)
                {
                    var diff = s.To - s.From;
                    int segCells = Mathf.Max(Mathf.Abs(diff.x), Mathf.Abs(diff.y));
                    if (segCells <= remaining)
                    {
                        truncated.Add(s);
                        remaining -= segCells;
                    }
                    else if (remaining > 0)
                    {
                        var dir = Vector2Int.zero;
                        if (diff.x != 0) dir.x = diff.x > 0 ? 1 : -1;
                        if (diff.y != 0) dir.y = diff.y > 0 ? 1 : -1;
                        var partialTo = s.From + dir * remaining;
                        truncated.Add(new HeroMoveSegment(s.From, partialTo, s.SpriteDir));
                        remaining = 0;
                    }
                    if (remaining <= 0) break;
                }
                segments = truncated;
            }
            // Consommation cell par cell se fait dans la boucle ci-dessous
        }
        // ── Fin stamina ─────────────────────────────────────────────────────

        foreach (var seg in segments)
        {
            // Decomposer le segment en cases individuelles pour consommer stamina case par case
            var segDiff = seg.To - seg.From;
            int segCells = Mathf.Max(Mathf.Abs(segDiff.x), Mathf.Abs(segDiff.y));
            var segDir = Vector2Int.zero;
            if (segDiff.x != 0) segDir.x = segDiff.x > 0 ? 1 : -1;
            if (segDiff.y != 0) segDir.y = segDiff.y > 0 ? 1 : -1;

            _lastDir = seg.SpriteDir;

            for (int c = 0; c < segCells; c++)
            {
                var cellFrom = seg.From + segDir * c;
                var cellTo = seg.From + segDir * (c + 1);

                // Consommer 1 pt endurance par case (combat uniquement)
                if (stam != null)
                    stam.ConsumeMove(1);

                var wFrom = GridToWorld(cellFrom);
                var wTo = GridToWorld(cellTo);
                float dist = Vector3.Distance(wFrom, wTo);
                float dur = Mathf.Max(dist / _moveSpeed, 0.01f);
                float elapsed = 0f;

                while (elapsed < dur)
                {
                    elapsed += Time.deltaTime;
                    transform.position = Vector3.Lerp(wFrom, wTo, Mathf.Clamp01(elapsed / dur));
                    _frameTimer += Time.deltaTime;
                    if (_frameTimer >= _frameTime)
                    {
                        _frameTimer = 0f;
                        _runFrame = (_runFrame + 1) % 6;
                        ApplyRunSprite(seg.SpriteDir, _runFrame);
                    }
                    yield return null;
                }

                transform.position = wTo;
                // 3c : etait _gridPos = cellTo. Appele a CHAQUE segment, donc la
                // dissimulation suit le heros case par case pendant qu'il traverse
                // un nuage — exactement comme l'ancienne lecture positionnelle.
                SetGridPosition(cellTo);
            }
        }

        _state.EndMove("MoveAlongSegments done");
        _runFrame = 0;
        SetIdleSprite();

        if (HeroInteraction.Instance != null)
        {
            var trap = HeroInteraction.Instance.CheckTrap(_gridPos);
            if (trap != null) _activeTrap = trap;
        }
        if (_activeTrap == null && _state.CollectOnArrival)
            HeroInteraction.Instance?.TryCollect(_gridPos);

        CheckAdjacentNPC();

        // Signaler fin d action heros (pour TurnManager — aussi en Inactive pour reactiver)
        // Supprime si on est en mode deplacement+attaque (un seul signal a la fin de l attaque)
        if (TurnManager.Instance != null && !_suppressActionComplete)
            EventBus.Publish(new OnHeroActionComplete());
    }

    private List<HeroMoveSegment> BuildSegments(Vector2Int start, List<Vector2Int> path)
    {
        _moveSegments.Clear();
        var segs = _moveSegments;
        var cur = start;
        int i = 0;

        while (i < path.Count)
        {
            var firstDir = path[i] - cur;
            int run = 1;
            while (i + run < path.Count
                && (path[i + run] - path[i + run - 1]) == firstDir)
                run++;

            var to = path[i + run - 1];
            segs.Add(new HeroMoveSegment(cur, to, DominantDir(to - cur)));
            cur = to;
            i += run;
        }
        return segs;
    }

    // =========================================================================
    // PIEGE
    // =========================================================================

    private IHeroTrap _activeTrap = null;

    // =========================================================================
    // SPRITES
    // =========================================================================

    private void ApplyRunSprite(Vector2Int dir, int frame)
    {
        if (_sr == null) return;

        // 6k1c, filet : la course ecrit le sprite du corps SANS passer par
        // SetIdleSprite. Si un deplacement etait deja lance au moment de la
        // mort, il finirait ses images sur le cadavre. Ici, il ne le touche pas.
        if (_state != null && _state.IsDead) return;
        var arr = GetRunArr(dir);
        if (arr != null && frame < arr.Length && arr[frame] != null)
            _sr.sprite = arr[frame];
    }

    private Sprite[] GetRunArr(Vector2Int d)
    {
        var dom = DominantDir(d);
        if (dom == Vector2Int.up) return _runBack;
        if (dom == Vector2Int.down) return _runFront;
        if (dom == Vector2Int.right) return _runRight;
        return _runLeft;
    }

    private Vector2Int DominantDir(Vector2Int d)
    {
        if (d == Vector2Int.zero) return Vector2Int.down;
        if (Mathf.Abs(d.x) >= Mathf.Abs(d.y))
            return d.x > 0 ? Vector2Int.right : Vector2Int.left;
        return d.y > 0 ? Vector2Int.up : Vector2Int.down;
    }

    // =========================================================================
    // HELPERS
    // =========================================================================

    private void CheckAdjacentNPC()
    {
        if (_state.CollectOnArrival) return;
        float cs = _cellStep;
        var wp = new Vector2(_gridPos.x * cs, _gridPos.y * cs);
        int _hitCount = Physics2D.OverlapCircleNonAlloc(wp, cs * 1.2f, _physicsBuffer);

        foreach (var h in _physicsBuffer)
        {
            if (h == null) break;
            if (h.gameObject == gameObject) continue;
            var npc = h.GetComponent<NPC>();
            if (npc == null) continue;

            int nx = Mathf.RoundToInt(h.transform.position.x / cs);
            int ny = Mathf.RoundToInt(h.transform.position.y / cs);
            int dist = Mathf.Max(Mathf.Abs(_gridPos.x - nx), Mathf.Abs(_gridPos.y - ny));
            if (dist > 1) continue;

            npc.TriggerInteraction();
            return;
        }
    }

    private bool HasEnemyAt(int x, int y)
    {
        // ─── v13 FIX : utiliser GridToWorld pour appliquer l offset grille ───
        var grid = ActiveGrid.Current;
        Vector2 wp;
        if (grid != null)
        {
            var w = grid.GridToWorld(x, y);
            wp = new Vector2(w.x, w.y);
        }
        else
        {
            // Fallback : ancienne logique (sans offset)
            wp = new Vector2(x * _cellStep, y * _cellStep);
        }

        int _hitCount = Physics2D.OverlapCircleNonAlloc(wp, _cellStep * 0.45f, _physicsBuffer);
        foreach (var h in _physicsBuffer)
        {
            if (h == null) break;
            var ei = h.GetComponent<EnemyInstance>();
            if (ei != null && !ei.IsDead)
            {
                // Verifier que l ennemi est LOGIQUEMENT sur cette case
                // (evite les colliders qui debordent sur cases voisines)
                if (ei.GridX == x && ei.GridY == y) return true;
            }
        }
        return false;
    }


    private static readonly List<UnityEngine.EventSystems.RaycastResult> _uiRaycastResults
        = new List<UnityEngine.EventSystems.RaycastResult>(8);
    private UnityEngine.EventSystems.PointerEventData _cachedPointerData;

    private bool IsOverUI()
    {
        if (EventSystem.current == null
            || !EventSystem.current.IsPointerOverGameObject()) return false;
        if (_cachedPointerData == null)
            _cachedPointerData = new UnityEngine.EventSystems.PointerEventData(EventSystem.current);
        _cachedPointerData.position = _mouse.position.ReadValue();
        _uiRaycastResults.Clear();
        EventSystem.current.RaycastAll(_cachedPointerData, _uiRaycastResults);
        foreach (var r in _uiRaycastResults)
        {
            if (r.gameObject.GetComponent<UnityEngine.UI.Button>() != null) return true;
            string n = r.gameObject.name.ToLower();
            if (n.Contains("panel") || n.Contains("shop") || n.Contains("camp")
                || n.Contains("inventory") || n.Contains("equip") || n.Contains("slot"))
                return true;
        }
        return false;
    }


    // =========================================================================
    // GRIDTOWORLD — CORRECTION 2
    // =========================================================================

    private Vector3 GridToWorld(Vector2Int p)
    {
        var grid = ActiveGrid.Current;
        if (grid != null) return grid.GridToWorld(p.x, p.y, -0.5f);
        return new Vector3(p.x * _cellStep, p.y * _cellStep, -0.5f);
    }

    // =========================================================================
    // MÉTHODES GRILLE GÉNÉRIQUE — UndergroundCellView et autres grilles
    // Flux identique à HeroController.Update() sur la surface.
    // =========================================================================

    /// <summary>
    /// Déplacer vers une case révélée ou non révélée sur IGridContext.
    /// Si la cible est bloquée (ennemi/mur), s'arrête adjacent.
    /// </summary>
    public void MoveOnGrid(Vector2Int target, IGridContext grid)
    {
        if (_state == null || !_state.CanMove) return;
        _state.CollectOnArrival = false;
        StartCoroutine(PathfindAndMoveGrid(target, grid));
    }

    /// <summary>
    /// S'approcher d'une case non révélée et la révéler.
    /// Si révélation = ennemi → EnemyInstance.TriggerCombat au contact.
    /// </summary>
    public void ApproachAndRevealOnGrid(Vector2Int target, IGridContext grid)
    {
        if (_state == null || !_state.CanMove) return;
        _state.CollectOnArrival = false;
        StartCoroutine(ApproachAndRevealGrid(target, grid));
    }

    /// <summary>
    /// Pathfind + déplacement sur IGridContext.
    /// IsBlocked = gm.IsBlocked() → respecte les murs cave ET ennemis révélés.
    /// Les cases non révélées sont traversables (pas d'arbres en cave).
    /// </summary>
    private IEnumerator PathfindAndMoveGrid(Vector2Int target, IGridContext gm)
    {
        if (_state.IsCalculating) yield break;
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) { Debug.LogError("[Hero] HeroPathfinder null!"); yield break; }
        }
        _state.BeginCalc("PathfindAndMoveGrid start");
        _pf.BuildBlockedCache();

        // Résoudre la case adjacente si la cible est bloquée (ennemi/mur)
        var dest = gm.IsBlocked(target.x, target.y)
            ? FindAdjacentFreeGrid(target, gm) : target;

        if (!dest.HasValue || dest.Value == _gridPos)
        { _state.EndCalc("PathfindAndMoveGrid no dest"); yield break; }

        yield return null;

        // A* sur la cave — accepte cases non révélées comme traversables
        var path = RunAStarGrid(_gridPos, dest.Value, gm);
        _state.EndCalc("PathfindAndMoveGrid path computed");

        if (path != null && path.Count > 0)
        {
            yield return StartCoroutine(MoveAlongSegments(BuildSegments(_gridPos, path)));
        }
        else
        {
            EventBus.Publish(new OnNotification
            { Message = "Inaccessible !", Type = NotificationType.Warning });
        }
    }

    /// <summary>S'approcher et révéler sur IGridContext.</summary>
    private IEnumerator ApproachAndRevealGrid(Vector2Int target, IGridContext gm)
    {
        if (_state.IsCalculating) yield break;
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) yield break;
        }
        _state.BeginCalc("ApproachAndRevealGrid start");
        _pf.BuildBlockedCache();

        // Trouver une case adjacente accessible
        var adj = FindAdjacentFreeGrid(target, gm);
        if (!adj.HasValue || adj.Value == _gridPos)
        { _state.EndCalc("ApproachAndRevealGrid no adj"); yield break; }

        // Se déplacer vers la case adjacente
        var path = RunAStarGrid(_gridPos, adj.Value, gm);
        _state.EndCalc("ApproachAndRevealGrid path computed");

        if (path != null && path.Count > 0)
            yield return StartCoroutine(MoveAlongSegments(BuildSegments(_gridPos, path)));

        yield return WaitCache.Get(0.05f);

        // Révéler si adjacent
        int dist = Mathf.Max(Mathf.Abs(target.x - _gridPos.x),
                             Mathf.Abs(target.y - _gridPos.y));
        if (dist <= 1)
        {
            var result = gm.RevealCell(target.x, target.y);
            UndergroundCellView.RefreshFloorNumbers();

            if (result == RevealResult.EnemyHit)
            {
                // Ennemi révélé → EnemyInstance.TriggerCombat se déclenche tout seul
                // via son detection de proximité héros
            }
        }
    }

    /// <summary>A* cave — cases non révélées traversables, murs bloqués via gm.IsBlocked.</summary>
    private List<Vector2Int> RunAStarGrid(Vector2Int start, Vector2Int goal, IGridContext gm)
    {
        var open = new List<HeroANode>(64);
        var closed = new HashSet<Vector2Int>();
        var came = new Dictionary<Vector2Int, Vector2Int>();
        var gScore = new Dictionary<Vector2Int, float>();

        gScore[start] = 0f;
        open.Add(new HeroANode(start, _pf.Heuristic(start, goal)));
        int iter = 0;

        while (open.Count > 0 && iter++ < 1500)
        {
            int bi = 0;
            for (int i = 1; i < open.Count; i++)
                if (open[i].F < open[bi].F) bi = i;
            var cur = open[bi]; open.RemoveAt(bi);

            if (cur.Pos == goal) return _pf.Reconstruct(came, goal, start);
            closed.Add(cur.Pos);

            foreach (var d in _dirs4Cave)
            {
                var n = cur.Pos + d;
                if (!gm.IsInBounds(n.x, n.y)) continue;
                if (closed.Contains(n)) continue;
                if (gm.IsBlocked(n.x, n.y) && n != goal) continue; // mur ou ennemi

                float g = gScore[cur.Pos] + 1f;
                if (!gScore.TryGetValue(n, out float old) || g < old)
                {
                    gScore[n] = g;
                    came[n] = cur.Pos;
                    float f = g + _pf.Heuristic(n, goal);
                    open.Add(new HeroANode(n, f));
                }
            }
        }
        return null;
    }

    private Vector2Int? FindAdjacentFreeGrid(Vector2Int target, IGridContext gm)
    {
        foreach (var d in _dirs4Cave)
        {
            var n = target + d;
            if (!gm.IsInBounds(n.x, n.y)) continue;
            if (!gm.IsBlocked(n.x, n.y)) return n;
        }
        return null;
    }

    private static readonly Vector2Int[] _dirs4Cave =
    {
        Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right
    };

    // =========================================================================
    // Sauvegarde de la POSITION du heros (chantier 6b)
    // =========================================================================
    //
    // ─── POURQUOI ICI, ET PAS AVEC LES STATS ───
    //
    // PlayerStats porte ce que le heros EST (PV, XP, niveau), ce composant porte ou
    // il SE TROUVE. Deux morceaux separes, parce qu ils ne dependent pas des memes
    // choses : les stats ne dependent de rien (rang 0), la position n a de sens
    // qu une fois la grille restauree (rang 20).
    //
    // Sans elle, un chargement ne ressemble pas a un chargement : la grille revient
    // mais le heros reste la ou il etait, souvent sur une case qui n a plus le meme
    // contenu.
    //
    // ─── CE QUI N EST PAS SAUVEGARDE, VOLONTAIREMENT ───
    //
    // Ni la phase de la machine a etats, ni le deplacement en cours, ni les
    // coroutines. Une sauvegarde se fait a l arret — au lit, a un changement de zone,
    // jamais en plein combat (voir le plan du chantier). Restaurer un heros au milieu
    // d un saut ou d une attaque demanderait de rejouer une animation interrompue,
    // pour aucun gain.

    /// <summary>Position du heros, telle qu elle est ecrite dans le fichier.</summary>
    [System.Serializable]
    public class HeroSave
    {
        public int gridX;
        public int gridY;
        public bool hasAppeared;

        /// <summary>
        /// Couche ou se trouvait le heros (GridLayer), ajoutee en 6h1.
        ///
        /// Sans elle, une sauvegarde faite en grotte reposait le heros aux memes
        /// coordonnees sur la SURFACE, parce qu une grotte a la meme largeur et donc
        /// les memes coordonnees — c est-a-dire, le plus souvent, dans une montagne
        /// ou dans le vide.
        ///
        /// La 6h1 ne CHANGE pas de zone : c est le role du morceau world.zone de la
        /// 6h3. Elle refuse simplement de poser le heros sur la mauvaise couche, et
        /// le dit. Une fois la 6h3 en place, la zone sera deja la bonne quand ce
        /// morceau-ci se restaurera (rang 12 avant rang 20) et le refus ne se
        /// declenchera plus.
        /// </summary>
        public int layer = (int)GridLayer.Surface;
    }

    public string SaveId => "hero.position";

    /// <summary>20 : apres le monde, qui doit exister pour que la case ait un sens.</summary>
    public int RestoreOrder => 20;

    public object CaptureState() => new HeroSave
    {
        gridX = _gridPos.x,
        gridY = _gridPos.y,
        hasAppeared = _state != null && _state.HasAppeared,
        layer = (int)ActiveGrid.Layer           // 6h1
    };

    public void RestoreState(SaveState state)
    {
        if (state.IsEmpty) return;

        var d = state.As<HeroSave>();

        // Le heros n etait pas encore apparu quand la partie a ete sauvegardee : ne
        // pas le teleporter sur la case (0,0), le laisser attendre son premier clic.
        if (!d.hasAppeared) return;

        // ─── 6h3 : LA POSE EST DIFFEREE SI BESOIN ───
        //
        // La 6h1 refusait simplement de poser le heros quand la couche ne concordait
        // pas. Elle a maintenant mieux a faire : garder la position de cote et la
        // poser des que la bonne zone est la.
        //
        // Deux raisons, et la seconde est la vraie :
        //
        //   • world.zone (rang 13) bascule de zone avant nous, et il le fait
        //     SYNCHRONEMENT pour la donnee — CaveManager pose IsInCave dans la foulee,
        //     donc ActiveGrid.Layer est deja la bonne quand on arrive ici. Le cas
        //     ordinaire se resout donc tout de suite.
        //
        //   • mais la TRANSITION DE SCENE, elle, est une coroutine. Et en sortie de
        //     grotte, CaveManager.OnReturnToSurface TELEPORTE le heros a la position
        //     du portail quand cette transition s acheve — c est-a-dire APRES nous.
        //     Sans seconde tentative, ce teleport ecraserait la position restauree et
        //     le joueur se retrouverait a l entree de la grotte au lieu de la ou il
        //     avait sauvegarde.
        //
        // D ou la reprise une image apres la fin de transition : elle passe forcement
        // en dernier.
        // 6i : les coupures — combat interrompu, heros deverrouille, arme rangee,
        // survols effaces — ne sont plus faites ici. SaveSystem.Load les applique
        // AVANT d appliquer le moindre morceau, via SaveGuard.ApplyLoadCleanSlate.
        // Un seul endroit, et il passe avant tout le monde : les deux appels que ce
        // fichier portait en 6h3 arrivaient au rang 20, donc apres que la grille
        // avait deja detruit et recree les ennemis.

        _pendingRestore = d;
        ArmPostTransitionRetry();
        TryApplyPendingRestore("restauration");
    }

    // =========================================================================
    // Pose de la position restauree (chantier ⑥ 6h3)
    // =========================================================================

    private HeroSave _pendingRestore;
    private bool _retryArmed;

    private void ArmPostTransitionRetry()
    {
        if (_retryArmed) return;
        _retryArmed = true;
        EventBus.Subscribe<OnZoneTransitionComplete>(OnZoneDoneForRestore);
    }

    private void OnZoneDoneForRestore(OnZoneTransitionComplete e)
    {
        if (_pendingRestore == null) { Disarm(); return; }
        StartCoroutine(ApplyPendingNextFrame());
    }

    private System.Collections.IEnumerator ApplyPendingNextFrame()
    {
        // Une image d attente : c est ce qui garantit de passer APRES les autres
        // abonnes du meme evenement, dont le teleport de sortie de grotte.
        yield return null;
        TryApplyPendingRestore("apres transition de zone");
    }

    private void Disarm()
    {
        if (!_retryArmed) return;
        _retryArmed = false;
        EventBus.Unsubscribe<OnZoneTransitionComplete>(OnZoneDoneForRestore);
    }

    /// <summary>
    /// Pose la position gardee de cote, si la couche concorde enfin. Sans effet
    /// sinon : on reessaiera a la prochaine fin de transition.
    /// </summary>
    private void TryApplyPendingRestore(string origine)
    {
        var d = _pendingRestore;
        if (d == null) return;

        var savedLayer = (GridLayer)d.layer;
        if (savedLayer != ActiveGrid.Layer)
        {
            Debug.Log($"[Save] hero.position : sauvegarde sur la couche {savedLayer}, " +
                      $"couche active {ActiveGrid.Layer}. Position gardee de cote, elle " +
                      $"sera posee des que la zone aura bascule.");
            return;
        }

        var pos = new Vector2Int(d.gridX, d.gridY);

        // Garde-fou : une case hors grille mettrait le heros hors du monde, sans
        // aucun moyen de revenir. Peut arriver avec une sauvegarde faite sur une
        // grille plus grande, ou un fichier modifie a la main.
        var grid = ActiveGrid.Current;
        if (grid != null && !grid.IsInBounds(pos.x, pos.y))
        {
            Debug.LogWarning($"[Save] hero.position : case ({pos.x},{pos.y}) hors de la " +
                             $"grille restauree. Position inchangee.");
            _pendingRestore = null;       // inutile de reessayer : la case n existe pas
            Disarm();
            return;
        }

        SetGridPosition(pos);                 // passe par le point unique (chantier 3c)
        transform.position = GridToWorld(pos);

        // Couper un eventuel deplacement en cours : le heros vient d etre deplace
        // d autorite, une interpolation encore active le ferait glisser vers l ancienne
        // destination.
        // Couper un eventuel deplacement en cours. StopAllCoroutines est brutal, et
        // c est voulu : le heros vient d etre deplace d autorite, donc une
        // interpolation encore vivante le ferait glisser vers l ancienne destination,
        // en ecrivant au passage une position de grille obsolete.
        StopAllCoroutines();
        if (_state != null)
        {
            _state.IsMoving = false;
            _state.HasAppeared = true;        // bascule NotAppeared -> Idle si besoin
        }

        _pendingRestore = null;           // pose : plus rien en attente
        Disarm();

        Debug.Log($"[Save] hero.position restauree : ({pos.x},{pos.y}) sur la couche " +
                  $"{ActiveGrid.Layer} — {origine}.");
    }
}

// ---- Structures ----

public struct HeroMoveSegment
{
    public Vector2Int From, To, SpriteDir;
    public HeroMoveSegment(Vector2Int f, Vector2Int t, Vector2Int d)
    { From = f; To = t; SpriteDir = d; }
}

public struct HeroANode
{
    public Vector2Int Pos;
    public float F;
    public HeroANode(Vector2Int p, float f) { Pos = p; F = f; }

}
