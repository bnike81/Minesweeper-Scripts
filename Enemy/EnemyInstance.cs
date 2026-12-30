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

        // Tier 2 : la barre de vie est un composant dédié sur le même GameObject.
        _healthBar = GetComponent<EnemyHealthBar>();
        if (_healthBar == null) _healthBar = gameObject.AddComponent<EnemyHealthBar>();

        // Tier 2 : le visuel de survol (teinte, label, perception) est un composant dédié.
        _hoverUI = GetComponent<EnemyHoverUI>();
        if (_hoverUI == null) _hoverUI = gameObject.AddComponent<EnemyHoverUI>();
        _hoverUI.Init(this);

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
    // Visible seulement sur sa propre couche (chantier ⑥ 6h1, correctif)
    // =========================================================================
    //
    // ─── LE PROBLEME ───
    //
    // Un ennemi de SURFACE est apparu dans une grotte : visible, mobile, attaquable,
    // et sur une case ou le heros pouvait marcher. Ce dernier point est la preuve
    // qu il n avait aucune case : UndergroundGrid.IsBlocked bloque toute case qui
    // porte un ennemi, donc une case franchissable signifie qu aucune donnee de
    // grotte ne le reclamait. C etait un objet orphelin.
    //
    // ─── POURQUOI IL POUVAIT EXISTER ───
    //
    // Deux faits se combinent :
    //
    //   • Tous les ennemis naissent A LA RACINE de la scene — Instantiate(prefab,
    //     null) dans les vues de surface, sans parent dans la vue de grotte. Aucun
    //     n est donc masque par la desactivation d une racine de zone.
    //
    //   • SceneLoader masque les ennemis d UNE SEULE passe, au moment de la
    //     transition (HideType<EnemyInstance>). C est un instantane : tout ennemi
    //     cree APRES y echappe, pour toujours.
    //
    // Un ennemi de surface cree pendant la visite d une grotte n est donc jamais
    // masque — et comme la scene active est alors celle du sous-sol, il y nait et
    // s y affiche.
    //
    // ─── POURQUOI ON NE CORRIGE PAS LE DECLENCHEUR ───
    //
    // Parce qu il y en aura d autres. Le defaut n est pas qu un chemin precis ait
    // rafraichi une vue de surface au mauvais moment : c est que la visibilite d un
    // ennemi dependait d un instantane pris par quelqu un d autre, a un instant
    // donne. Un ennemi sait sur quelle couche il vit depuis la 6h1 ; il peut donc
    // repondre lui-meme, et a tout moment, de sa propre visibilite.
    //
    // ─── L ARENE ET LE PLATEAU NE SONT PAS GERES ICI ───
    //
    // Leur couche ne correspond a aucune ZoneScene : l arene se superpose a la
    // surface. On ne touche donc jamais a leurs ennemis — ils gardent exactement le
    // comportement qu ils ont aujourd hui.

    private static bool _zoneHookInstalled;

    /// <summary>
    /// Un SEUL abonnement, statique, pour tous les ennemis. Il ne peut pas vivre
    /// dans OnEnable/OnDisable : un ennemi qui se desactive lui-meme s y
    /// desabonnerait, et plus rien ne pourrait le faire revenir.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallZoneHook()
    {
        if (_zoneHookInstalled) return;
        _zoneHookInstalled = true;
        EventBus.Subscribe<OnZoneTransitionComplete>(_ =>
        {
            RefreshLayerVisibilityAll();

            // 6h3 correctif : un changement de zone fait aussi changer le monde sous
            // un curseur qui n a pas bouge. Sans ca, le rayon de perception d un
            // ennemi survole au moment du depart restait affiche dans la zone
            // suivante — ou l ennemi n est meme plus la.
            ResetAllHoverVisuals();
        });
    }

    /// <summary>Couche de la zone actuellement AFFICHEE.</summary>
    private static GridLayer DisplayedLayer()
    {
        var sl = SceneLoader.Instance;
        if (sl == null) return GridLayer.Surface;

        switch (sl.CurrentZone)
        {
            case SceneLoader.ZoneScene.Underground: return GridLayer.Underground;
            case SceneLoader.ZoneScene.Indoor: return GridLayer.Indoor;
            default: return GridLayer.Surface;
        }
    }

    /// <summary>
    /// Remet chaque ennemi dans l etat que sa couche impose. Appele a la fin de
    /// chaque transition de zone — donc APRES que SceneLoader a restaure ses objets
    /// masques, puisqu il publie l evenement en dernier. C est volontaire : cette
    /// passe a le dernier mot.
    /// </summary>
    public static void RefreshLayerVisibilityAll()
    {
        for (int i = 0; i < All.Count; i++)
        {
            var e = All[i];
            if (e == null) continue;
            e.ApplyLayerVisibility();
        }
    }

    private static readonly HashSet<string> _strayWarned = new HashSet<string>();

    private void ApplyLayerVisibility()
    {
        if (_isDespawned || _isDead) return;

        // Couches sans ZoneScene correspondante : on n y touche pas.
        if (_layer != GridLayer.Surface &&
            _layer != GridLayer.Indoor &&
            _layer != GridLayer.Underground) return;

        var shown = DisplayedLayer();
        bool show = _layer == shown;

        if (gameObject == null || gameObject.activeSelf == show) return;

        if (!show)
        {
            // Un ennemi qu on masque ALORS QU IL VIENT DE NAITRE est l anomalie
            // elle-meme : on la nomme, une fois par couple couche/type, pour que le
            // chemin fautif soit identifiable s il se reproduit.
            string key = _layer + ":" + _enemyType;
            if (_strayWarned.Add(key))
                Debug.LogWarning(
                    $"[EnemyInstance] {Enemy} est sur la couche {_layer} alors que la zone " +
                    $"affichee est {shown} — masque. S il vient d apparaitre en pleine " +
                    $"visite d une autre zone, c est qu une vue de {_layer} s est " +
                    $"rafraichie au mauvais moment. (Message unique pour ce type.)");
        }

        gameObject.SetActive(show);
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
            if (e._isDead || e._isDespawned) continue;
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

    // ─── Points de vie, pour la sauvegarde (chantier 6d) ─────────────────────
    //
    // Exposes en lecture seule : la seule facon de les faire baisser reste de
    // frapper l ennemi. RestoreSavedHealth est la porte reservee a la sauvegarde,
    // comme Cell.RestoreSavedState.

    /// <summary>Points de vie actuels, en DEMI-coeurs.</summary>
    public int CurrentHalves => _currentHalves;

    /// <summary>Points de vie maximum, en DEMI-coeurs.</summary>
    public int MaxHalves => _maxHalves;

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
    public void RestoreSavedHealth(int halves)
    {
        if (_maxHalves <= 0) return;                  // pas encore initialise
        _currentHalves = Mathf.Clamp(halves, 1, _maxHalves);
        _healthBar.Refresh(_currentHalves, _maxHalves);
    }
    public bool IsAnimating { get => _isAnimating; set => _isAnimating = value; }
    public bool IsAttacking => _isAttacking;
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

    // ── Parade (2b) : posé par EnemyAttack() quand le coup est paré ; consommé par
    //    EnemyAnimator à la FIN de l'animation d'attaque (anim NON coupée) pour jouer le recul. ──
    private bool _parried = false;
    public bool ConsumeParried() { bool p = _parried; _parried = false; return p; }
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

    // Barre de vie — composant dédié (extrait en Tier 2). EnemyInstance ne garde que
    // la référence et lui délègue l'affichage ; les PV restent ici (son identité = stats).
    private EnemyHealthBar _healthBar;

    // Visuel de survol (teinte, label, perception) — composant dédié (Tier 2 étape 2).
    private EnemyHoverUI _hoverUI;
    public EnemyHoverUI HoverUI => _hoverUI;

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

        _maxHalves = EnemyStats.MaxHPHearts(enemyRef) * 2;   // coeurs -> demis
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

        _healthBar.Setup(_maxHalves);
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
            StartCoroutine(FallbackAttackDelay());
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
        ApplyLayerVisibility();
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

        // 6k1c : _isDead ci-dessus, c est la mort de l ENNEMI. Celle du HEROS
        // n etait testee nulle part ici — d ou, sur un cadavre : « Trop loin ! »
        // a plus de deux cases, et un IsUILocked pose pour rien a une case.
        if (HeroState.HeroIsDead) return;   // 6k1c : un mort ne reagit a rien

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
            var data = EnemyStats.DataOf(Enemy);   // 4d : resolution identifiant d abord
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
        var hcFace = HeroCombat.Instance;
        if (hero != null && hcFace != null)
        {
            // Règle unique : le héros regarde VERS l'ennemi (ou en miroir s'ils sont alignés
            // verticalement). Remplace l'ancien transform.x > hero.x (qui forçait la droite au
            // cas aligné, même sens que l'ennemi).
            hcFace.FaceEnemy(this);
            hero.SetIdleFacing(hcFace.FaceDroite);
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

        // ─── Parade (2b-alpha) : l'ARME EN MAIN decide. Epee/dague → PARADE.
        //     Arc/javelot → pas encore branche (2b-beta : esquive). ───
        // A l'impact, si une arme melee est en main, on demande au TurnManager si le
        // joueur a clique droit dans la fenetre de PARADE juste avant. Si oui : degats
        // ANNULES (pas de flinch), on joue l'anim de parade (corps + arme), un eclat
        // provisoire, et l'ennemi est desequilibre (il coupe son lunge et recule).
        var tmReact = TurnManager.Instance;
        var hcReact = HeroCombat.Instance;
        if (tmReact != null && hcReact != null && hcReact.CurrentWeapon == HeroWeapon.Sword)
        {
            if (tmReact.ConsumeReaction(tmReact.ParadeWindowSeconds))
            {
                var heroT = HeroController.Instance;

                // Dégâts annulés + anim de parade du héros. L'animation d'ATTAQUE de l'ennemi se
                // joue jusqu'au bout (non coupée) ; le RECUL (déséquilibre) est joué par
                // EnemyAnimator APRÈS la fin du lunge (via ConsumeParried).
                _parried = true;
                hcReact.PlayParry(this);  // anim heros (corps + calque arme) — FACE à l'attaquant

                Vector3 contact = heroT != null
                    ? (transform.position + heroT.transform.position) * 0.5f
                    : transform.position;
                ParrySpark.Spawn(contact);         // eclat provisoire (sans asset)

                EventBus.Publish(new OnNotification
                {
                    Message = "Héros pare — " + GetEnemyName(),
                    Type = NotificationType.Damage
                });

                Debug.Log("<color=#33DDFF>[Parade]</color> REUSSIE — degats annules");
                return;                            // <-- aucun degat applique
            }
        }

        // ─── Esquive (2b-beta) : ARC en main → ESQUIVE. ───
        // Meme principe que la parade, mais le heros se decale d'une demi-case vers une case
        // valide (pas vers l'attaquant). Si une case existe : degats ANNULES, l'ennemi joue son
        // attaque normalement (il nous rate, pas de recul). Si AUCUNE case n'est dispo : esquive
        // impossible → le coup PORTE (pas de repli parade).
        if (tmReact != null && hcReact != null && hcReact.CurrentWeapon == HeroWeapon.Bow)
        {
            if (tmReact.ConsumeReaction(tmReact.EsquiveWindowSeconds))
            {
                if (hcReact.PlayDodge(transform.position, this))   // transform = position de l'ennemi ; this = attaquant (facing)
                {
                    EventBus.Publish(new OnNotification
                    {
                        Message = "Héros esquive — " + GetEnemyName(),
                        Type = NotificationType.Damage
                    });
                    Debug.Log("<color=#33DDFF>[Esquive]</color> REUSSIE — degats annules");
                    return;                        // <-- aucun degat applique
                }
                // Esquive impossible (aucune case valide) : on NE return PAS → le coup porte.
                Debug.Log("<color=#FF8833>[Esquive]</color> IMPOSSIBLE (aucune case) — le coup porte");
            }
        }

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
        _healthBar.ShowFlash(_currentHalves, _maxHalves);   // cœurs visibles un court instant au dégât, puis cachés (sauf hover)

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

    public void OnPointerEnter(PointerEventData e)
    {
        if (_isDead) return;
        _hoverUI.OnHoverEnter();
        // La barre de vie en cœurs n est visible qu au survol (et au flash de dégât).
        _healthBar.SetHovered(true, _currentHalves, _maxHalves);
    }

    public void OnPointerExit(PointerEventData e) => ResetHoverVisuals();

    /// <summary>
    /// Remet cet ennemi dans son apparence « pas survole » : teinte d origine, pas
    /// d etiquette, pas de rayon de perception, pas de barre de vie.
    ///
    /// ─── POURQUOI CE N EST PLUS SEULEMENT DANS OnPointerExit (6h3, correctif) ───
    ///
    /// Le rayon de perception restait affiche apres un chargement. La raison est
    /// mecanique : les overlays sont crees SANS PARENT, a la racine de la scene — ils
    /// ne disparaissent donc pas quand l ennemi se desactive — et seul OnPointerExit
    /// les retire. Or Unity n envoie pas OnPointerExit quand le monde change SOUS le
    /// curseur : la souris n a pas bouge, donc pour Unity rien n est sorti.
    ///
    /// C est la meme famille de pieges que les ennemis crees a la racine de la scene
    /// (6h1 correctif) : un visuel qui ne tient qu a un evenement finit par survivre
    /// a ce qu il decrivait. Le chargement remet donc l apparence a plat lui-meme.
    ///
    /// Apres cet appel, le survol reprend normalement des que le joueur bouge la
    /// souris — OnPointerEnter se redeclenchera de lui-meme.
    /// </summary>
    public void ResetHoverVisuals()
    {
        _hoverUI.ResetVisuals();
        _healthBar.SetHovered(false, _currentHalves, _maxHalves);
    }

    /// <summary>
    /// Remet TOUS les ennemis dans leur apparence « pas survole ». Appele au
    /// chargement d une sauvegarde et a chaque fin de transition de zone, les deux
    /// moments ou le monde change sous un curseur qui n a pas bouge.
    /// </summary>
    public static int ResetAllHoverVisuals()
    {
        int n = 0;
        for (int i = 0; i < All.Count; i++)
        {
            var e = All[i];
            if (e == null) continue;
            e.ResetHoverVisuals();
            n++;
        }

        // 6h3 correctif 2 : et le filet. La boucle ci-dessus ne voit que les ennemis
        // encore vivants ; au chargement, celui qu on survolait a souvent deja ete
        // detruit par la reconciliation de la grille, et ses overlays n appartiennent
        // plus a personne. Celui-ci les atteint quand meme.
        EnemyHoverUI.DestroyAllPerceptionOverlays();

        return n;
    }

    // =========================================================================
    // Donnees par type
    // =========================================================================

    // ─── CHANTIER ④ 4b : LES QUATRE TABLES DE REPLI ONT DISPARU D ICI ─────────
    //
    // Chacune de ces methodes portait son propre « switch » de valeurs en dur,
    // consulte quand EnemyDatabase n avait pas l entree. Quatre tables, et elles ne
    // s accordaient pas entre elles : celle des PV ignorait Araignee, Chauve-souris
    // et les Gobelins (« _ => 2 »), celle des degats ignorait Loup, Mercenaire et
    // les Bandits (« _ => 1 »). Un ennemi absent de l asset recevait donc des
    // valeurs fausses EN SILENCE, et differentes selon la question posee.
    //
    // Tout est maintenant dans EnemyDefaults — une seule table — et resolu par
    // EnemyStats, seul arbitre du « asset d abord, defaut ensuite », qui previent en
    // console quand il sert un defaut.
    //
    // Les valeurs sont reproduites au chiffre pres : rien ne change en jeu.

    // GetMaxHP(CellContent) supprime en 4d : son unique appelant (Initialize) passe
    // desormais EnemyStats.MaxHPHearts(enemyRef) directement, pour que l identifiant
    // soit pris en compte des la construction de l ennemi.

    /// <summary>Degats d attaque en COEURS — l unite du TIR. Voir EnemyStats.</summary>
    private int GetAttackDamage() => EnemyStats.AttackHearts(Enemy);

    /// <summary>Degats d attaque en DEMI-COEURS — l unite de la MELEE. Voir EnemyStats.</summary>
    private int GetAttackHalfHearts() => EnemyStats.AttackHalfHearts(Enemy);

    /// <summary>Formate des demi-coeurs en coeurs lisibles : 1→"0.5", 2→"1", 3→"1.5".</summary>
    private static string FormatHearts(int halves)
    {
        return (halves / 2f).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>XP gagnee en TUANT cet ennemi. Distincte de l XP de decouverte.</summary>
    private int GetXPValue() => EnemyStats.XpOnKill(Enemy);

    private string GetEnemyName() => EnemyStats.DisplayName(Enemy);
}
