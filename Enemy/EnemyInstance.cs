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
public class EnemyInstance : MonoBehaviour
{
    // R4b : les gestionnaires de pointeur (clic/survol) sont portés par le composant
    // dédié EnemyClickAndHover (sur le même GameObject). EnemyInstance n'implémente
    // donc plus IPointer*Handler — sinon Unity appellerait les deux.
    // Registre statique — remplace FindObjectsOfType<EnemyInstance>()
    public static readonly System.Collections.Generic.List<EnemyInstance> All
        = new System.Collections.Generic.List<EnemyInstance>();

    private void Awake()
    {
        if (!All.Contains(this)) All.Add(this);

        // Tier 2 : la barre de vie est un composant dédié sur le même GameObject.
        _healthBar = GetComponent<EnemyHealthBar>();
        if (_healthBar == null) _healthBar = gameObject.AddComponent<EnemyHealthBar>();

        // Tier 2 : le visuel de survol (teinte, label, perception) est un composant dédié.
        _hoverUI = GetComponent<EnemyHoverUI>();
        if (_hoverUI == null) _hoverUI = gameObject.AddComponent<EnemyHoverUI>();
        _hoverUI.Init(this);

        // R4a : la visibilité de couche est un composant dédié (EnemyVisibility),
        // auto-ajouté sur le même GameObject comme la barre de vie / le survol.
        _visibility = GetComponent<EnemyVisibility>();
        if (_visibility == null) _visibility = gameObject.AddComponent<EnemyVisibility>();
        _visibility.Init(this);

        // R4b : le clic joueur + le survol sont un composant dédié (EnemyClickAndHover),
        // auto-ajouté de même. Il implémente IPointer*Handler à la place du cœur.
        _clickHover = GetComponent<EnemyClickAndHover>();
        if (_clickHover == null) _clickHover = gameObject.AddComponent<EnemyClickAndHover>();
        _clickHover.Init(this);

        // R4c : les PV, le combat et la mort sont un composant dédié (EnemyHealth),
        // auto-ajouté de même. Le cœur ne garde que des façades qui lui délèguent.
        _health = GetComponent<EnemyHealth>();
        if (_health == null) _health = gameObject.AddComponent<EnemyHealth>();
        _health.Init(this);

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
    private void OnDestroy()
    {
        All.Remove(this);
        _isDespawned = true;

        // 6h3 correctif 2 : un ennemi emporte ses overlays de perception (sans quoi tuer
        // un ennemi pendant qu on le survole laissait son rayon rouge affiche).
        if (_hoverUI != null) _hoverUI.HidePerception();
    }

    // =========================================================================
    // Depeuplement (chantier ⑥ 6f)
    // =========================================================================

    private bool _isDespawned;

    /// <summary>
    /// Cet ennemi est-il en train de disparaitre ? VRAI des l appel a DespawnNow,
    /// sans attendre la fin de l image.
    ///
    /// ─── POURQUOI CE DRAPEAU EXISTE ───
    ///
    /// Unity DIFFERE Destroy a la fin de l image. Entre l appel et cette fin, la
    /// reference n est pas encore « fausse-nulle » : tout code qui teste
    /// « != null » voit encore un ennemi bien vivant. Les vues de case s en servent
    /// pour ne pas creer de doublon ; elles refusaient donc de recreer un ennemi
    /// qu on venait tout juste de detruire, et la case restait occupee par la donnee
    /// sans personne dessus. C est le bug de la 6e.
    ///
    /// Une reference qui se sait condamnee ferme le trou sans rien devoir a l ordre
    /// des appels.
    /// </summary>
    public bool IsDespawned => _isDespawned;

    /// <summary>
    /// Retire cet ennemi du jeu MAINTENANT : il quitte EnemyInstance.All et se
    /// declare depeuple dans la foulee, puis l objet est detruit normalement.
    ///
    /// A preferer a Destroy(ei.gameObject) partout ou du code peut relire l etat du
    /// monde dans la MEME image — c est le cas de la restauration de sauvegarde, qui
    /// rafraichit les vues juste apres avoir ajuste les ennemis.
    ///
    /// Ce n est PAS une mort : aucun butin, aucune XP, aucun evenement de combat.
    /// Pour tuer un ennemi, c est Die() qu il faut appeler.
    /// </summary>
    public void DespawnNow()
    {
        if (_isDespawned) return;
        _isDespawned = true;
        All.Remove(this);

        // 6h3 correctif 2 : tout de suite, et pas en fin d image — un depeuplement sert
        // justement a ce que la case soit libre DANS la meme image.
        if (_hoverUI != null) _hoverUI.HidePerception();

        if (gameObject != null) Destroy(gameObject);
    }


    // =========================================================================
    // Une case, un ennemi (chantier ⑥ 6g2)
    // =========================================================================

    /// <summary>
    /// L ennemi vivant qui occupe cette case, ou null. Arbitre UNIQUE de la question
    /// « un ennemi est-il deja ici ? ».
    ///
    /// ─── POURQUOI UN SEUL ENDROIT ───
    ///
    /// Ce balayage existait en QUATRE copies : ForestCellView, BeachCellView,
    /// UnderGroundCellView et EnemyRoamingSystem.FindEnemyInstanceAt. Trois
    /// ignoraient les morts, aucune n ignorait les depeuples, et rien ne garantissait
    /// qu elles restent d accord. Meme lecon que les statistiques d ennemis au
    /// chantier ④ : une question, une reponse, un endroit.
    ///
    /// « Vivant » exclut les morts ET les depeuples : un ennemi detruit reste dans
    /// All jusqu a la fin de l image, et le compter bloquait la recreation legitime.
    /// </summary>
    public static EnemyInstance AliveAt(int x, int y, GridLayer layer, EnemyInstance except = null)
    {
        for (int i = 0; i < All.Count; i++)
        {
            var e = All[i];
            if (e == null || e == except) continue;
            if (e.IsDead || e._isDespawned) continue;
            if (e._layer != layer) continue;        // 6h1 : voir ci-dessous
            if (e._gridX == x && e._gridY == y) return e;
        }
        return null;
    }

    // =========================================================================
    // La couche (chantier ⑥ 6h1)
    // =========================================================================

    private GridLayer _layer = GridLayer.Surface;

    /// <summary>
    /// Couche de jeu sur laquelle vit cet ennemi. Fixee une fois pour toutes a
    /// Initialize : un ennemi ne change jamais de couche — il meurt sur la sienne.
    ///
    /// ─── POURQUOI IL LA FAUT ───
    ///
    /// Une grotte a la MEME largeur que la surface, parce qu elle se dimensionne sur
    /// elle pour que ses portails tombent au bon endroit (cf. l en-tete de
    /// UndergroundGrid). Les coordonnees se recouvrent donc exactement.
    ///
    /// Et quand on descend, SceneLoader.HideType&lt;EnemyInstance&gt;() DESACTIVE les
    /// ennemis de surface — il ne les detruit pas. Ils restent donc dans All pendant
    /// toute la visite.
    ///
    /// Sans la couche, AliveAt(3,7) interrogee par une vue de grotte repondait donc
    /// « occupe » en voyant un ennemi de surface cache trois niveaux plus haut, et
    /// l ennemi de grotte etait refuse. Meme confusion dans le fichier de
    /// sauvegarde, ou une case de grotte et une case de surface portent le meme
    /// couple de coordonnees.
    /// </summary>
    public GridLayer Layer => _layer;

    /// <summary>
    /// Deplace cet ennemi d une case a une autre : LA seule facon de le faire.
    ///
    /// ─── POURQUOI UNE METHODE ET PAS DEUX APPELS ───
    ///
    /// Changer de case demande deux choses — deplacer l objet et deplacer la donnee
    /// de la grille — et l ORDRE n est pas libre. MoveEnemyOnGrid rafraichit les vues
    /// des deux voisinages, et une vue dont la case porte un ennemi demande aussitot
    /// « un ennemi vivant est-il ici ? ». Si l objet n a pas encore reclame la case
    /// d arrivee, la reponse est non et la vue cree un CLONE.
    ///
    /// C est exactement ce qui est arrive en 6g : l ennemi se dupliquait a chaque
    /// deplacement de combat. La ronde portait la meme fenetre depuis toujours, sans
    /// la declencher, parce qu un ennemi en ronde va le plus souvent sur une case
    /// encore cachee — qui ne cree rien.
    ///
    /// L objet reclame donc la case D ABORD, la donnee suit ensuite. Il n existe plus
    /// d instant ou une case revelee porte un ennemi que personne ne reclame.
    ///
    /// Pour un ennemi encore CACHE, il n y a pas d objet a deplacer : l appelant
    /// appelle directement grid.MoveEnemyOnGrid (cf. EnemyRoamingSystem).
    /// </summary>
    public void MoveOnGrid(IGridContext grid, int toX, int toY)
    {
        int fromX = _gridX, fromY = _gridY;
        if (fromX == toX && fromY == toY) return;

        SetGridPosition(toX, toY);                        // l objet reclame la case
        grid?.MoveEnemyOnGrid(fromX, fromY, toX, toY);    // la donnee suit
    }

    // =========================================================================
    // Inspector
    // =========================================================================

    [Header("=== Feedback visuel ===")]
    [SerializeField, Range(0.1f, 2f)] private float _attackDelay = 0.5f;
    // R4c : la valeur reste un champ sérialisé du cœur (réglée par prefab dans
    // l'Inspector) ; EnemyHealth la lit via cette façade.
    public float AttackDelay => _attackDelay;


    // =========================================================================
    // Etat
    // =========================================================================

    private CellContent _enemyType;

    /// <summary>
    /// Identifiant texte de cet ennemi, ou null (chantier ④ 4d). Vide pour les onze
    /// ennemis historiques, qui se designent par leur valeur d enum.
    /// </summary>
    private string _enemyId;
    private int _gridX, _gridY;
    // R4c : les PV (en demi-cœurs) et les drapeaux de vie/combat
    // (_isDead/_isAnimating/_isAttacking) vivent dans EnemyHealth.
    private Vector3 _originalPos;
    private Color _originalColor = Color.white;
    private SpriteRenderer _sr;
    private bool _wolfFacingRight = true;

    // v13 Jour 11 : machine d etat
    private EnemyStateMachine _sm;
    public EnemyStateMachine SM => _sm;
    public EnemyPhase CurrentPhase => _sm != null ? _sm.CurrentPhase : EnemyPhase.NotSpawned;

    // Proprietes publiques
    // R4c : l etat de vie/combat vit dans EnemyHealth. Façade defensive : avant Awake
    // (_health non encore lie), on repond « vivant » — valeur sûre pour le filtre
    // statique All/AliveAt qui lit IsDead.
    public bool IsDead => _health != null && _health.IsDead;

    // ─── Points de vie, pour la sauvegarde (chantier 6d) ─────────────────────
    //
    // Exposes en lecture seule : la seule facon de les faire baisser reste de
    // frapper l ennemi. RestoreSavedHealth est la porte reservee a la sauvegarde,
    // comme Cell.RestoreSavedState.

    /// <summary>Points de vie actuels, en DEMI-coeurs.</summary>
    public int CurrentHalves => _health.CurrentHalves;

    /// <summary>Points de vie maximum, en DEMI-coeurs.</summary>
    public int MaxHalves => _health.MaxHalves;

    /// <summary>
    /// Repose les points de vie tels qu ils ont ete sauvegardes. RESERVE A LA
    /// SAUVEGARDE.
    ///
    /// ─── POURQUOI C EST NECESSAIRE ───
    ///
    /// A la restauration du monde, les vues recreent les ennemis depuis le contenu
    /// des cases, donc par Initialize, donc A PLEINE VIE. Sans ceci, recharger
    /// rendrait toute leur vie aux ennemis qu on venait d entamer — et il suffirait
    /// de sauvegarder avant un combat difficile pour que le rechargement soit une
    /// punition, ou l inverse, un moyen de soigner le heros en gardant ses degats.
    ///
    /// Borne entre 1 et le maximum : un ennemi restaure a 0 serait vivant et sans
    /// vie, un etat que rien dans le jeu ne sait resoudre. Un ennemi mort n est pas
    /// sauvegarde du tout — sa case est vide.
    /// </summary>
    public void RestoreSavedHealth(int halves) => _health.RestoreSavedHealth(halves);
    public bool IsAnimating { get => _health.IsAnimating; set => _health.IsAnimating = value; }
    public bool IsAttacking => _health.IsAttacking;
    public CellContent EnemyType => _enemyType;

    /// <summary>Identifiant texte, ou null. Voir EnemyRef.</summary>
    public string EnemyId => _enemyId;

    /// <summary>
    /// Designation complete de cet ennemi : identifiant s il en a un, valeur d enum
    /// sinon. A passer a EnemyStats, jamais _enemyType seul — sinon un ennemi defini
    /// par identifiant perdrait ses statistiques.
    /// </summary>
    public EnemyRef Enemy => new EnemyRef(_enemyType, _enemyId);
    public int GridX => _gridX;
    public int GridY => _gridY;
    public Vector3 OriginalPos => _originalPos;
    public Color OriginalColor => _originalColor;
    public SpriteRenderer Sprite => _sr;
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
    public int GetDamage() => _health.GetDamage();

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
    public void ReceiveTrapDamage(int halfHearts) => _health.ReceiveTrapDamage(halfHearts);

    // Barre de vie — composant dédié (extrait en Tier 2). EnemyInstance ne garde que
    // la référence ; le survol (R4b) et la santé (R4c) la pilotent.
    private EnemyHealthBar _healthBar;

    // Visuel de survol (teinte, label, perception) — composant dédié (Tier 2 étape 2).
    private EnemyHoverUI _hoverUI;
    public EnemyHoverUI HoverUI => _hoverUI;

    // Visibilité de couche — composant dédié (R4a). Exposé pour que
    // EnemyVisibility.RefreshLayerVisibilityAll puisse le piloter sur chaque ennemi.
    private EnemyVisibility _visibility;
    public EnemyVisibility Visibility => _visibility;

    // Clic + survol — composant dédié (R4b). Exposé pour que
    // EnemyClickAndHover.ResetAllHoverVisuals puisse le piloter sur chaque ennemi.
    private EnemyClickAndHover _clickHover;
    public EnemyClickAndHover ClickHover => _clickHover;

    // Santé / dégâts / combat / mort — composant dédié (R4c). Exposé pour le survol
    // et pour tout code ayant besoin de l etat de vie via les façades du cœur.
    private EnemyHealth _health;
    public EnemyHealth Health => _health;

    // Accès à la barre de vie, partagée entre le survol (R4b) et la santé (R4c).
    public EnemyHealthBar HealthBar => _healthBar;

    // =========================================================================
    // Hover — façade conservée
    // =========================================================================

    /// <summary>
    /// Façade historique : des appelants externes (SaveGuard au chargement) et le hook
    /// de zone (EnemyVisibility) appellent EnemyInstance.ResetAllHoverVisuals. La logique
    /// vit maintenant dans EnemyClickAndHover (R4b) ; on y délègue sans rien changer.
    /// </summary>
    public static int ResetAllHoverVisuals() => EnemyClickAndHover.ResetAllHoverVisuals();

    // =========================================================================
    // Init
    // =========================================================================

    /// <summary>
    /// Prepare cet ennemi. Le parametre est un EnemyRef, mais la conversion
    /// implicite depuis CellContent fait que les appels existants
    /// — Initialize(_cell.Content, x, y) — compilent et se comportent a l identique.
    /// La sous-etape 4e les fera passer _cell.Enemy pour transporter l identifiant.
    /// </summary>
    /// <param name="layer">
    /// Couche de cet ennemi. Les vues passent la couche de LEUR grille, qui est la
    /// seule reponse juste : une vue de surface peut se rafraichir alors que le
    /// joueur est en grotte, et la couche ACTIVE serait alors fausse pour elle.
    /// Laisse a null, on retombe sur ActiveGrid.Layer — ce qui convient aux
    /// appelants qui travaillent forcement sur la zone active, comme
    /// ArenaEnemyPlacer.
    /// </param>
    public void Initialize(EnemyRef enemyRef, int gridX = -1, int gridY = -1,
                           GridLayer? layer = null)
    {
        _layer = layer ?? ActiveGrid.Layer;

        _enemyType = enemyRef.Type;
        _enemyId = enemyRef.Id;
        _gridX = gridX;
        _gridY = gridY;

        // ─── 6g2 : UN DOUBLON REFUSE DE NAITRE ───
        //
        // Une case ne porte qu un ennemi. Jusqu ici cette regle n etait tenue que par
        // les gardes anti-doublon des vues, qui demandent « un ennemi vivant est-il
        // ici ? » — et cette question se posait avant que l ennemi qui se deplace ait
        // mis a jour ses coordonnees. Dans cette fenetre, la reponse etait « non » et
        // un clone naissait. Les vues sont corrigees, mais la regle ne doit pas
        // dependre de l ordre des appels : elle est desormais tenue ICI, au seul
        // endroit par lequel passent TOUS les chemins de creation (CellView,
        // ForestCellView, BeachCellView, UnderGroundCellView, ArenaEnemyPlacer).
        //
        // Un ennemi qui se decouvre en trop se retire lui-meme et le dit. La vue qui
        // l a cree garde une reference depeuplee, que sa propre garde relachera au
        // rafraichissement suivant — elle retrouvera alors l ennemi legitime.
        if (gridX >= 0 && gridY >= 0)
        {
            var occupant = AliveAt(gridX, gridY, _layer, this);   // 6h1 : sur SA couche
            if (occupant != null)
            {
                Debug.LogWarning(
                    $"[EnemyInstance] Doublon refuse en ({gridX},{gridY}) couche {_layer} : " +
                    $"{enemyRef} — la case est deja tenue par {occupant.Enemy}.");
                DespawnNow();
                return;
            }
        }

        // R4c : PV initialisés par le composant santé (max = cœurs×2, courant = max,
        // et barre de vie configurée).
        _health.Setup(enemyRef);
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

        _hoverUI.CreateLabel();
        _hoverUI.HideLabel();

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
            _health.BeginFallbackAttackDelay();
        }
        // v13 Jour 11 : passage NotSpawned → Idle apres init
        if (_sm != null) _sm.TryTransitionTo(EnemyPhase.Idle, "EnemyInstance.Setup");

        // 6h1 correctif : DERNIERE ligne de l initialisation. Un ennemi qui naît sur
        // une couche qui n est pas affichee se masque tout seul, au lieu d attendre
        // un masquage de zone qui ne viendra jamais — l instantane de SceneLoader
        // est deja passe. Il reviendra a la prochaine transition vers sa couche.
        //
        // Placee en dernier a dessein : tout le reste de l objet est en place quand
        // il se desactive, donc rien n est a moitie construit s il revient.
        _visibility.ApplyLayerVisibility();
    }

    // =========================================================================
    // Façades santé / combat (R4c) — l implementation vit dans EnemyHealth.
    // Conservées car appelées depuis l exterieur (HeroCombat, tir a distance,
    // pieges, TurnManager, SaveSystem). Zero recablage pour les appelants.
    // =========================================================================

    /// <summary>Attaque du héros en CŒURS entiers (mêlée). Convertie en demi-cœurs.</summary>
    public void ReceiveAttack(int hearts) => _health.ReceiveAttack(hearts);

    /// <summary>Attaque du héros en DEMI-CŒURS (flèche/javelot).</summary>
    public void ReceiveAttackHalfHearts(int halfHearts) => _health.ReceiveAttackHalfHearts(halfHearts);

    /// <summary>Tir à distance du héros (gère l enquête hors perception).</summary>
    public void ReceiveRangedAttack(int halfHearts, Vector2Int shotOrigin)
        => _health.ReceiveRangedAttack(halfHearts, shotOrigin);

    /// <summary>Déclenche l attaque de cet ennemi sur le héros (appelé par TurnManager).</summary>
    public void EnemyAttackDamage() => _health.EnemyAttackDamage();

    // -------------------------------------------------------------------------
    // Service pour EnemyHealth.Die : nettoyer le piège éventuel au moment de la mort.
    // Le bloc piège reste au cœur (hors périmètre R4c) ; seul ce point d entrée est
    // exposé pour que la santé n ait pas à connaître le détail du piège.
    // -------------------------------------------------------------------------
    public void ClearActiveTrapOnDeath()
    {
        if (_activeTrap != null) { _activeTrap.Remove(); _activeTrap = null; }
    }
}
