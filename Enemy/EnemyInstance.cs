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

<<<<<<< HEAD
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

=======
>>>>>>> parent of 0273438 (tier 2 terminé plus peaufinage game over, save auto en cours)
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

        // 6h3 correctif 2 : un ennemi emporte ses overlays de perception. Ils sont
        // crees a la racine de la scene et ne survivaient a rien d autre : sans
        // cette ligne, tuer un ennemi pendant qu on le survole laissait son rayon
        // rouge affiche pour le reste de la partie.
        HidePerceptionOverlay();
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

        // 6h3 correctif 2 : tout de suite, et pas en fin d image. OnDestroy les
        // retirerait de toute facon, mais un depeuplement sert justement a ce que
        // la case soit libre DANS la meme image — ses visuels doivent suivre.
        HidePerceptionOverlay();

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

    [Header("=== Label nom ===")]
    [SerializeField] private float _labelOffsetY = 0.6f;
    [SerializeField] private float _labelFontSize = 2f;
    private TMPro.TextMeshPro _nameLabel;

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
<<<<<<< HEAD
    public void RestoreSavedHealth(int halves) => _health.RestoreSavedHealth(halves);
    public bool IsAnimating { get => _health.IsAnimating; set => _health.IsAnimating = value; }
    public bool IsAttacking => _health.IsAttacking;
=======
    public void RestoreSavedHealth(int halves)
    {
        if (_maxHalves <= 0) return;                  // pas encore initialise
        _currentHalves = Mathf.Clamp(halves, 1, _maxHalves);
        RefreshHealthBar();
    }
    public bool IsAnimating { get => _isAnimating; set => _isAnimating = value; }
    public bool IsAttacking => _isAttacking;
>>>>>>> parent of 0273438 (tier 2 terminé plus peaufinage game over, save auto en cours)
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

<<<<<<< HEAD
    // Barre de vie — composant dédié (extrait en Tier 2). EnemyInstance ne garde que
    // la référence ; le survol (R4b) et la santé (R4c) la pilotent.
    private EnemyHealthBar _healthBar;

    // Visuel de survol (teinte, label, perception) — composant dédié (Tier 2 étape 2).
    private EnemyHoverUI _hoverUI;
    public EnemyHoverUI HoverUI => _hoverUI;
=======
    // Barre de vie — cœurs (si sprites assignés dans EnemyDatabase) ou barre legacy sinon
    private SpriteRenderer _healthBarBgRenderer;
    private SpriteRenderer _healthBarFillRenderer;
    private SpriteRenderer[] _heartRenderers;
    private bool _useHearts;
    private Sprite _hFull, _hHalf, _hEmpty;
>>>>>>> parent of 0273438 (tier 2 terminé plus peaufinage game over, save auto en cours)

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

<<<<<<< HEAD
        _hoverUI.CreateLabel();
        _hoverUI.HideLabel();
=======
        SetupHealthBar();
        CreateNameLabel();
        HideLabel();
>>>>>>> parent of 0273438 (tier 2 terminé plus peaufinage game over, save auto en cours)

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
<<<<<<< HEAD
=======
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
>>>>>>> parent of 0273438 (tier 2 terminé plus peaufinage game over, save auto en cours)
        if (_activeTrap != null) { _activeTrap.Remove(); _activeTrap = null; }
    }
<<<<<<< HEAD
=======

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
        if (!_isDead && _sr != null)
            _sr.color = _originalColor;
        HideLabel();
        HidePerceptionOverlay();
        _hovered = false;
        if (_healthFlashCo == null) SetHealthBarVisible(false); // sinon le flash cachera à sa fin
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
        DestroyAllPerceptionOverlays();

        return n;
    }

    /// Affiche un overlay rouge semi-transparent sur les cases dans le rayon de perception
    /// de l ennemi. La FORME depend du comportement (meme regle que l IA, via
    /// EnemyBehaviour.InPerception) : losange Manhattan pour melee/ranged, carre Chebyshev
    /// a coins coupes pour FlyingMelee. Utilise perceptionFogColor de EnemyDatabase.
    private void ShowPerceptionOverlay()
    {
        HidePerceptionOverlay();

        var data = EnemyStats.DataOf(Enemy);   // 4d : resolution identifiant d abord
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
                go.transform.SetParent(PerceptionRoot(), false);   // 6h3 c2 : un proprietaire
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
    // Les overlays de perception ont un proprietaire (chantier ⑥ 6h3, correctif 2)
    // =========================================================================
    //
    // ─── POURQUOI LE PREMIER CORRECTIF N A PAS SUFFI ───
    //
    // Il balayait EnemyInstance.All pour remettre chaque ennemi a plat. Mais au
    // chargement, l ennemi survole est souvent DETRUIT avant : la reconciliation de
    // la grille (rangs 10 et 11) appelle DespawnNow, qui le retire de All puis
    // detruit son objet — et la remise a plat du heros n arrive qu au rang 20.
    //
    // Or les overlays etaient crees SANS PARENT, a la racine de la scene, et suivis
    // par la seule liste privee de leur ennemi. Cette liste meurt avec lui ; les
    // objets, eux, survivent. Plus aucun proprietaire, donc plus rien au monde ne
    // peut les enlever : ni OnPointerExit, qui n a plus d ennemi a qui parler, ni un
    // balayage de All, ou ils ne figurent plus. C est exactement ce « fige » que tu
    // decrivais — et ca fuyait aussi en jeu normal, a chaque ennemi tue pendant
    // qu on le survolait.
    //
    // ─── LA CORRECTION ───
    //
    // Les overlays sont desormais enfants d un conteneur unique qui ne depend
    // d aucun ennemi. Deux consequences : on peut tous les retirer sans savoir qui
    // les a crees, et l ordre des rangs de restauration n a plus d importance.
    //
    // Plus la fermeture a la source : un ennemi detruit emporte les siens, parce que
    // OnDestroy passe maintenant par HidePerceptionOverlay. Le conteneur est le
    // filet ; OnDestroy est la regle.

    private static Transform _perceptionRoot;

    /// <summary>
    /// Le conteneur des overlays de perception, cree a la demande. Transform
    /// d identite : les overlays continuent donc de se positionner en coordonnees
    /// du monde exactement comme avant.
    /// </summary>
    private static Transform PerceptionRoot()
    {
        if (_perceptionRoot != null) return _perceptionRoot;
        _perceptionRoot = new GameObject("PerceptionOverlays").transform;
        return _perceptionRoot;
    }

    /// <summary>
    /// Retire TOUS les overlays de perception, y compris ceux dont l ennemi n existe
    /// plus. C est ce que le chargement d une sauvegarde appelle : il ne peut pas
    /// savoir qui survolait quoi, et il n a pas a le savoir.
    /// </summary>
    public static int DestroyAllPerceptionOverlays()
    {
        var root = _perceptionRoot;
        if (root == null) return 0;

        int n = 0;
        for (int i = root.childCount - 1; i >= 0; i--)
        {
            var child = root.GetChild(i);
            if (child == null) continue;
            Destroy(child.gameObject);
            n++;
        }

        // Les listes privees des ennemis encore vivants pointent sur ces objets : on
        // les vide, sinon elles garderaient des references bientot fausses-nulles.
        for (int i = 0; i < All.Count; i++)
        {
            var e = All[i];
            if (e == null) continue;
            e._perceptionOverlays.Clear();
        }

        return n;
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
>>>>>>> parent of 0273438 (tier 2 terminé plus peaufinage game over, save auto en cours)
}
