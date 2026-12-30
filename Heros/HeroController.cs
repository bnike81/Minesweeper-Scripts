using UnityEngine;
using System.Collections;
using System.Collections.Generic;
// R1e : using UnityEngine.EventSystems / UnityEngine.InputSystem retires —
// IsOverUI (EventSystems) et Update/_mouse (InputSystem) sont partis sur HeroInputRouter.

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

    // R1a : les sprites (idle + course) et la cadence d'animation vivent
    // desormais sur le composant HeroSpriteAnimator. HeroController ne garde
    // que le mouvement ; il delegue tout l'affichage de sprite a l'animateur
    // via la facade publique (SetIdleSprite / SetIdleFacing / LastDir).

    [Header("=== Mouvement ===")]
    // R1b : _moveSpeed reste au coordinateur (lu par le mover ET par la boucle
    // d'approche inline de ApproachAndReveal). Expose via la propriete MoveSpeed.
    [SerializeField, Range(1f, 12f)] private float _moveSpeed = 5f;

    // R1b : _debugPath est parti sur HeroMover (seul NavigateLoop l'utilisait).

    // -------------------------------------------------------------------------
    // Etat
    // -------------------------------------------------------------------------

    // R1b : _moveSegments (buffer de segments) est parti sur HeroMover.
    private static readonly Collider2D[] _physicsBuffer = new Collider2D[32];

    private SpriteRenderer _sr;              // R1a : garde uniquement pour la visibilite (_sr.enabled)
    private HeroSpriteAnimator _anim;        // R1a : proprietaire des sprites et de l'animation
    private HeroMover _mover;                // R1b : moteur de deplacement (navigation + mouvement fluide)
    private HeroRevealer _revealer;          // R1c : approche + revelation surface (ApproachAndReveal)
    private HeroAttackRouter _attackRouter;  // R1d : deplacement-vers-attaque (MoveToAndAttack)
    private HeroInputRouter _inputRouter;    // R1e : routage des clics (Update)
    private Vector2Int _gridPos;
    private float _cellStep = GridGeometry.CellStep;
    /// <summary>True pendant MoveToAndAttack — supprime OnHeroActionComplete du deplacement.</summary>
    private bool _suppressActionComplete = false;
    // R1e : _mouse et _cam sont partis sur HeroInputRouter (uniques a l'input).
    private HeroState _state;
    private HeroPathfinder _pf;

    // -------------------------------------------------------------------------
    // Proprietes publiques
    // -------------------------------------------------------------------------

    public Vector2Int GridPosition => _gridPos;
    public Vector2Int LastDir => _anim != null ? _anim.LastDir : Vector2Int.down;
    public float MoveSpeed => _moveSpeed;            // R1b : lu par HeroMover
    public float CellStep => _cellStep;              // R1e : lu par HeroInputRouter (HasEnemyAt)
    // R1c : etats partages, exposes pour HeroRevealer (poses dans ApproachAndReveal,
    // lus/ecrits aussi par le coordinateur : NotifyArrivalAfterMove, Update, TeleportToCave).
    public bool SuppressActionComplete { get => _suppressActionComplete; set => _suppressActionComplete = value; }
    public IHeroTrap ActiveTrap { get => _activeTrap; set => _activeTrap = value; }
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

        // P1 : VIGILANCE TEMPS RÉEL — à chaque case traversée, on recalcule la perception
        // (qui me voit maintenant) et la couleur de l'indicateur, indépendamment des tours.
        TurnManager.Instance?.OnHeroCellChanged();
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
        StopHeroCoroutines();                            // R1d : coupe aussi mover/revealer/attack
        SetIdleSprite();
    }

    /// <summary>
    /// R1d : coupe TOUTES les coroutines du heros, composants extraits compris.
    /// Depuis le refactor, les coroutines de deplacement, de revelation et de
    /// deplacement-vers-attaque ne tournent plus sur HeroController mais sur
    /// HeroMover / HeroRevealer / HeroAttackRouter. Un StopAllCoroutines() nu ne
    /// les stoppait donc plus — une interpolation encore vivante faisait glisser
    /// le heros vers l ancienne destination apres un teleport (bug de sortie
    /// d interieur). On coupe chaque composant explicitement.
    /// </summary>
    private void StopHeroCoroutines()
    {
        StopAllCoroutines();
        _mover?.StopAllCoroutines();
        _revealer?.StopAllCoroutines();
        _attackRouter?.StopAllCoroutines();
        _inputRouter?.StopAllCoroutines();           // R1e : Update demarre les coroutines ici

        // Un saut en cours (entree/sortie de zone pendant le saut sur un portail) doit
        // etre ANNULE proprement : sa coroutine vit sur HeroJump, pas ici, et si on la
        // laissait coupee a mi-vol, IsJumping resterait vrai => IsBlocked vrai =>
        // CanMove faux => heros fige apres le teleport. CancelJump refait la fin du
        // saut (IsJumping=false, deverrouille, Idle).
        HeroJump.Instance?.CancelJump();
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
        StartCoroutine(_revealer.ApproachAndReveal(_gridPos, target, gm));
    }

    // =========================================================================
    // A (portails) : APPROCHE PUIS TRANSITION — le heros MARCHE jusqu'a la case
    // d'entree AVANT d'entrer (grotte / interieur), au lieu de transiter au clic.
    // Appele par CaveEntranceTrigger / BuildingDoorTrigger. La transition ne se
    // declenche QUE si le heros atteint reellement la case d'entree.
    // =========================================================================

    public void ApproachThenEnterCave(int gx, int gy)
        => StartCoroutine(ApproachThenTransition(gx, gy,
            () => CaveManager.Instance?.EnterCave(gx, gy)));

    public void ApproachThenEnterBuilding(int gx, int gy)
        => StartCoroutine(ApproachThenTransition(gx, gy,
            () => IndoorManager.Instance?.EnterBuilding(gx, gy)));

    private System.Collections.IEnumerator ApproachThenTransition(
        int gx, int gy, System.Action transition)
    {
        // Cheat dev : transition instantanee, sans deplacement.
        if (GameModeConfig.Instance?.CheatInstantPortals == true) { transition?.Invoke(); yield break; }
        if (_state == null || !_state.CanMove) yield break;
        var gm = ActiveGrid.Current;
        if (gm == null) { transition?.Invoke(); yield break; }

        var portal = new Vector2Int(gx, gy);
        _pf.BuildBlockedCache();

        // Case ou se tenir pour entrer : le portail s'il est praticable, sinon la case
        // libre la plus proche (entree de grotte sur une face de montagne = bloquee).
        var target = _pf.IsBlocked(portal, gm, _gridPos)
            ? _pf.FindNearestFree(portal, _gridPos, gm)
            : portal;

        if (_gridPos == target) { transition?.Invoke(); yield break; }   // deja sur place

        _state.CollectOnArrival = false;
        yield return StartCoroutine(_mover.PathfindAndMove(_gridPos, target, gm));

        // Transition UNIQUEMENT si le heros a reellement atteint la case d'entree.
        if (_gridPos == target)
            transition?.Invoke();
        else
            EventBus.Publish(new OnNotification
            { Message = "Impossible d'atteindre l'entree !", Type = NotificationType.Warning });
    }

    // =========================================================================
    // A (portails) — SORTIE : meme pattern, mais sur la grille ACTIVE interieur/
    // grotte (PathfindAndMoveGrid). Le heros MARCHE jusqu'a la case porte/portail
    // AVANT que la transition de grille se fasse. Exit* sont idempotents, donc le
    // OnTriggerEnter2D de l'interieur (marche-sur-porte) reste sans danger.
    // =========================================================================

    public void ApproachThenExitBuilding(int doorX, int doorY)
        => StartCoroutine(ApproachThenExit(doorX, doorY,
            () => IndoorManager.Instance?.ExitBuilding(doorX, doorY)));

    public void ApproachThenExitCave(int portalX, int portalY)
        => StartCoroutine(ApproachThenExit(portalX, portalY,
            () => CaveManager.Instance?.ExitCave(portalX, portalY)));

    private System.Collections.IEnumerator ApproachThenExit(
        int gx, int gy, System.Action exit)
    {
        // Cheat dev : sortie instantanee, sans deplacement.
        if (GameModeConfig.Instance?.CheatInstantPortals == true) { exit?.Invoke(); yield break; }
        if (_state == null || !_state.CanMove) yield break;
        var gm = ActiveGrid.Current;
        if (gm == null) { exit?.Invoke(); yield break; }

        var door = new Vector2Int(gx, gy);
        if (_gridPos == door) { exit?.Invoke(); yield break; }   // deja sur la porte/portail

        _state.CollectOnArrival = false;
        // La case porte/portail est PRATICABLE pour le deplacement (indoor = sol ; portail de
        // grotte = ouverture exemptee dans UndergroundGrid.IsBlocked), donc on la vise
        // DIRECTEMENT : le heros marche DESSUS, puis la transition se fait a l'arrivee.
        yield return StartCoroutine(_mover.PathfindAndMoveGrid(door, gm));

        // Sortie UNIQUEMENT si le heros a reellement atteint la case porte/portail.
        if (_gridPos == door) exit?.Invoke();
    }

    // ── Grille active ─────────────────────────────────────────────────────────
    private IGridContext GetActiveGrid() => ActiveGrid.Current;

    // R1a : facade — on garde l'API publique intacte (SetIdleFacing / SetIdleSprite
    // sont appeles depuis HeroCombat, EnemyInstance, CombatArena, ItemPickUpUI...).
    // La logique (choix du sprite, garde "mort", direction) vit dans HeroSpriteAnimator.
    public void SetIdleFacing(bool faceRight) => _anim?.SetIdleFacing(faceRight);

    public void SetIdleSprite() => _anim?.SetIdle();

    /// <summary>
    /// Oriente le héros VERS un ennemi pour l'IDLE, en 4 directions (haut/bas/gauche/droite) :
    /// pose _lastDir de l'animateur (sprite idle front/back/right/left) ET le facing de combat
    /// gauche/droite (miroir si aligné verticalement, pour les sprites de combat côté). On NE
    /// rafraîchit PAS le sprite ici : l'idle de fin de déplacement l'affichera. Appelé quand une
    /// alerte ennemie se déclenche (entrée en perception) pour que le héros se tourne vers elle.
    /// Comme l'alerte ne se déclenche qu'à l'ENTRÉE en perception et que le déplacement réécrit
    /// _lastDir à chaque case, seule une entrée SUR LA CASE D'ARRIVÉE fait regarder l'ennemi ;
    /// une fuite (déjà perçu) garde l'idle de destination.
    /// </summary>
    /// <summary>Pose l'orientation 4-directions de l'idle (_lastDir de l'animateur) vers une
    /// direction, SANS rafraîchir le sprite : l'idle de fin d'action/déplacement l'affichera.</summary>
    public void SetFacingDir(Vector2Int dir) => _anim?.SetFacing(dir);

    public void FaceEnemyForIdle(EnemyInstance enemy) => HeroCombat.Instance?.FaceEnemy(enemy);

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
        _anim = GetComponent<HeroSpriteAnimator>();          // R1a
        if (_anim == null) Debug.LogError("[Hero] HeroSpriteAnimator manquant sur le GO!");
        _mover = GetComponent<HeroMover>();                  // R1b
        if (_mover == null) Debug.LogError("[Hero] HeroMover manquant sur le GO!");
        _revealer = GetComponent<HeroRevealer>();            // R1c
        if (_revealer == null) Debug.LogError("[Hero] HeroRevealer manquant sur le GO!");
        _attackRouter = GetComponent<HeroAttackRouter>();    // R1d
        if (_attackRouter == null) Debug.LogError("[Hero] HeroAttackRouter manquant sur le GO!");
        _inputRouter = GetComponent<HeroInputRouter>();      // R1e
        if (_inputRouter == null) Debug.LogError("[Hero] HeroInputRouter manquant sur le GO!");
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

    // R1e : Update() (routage des clics) est parti sur HeroInputRouter.

    // =========================================================================
    // DEPLACEMENT VERS CASE REVELEE
    // IGridContext au lieu de GridManager — fonctionne surface ET cave
    // =========================================================================

    // R1b : PathfindAndMove et NavigateLoop (navigation surface) sont partis sur
    // HeroMover. Les appelants passent desormais par _mover.PathfindAndMove(...).

    // =========================================================================
    // APPROCHE + DECOUVERTE (case non revelee)
    // IGridContext au lieu de GridManager
    // =========================================================================

    // R1c : ApproachAndReveal (approche + revelation surface) est partie sur
    // HeroRevealer. Les appelants passent par _revealer.ApproachAndReveal(...).
    // La variante cave ApproachAndRevealGrid reste ci-dessous (son A* inline
    // rejoindra HeroPathfinder en R2).


    // =========================================================================
    // DEPLACEMENT + ATTAQUE (clic ennemi a distance)
    // =========================================================================

    /// <summary>
    /// Deplace le heros vers une case adjacente a l ennemi puis lance l attaque.
    /// Appelee par EnemyInstance.OnPointerClick quand dist > 1.
    /// </summary>
    // R1d : facade — MoveToAndAttack (gardes + approche + attaque) est partie sur
    // HeroAttackRouter. Les appelants externes (EnemyInstance, ArenaAutoCombat)
    // passent toujours par HeroController.Instance.MoveToAndAttack(...).
    public void MoveToAndAttack(EnemyInstance enemy) => _attackRouter?.MoveToAndAttack(enemy);

    // R1d : MoveToAndAttackCoroutine (approche vers case adjacente + attaque)
    // est partie sur HeroAttackRouter.

    // =========================================================================
    // MOUVEMENT FLUIDE
    // =========================================================================

    // R1b : MoveAlongSegments et BuildSegments (moteur de deplacement) sont partis
    // sur HeroMover. En fin de trajet, HeroMover rappelle NotifyArrivalAfterMove
    // ci-dessous, car toute la logique d'arrivee reste au coordinateur.

    /// <summary>
    /// R1b : logique d'arrivee apres un deplacement, appelee par HeroMover a la fin
    /// de MoveAlongSegments. Reste ici car elle touche l'etat du coordinateur :
    /// piege sur la case, collecte, PNJ adjacent, et le signal de fin d'action
    /// (supprime pendant un deplacement+attaque via _suppressActionComplete).
    /// </summary>
    public void NotifyArrivalAfterMove()
    {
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

    // =========================================================================
    // PIEGE
    // =========================================================================

    private IHeroTrap _activeTrap = null;

    // =========================================================================
    // SPRITES
    // =========================================================================

    // R1a/R1b : ApplyRunSprite et GetRunArr vivent dans HeroSpriteAnimator ;
    // DominantDir est parti dans HeroMover avec BuildSegments.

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

    // R1e : HasEnemyAt et IsOverUI (+ ses statics de raycast UI) sont partis sur
    // HeroInputRouter, seul appelant. CheckAdjacentNPC reste ci-dessus (appele par
    // NotifyArrivalAfterMove), avec _cellStep et _physicsBuffer qu'il utilise.


    // =========================================================================
    // GRIDTOWORLD — CORRECTION 2
    // =========================================================================

    public Vector3 GridToWorld(Vector2Int p)             // R1b : public pour HeroMover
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
        StartCoroutine(_mover.PathfindAndMoveGrid(target, grid));   // R2a
    }

    /// <summary>
    /// S'approcher d'une case non révélée et la révéler.
    /// Si révélation = ennemi → EnemyInstance.TriggerCombat au contact.
    /// </summary>
    public void ApproachAndRevealOnGrid(Vector2Int target, IGridContext grid)
    {
        if (_state == null || !_state.CanMove) return;
        _state.CollectOnArrival = false;
        StartCoroutine(_revealer.ApproachAndRevealGrid(target, grid));   // R2a
    }

    // R2a : l A* cave (RunAStarGrid/FindAdjacentFreeGrid/_dirs4Cave) est loge
    // dans HeroPathfinder (RunAStarCave/FindAdjacentFreeCave). Les variantes cave
    // PathfindAndMoveGrid et ApproachAndRevealGrid sont parties sur HeroMover et
    // HeroRevealer ; MoveOnGrid/ApproachAndRevealOnGrid ci-dessus restent en facade.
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
        //
        // 6m-2 : et surtout le RENDRE INVISIBLE. Au chargement d une save auto initiale
        // (prise avant le premier clic) depuis un game over, le heros etait encore
        // visible a sa position de mort, pose sur du brouillard. On le masque donc,
        // comme au tout debut d une aventure : il reapparaitra a son premier clic
        // (OnFirstClick le repositionne et rallume le sprite).
        if (!d.hasAppeared)
        {
            if (_sr != null) _sr.enabled = false;
            return;
        }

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
        StopHeroCoroutines();                            // R1d : couvre mover/revealer/attack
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
