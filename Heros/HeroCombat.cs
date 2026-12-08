using UnityEngine;
using System.Collections;
using UnityEngine.InputSystem;

/// <summary>Armes sélectionnables par le héros (cycle de sélection épée → arc → javelot).</summary>
public enum HeroWeapon { Sword, Bow, Javelin }

/// <summary>
/// Profil d une arme NON corps-à-corps (arc, javelot) pour la SÉLECTION : son animation de
/// corps dégaine/rengaine (frame counts propres) + son calque arme (WeaponVisualSet). L épée
/// réutilise les tableaux de corps déjà présents sur HeroCombat + son WeaponVisualSet. Les
/// frames d attaque viendront avec l étape « tir ».
/// </summary>
[System.Serializable]
public class HeroWeaponProfile
{
    public string label = "Arme";
    [Header("Dégaine (corps) — longueur libre")]
    public Sprite[] drawRight;
    public Sprite[] drawLeft;
    [Header("Rengaine (corps) — longueur libre")]
    public Sprite[] sheathRight;
    public Sprite[] sheathLeft;
    [Header("Calque arme (sprites lus au même index que le corps)")]
    public WeaponVisualSet weapon;

    [Header("Stats de tir")]
    [Tooltip("Portée en cases (Chebyshev). Arc 4, javelot 3.")]
    [Range(1, 10)] public int range = 4;
    [Tooltip("Dégâts en CŒURS (0.5 possible). Converti en demi-cœurs : round(x2).")]
    public float damageHearts = 1f;
    [Tooltip("Projectile tiré (HeroArrow pour l arc, HeroJavelin pour le javelot).")]
    public ProjectileType projectile = ProjectileType.HeroArrow;

    [Header("Munitions")]
    [Tooltip("Stock MAX de munitions (arc = flèches, javelot = javelots).")]
    public int maxAmmo = 20;
    [Tooltip("Icône de munition dans la barre (flèche pour l arc, javelot pour le javelot).")]
    public Sprite ammoIcon;
    [System.NonSerialized] public int currentAmmo;
}

/// <summary>
/// Profil d'un OBJET DEPOSABLE (piege a loup, fumigene) pour la SELECTION : animation de corps
/// degaine/rengaine + calque d'objet tenu (sprites lus au meme index que le corps), mode de pose,
/// portee, couleur d'overlay et prefab d'effet instancie a la pose.
/// </summary>
[System.Serializable]
public class DeployableProfile
{
    public string label = "Objet";

    [Header("Visuel de l'objet (asset independant - calque objet degaine/rengaine)")]
    [Tooltip("DeployableVisualSet : sprites du calque objet, combines avec l'anim corps objet " +
             "PARTAGEE de HeroCombat. Un asset par objet (piege, fumigene, ...).")]
    public DeployableVisualSet visual;

    [Header("Pose")]
    [Tooltip("Adjacent = pose sur une des 8 cases adjacentes. Thrown = lancer en losange (portee).")]
    public HeroCombat.DeployPlaceMode placeMode = HeroCombat.DeployPlaceMode.Adjacent;
    [Tooltip("Portee de lancer (cases, Manhattan) en mode Thrown. Ignore en Adjacent.")]
    [Range(1, 10)] public int range = 4;
    [Tooltip("Couleur de l'overlay de pose (distincte du tir blanc).")]
    public Color overlayColor = new Color(1f, 0.55f, 0.1f, 1f);

    [Header("Effet pose")]
    [Tooltip("Prefab DeployableEffect instancie a la pose (WolfTrapEffect, ...).")]
    public DeployableEffect effectPrefab;

    [Header("Lancer (mode Thrown)")]
    [Tooltip("Projectile tire du heros vers la cible (fumigene = SmokeBomb). L'effet se " +
             "declenche a l'IMPACT. Ignore en mode Adjacent.")]
    public ProjectileType projectile = ProjectileType.SmokeBomb;

    [Header("Munitions (compteur - cablage complet en 5.3)")]
    public int maxAmmo = 5;
    public Sprite ammoIcon;
    [System.NonSerialized] public int currentAmmo;
}

/// <summary>
/// HeroCombat v14 — Corps et arme séparés en deux calques synchronisés.
///
/// NOUVEAU vs v13 :
///   1. Le CORPS est joué sur _sr (SpriteRenderer du héros) ; l ARME est jouée sur
///      un calque enfant _weaponSr, frame par frame au même index. Les sprites d arme
///      viennent du WeaponVisualSet courant (dague par défaut). Les autres armes de la
///      catégorie « une main » réutiliseront les mêmes mouvements de corps.
///   2. Le heurt (dégâts) est infligé à une FRAME précise de l animation
///      (attaque1 = frame 5, attaque2 = frame 7), plus à la fin.
///   3. Tableaux de sprites redimensionnables (aucune taille figée).
///
/// CONSERVÉ de v5→v13 :
///   - Signalement TurnManager (OnHeroActionComplete) après attaque / fuite.
///   - Flinch visuel sans verrouillage du mouvement (IsFlinching).
///   - Transitions HeroState (Attacking / Flinching).
///   - SheathThenFlee : NotifyActionComplete déféré au déplacement.
///   - ForceReset().
///
/// Composant unique sur le Hero → vaut pour l aventure ET l arène.
/// </summary>
public class HeroCombat : MonoBehaviour
{
    public static HeroCombat Instance { get; private set; }

    /// <summary>Categorie de selection active : armes (epee/arc/javelot) ou objets deposables.</summary>
    public enum SelectionCategory { Weapons, Objects }

    /// <summary>Mode de pose d'un objet deposable.</summary>
    public enum DeployPlaceMode { Adjacent, Thrown }

    // =========================================================================
    // Calque arme + arme courante
    // =========================================================================

    [Header("=== Calque arme ===")]
    [Tooltip("SpriteRenderer enfant qui affiche l arme par-dessus le corps. " +
             "Laisser vide = cherché via un enfant nommé 'WeaponLayer'.")]
    [SerializeField] private SpriteRenderer _weaponSr;
    [Tooltip("Arme équipée par défaut (dague). Fournit les sprites du calque arme.")]
    [SerializeField] private WeaponVisualSet _weapon;

    [Header("=== Sélection d'armes (touche E / bouton HUD) ===")]
    [Tooltip("Profil de l ARC (dégaine/rengaine propres + calque arme). Épée = tableaux de " +
             "corps ci-dessous + WeaponVisualSet ci-dessus.")]
    [SerializeField]
    private HeroWeaponProfile _bow = new HeroWeaponProfile
    { label = "Arc", range = 4, damageHearts = 1f, projectile = ProjectileType.HeroArrow };
    [Tooltip("Profil du JAVELOT (dégaine/rengaine propres + calque arme).")]
    [SerializeField]
    private HeroWeaponProfile _javelin = new HeroWeaponProfile
    { label = "Javelot", range = 3, damageHearts = 1f, projectile = ProjectileType.HeroJavelin };

    [Header("=== Javelot planté (récupérable) ===")]
    [Tooltip("ItemData de l item FIXE planté (javelot au sol). Assigne l asset Javelot ici.")]
    [SerializeField] private ItemData _javelinPlantedItem;
    [Tooltip("Probabilité que le javelot reste planté (récupérable) au lieu de se casser, " +
             "quand il n atteint pas d ennemi. 0.5 = 50%.")]
    [SerializeField, Range(0f, 1f)] private float _javelinPlantChance = 0.5f;

    // =========================================================================
    // Objets deposables (categorie Objets) - selection F, bascule categorie D
    // =========================================================================

    [Header("=== Objets deposables (touche F / bascule categorie touche D) ===")]
    [Tooltip("Objets deposables cyclables (piege a loup, fumigene, ...). F cycle, D bascule " +
             "entre armes et objets.")]
    [SerializeField] private DeployableProfile[] _deployables = new DeployableProfile[0];
    [Tooltip("Sous-etape 5.1 : pose ILLIMITEE (compteurs non consommes). Decoche en 5.3 pour " +
             "activer la consommation des compteurs.")]
    [SerializeField] private bool _deployablesUnlimited = true;

    [Header("=== Épée (logo barre d'arme) ===")]
    [Tooltip("Logo affiché sur la barre d'ARME quand l'épée est sélectionnée (sans compteur).")]
    [SerializeField] private Sprite _swordIcon;

    [Header("Anim corps degaine/rengaine OBJETS (PARTAGEE - differente des armes)")]
    [Tooltip("Frames du CORPS pour degainer un objet (identiques pour tous les objets).")]
    [SerializeField] private Sprite[] _objectDrawRight;
    [SerializeField] private Sprite[] _objectDrawLeft;
    [Tooltip("Frames du CORPS pour rengainer un objet.")]
    [SerializeField] private Sprite[] _objectSheathRight;
    [SerializeField] private Sprite[] _objectSheathLeft;

    // =========================================================================
    // Sprites du CORPS (catégorie une main) — redimensionnables
    // =========================================================================

    [Header("=== Dégaine (corps) ===")]
    [SerializeField] private Sprite[] _drawRight = new Sprite[6];
    [SerializeField] private Sprite[] _drawLeft = new Sprite[6];

    [Header("=== Attaque 1 (corps) ===")]
    [SerializeField] private Sprite[] _attack1Right = new Sprite[7];
    [SerializeField] private Sprite[] _attack1Left = new Sprite[7];

    [Header("=== Attaque 2 (corps) ===")]
    [SerializeField] private Sprite[] _attack2Right = new Sprite[9];
    [SerializeField] private Sprite[] _attack2Left = new Sprite[9];

    [Header("=== Rengaine (corps) ===")]
    [SerializeField] private Sprite[] _sheathRight = new Sprite[6];
    [SerializeField] private Sprite[] _sheathLeft = new Sprite[6];

    [Header("=== Heurt (corps) — même anim, armé ou non ===")]
    [Tooltip("Un seul heurt de corps. Quand le héros est armé, le calque arme (heurt " +
             "de l arme du WeaponVisualSet) est ajouté par-dessus ; désarmé, corps seul.")]
    [SerializeField] private Sprite[] _hitRight = new Sprite[6];
    [SerializeField] private Sprite[] _hitLeft = new Sprite[6];

    // =========================================================================
    // Mort du heros (chantier ⑥ 6k1)
    // =========================================================================
    //
    // Le heurt mortel : le heros tombe au sol et ne se releve pas. C est la jumelle
    // de PlayHitAnimation, avec une seule difference, et elle est de taille : on NE
    // RESTAURE PAS l idle. La derniere image est tenue, parce que c est l etat final.
    //
    // Une seule serie suffit pour commencer : si tu ne renseignes que la droite ou
    // que la gauche, elle sert dans les deux sens.

    [Header("Mort")]
    [Tooltip("Chute mortelle, tournee vers la droite.")]
    [SerializeField] private Sprite[] _deathRight;

    [Tooltip("Chute mortelle, tournee vers la gauche. Laisse vide pour reutiliser la droite.")]
    [SerializeField] private Sprite[] _deathLeft;

    [Tooltip("Duree d une image de la chute. Plus lent qu un heurt : on veut la voir.")]
    [SerializeField, Range(0.04f, 0.40f)] private float _deathFrameTime = 0.12f;

    // =========================================================================
    // Frames de heurt (1-based) et timings
    // =========================================================================

    [Header("=== Frame de heurt (1-based) ===")]
    [Tooltip("Frame de l attaque 1 où les dégâts sont infligés.")]
    [SerializeField, Min(1)] private int _attack1HitFrame = 5;
    [Tooltip("Frame de l attaque 2 où les dégâts sont infligés.")]
    [SerializeField, Min(1)] private int _attack2HitFrame = 7;

    [Header("=== Timing ===")]
    [SerializeField, Range(0.03f, 0.12f)] private float _hitFrameTime = 0.06f;
    [SerializeField, Range(0.04f, 0.15f)] private float _drawFrameTime = 0.08f;
    [SerializeField, Range(0.04f, 0.12f)] private float _attack1FrameTime = 0.07f;
    [SerializeField, Range(0.04f, 0.12f)] private float _attack2FrameTime = 0.06f;
    [SerializeField, Range(0.04f, 0.15f)] private float _sheathFrameTime = 0.08f;

    [Header("=== Avancée d attaque (haut/bas uniquement) ===")]
    [Tooltip("Le héros avance vers l ennemi pendant l attaque, comme les ennemis qui " +
             "s approchent. UNIQUEMENT sur l axe vertical (haut/bas) : le gauche/droite " +
             "est déjà porté par l animation. 0 = désactivé.")]
    [SerializeField, Range(0f, 1f)] private float _attackLunge = 0.35f;

    // =========================================================================
    // État
    // =========================================================================

    public bool IsInCombat { get; private set; } = false;
    public bool IsAnimating { get; private set; } = false;
    public bool IsFlinching => _activeHitCoroutine != null;

    /// <summary>Arme actuellement SÉLECTIONNÉE. Épée par défaut.</summary>
    public HeroWeapon CurrentWeapon { get; private set; } = HeroWeapon.Sword;
    /// <summary>Une arme est-elle DÉGAINÉE via la sélection (hors combat) ?</summary>
    private bool _weaponOut = false;

    /// <summary>Une arme à distance (arc/javelot) est-elle équipée ?</summary>
    public bool IsRangedEquipped =>
        CurrentWeapon == HeroWeapon.Bow || CurrentWeapon == HeroWeapon.Javelin;

    /// <summary>Portée (cases, Chebyshev) de l arme à distance courante. 1 si mêlée.</summary>
    public int CurrentWeaponRange =>
        CurrentWeapon == HeroWeapon.Javelin ? (_javelin != null ? _javelin.range : 3)
      : CurrentWeapon == HeroWeapon.Bow ? (_bow != null ? _bow.range : 4)
      : 1;

    /// <summary>Overlay de visée (arc/javelot) affiché ? Basculé par clic sur le héros,
    /// état MÉMORISÉ à travers les switchs d'arme. Lu par le composant de visée.</summary>
    public bool AimOverlayEnabled { get; private set; } = false;
    public void ToggleAimOverlay() { AimOverlayEnabled = !AimOverlayEnabled; }
    public void DisableAimOverlay() { AimOverlayEnabled = false; }

    // =========================================================================
    // Categorie de selection + objets deposables : etat, selection, pose
    // =========================================================================

    /// <summary>Categorie active : Armes (epee/arc/javelot) ou Objets deposables.</summary>
    public SelectionCategory Category { get; private set; } = SelectionCategory.Weapons;

    /// <summary>Index de l'objet deposable MEMORISE (conserve a travers les bascules).</summary>
    public int CurrentDeployableIndex { get; private set; } = 0;

    /// <summary>Un objet deposable est-il tenu (sorti) via la selection ?</summary>
    private bool _objectOut = false;

    /// <summary>Un objet a-t-il deja ete pose/lance CE TOUR (1 max, avant l'action) ?</summary>
    private bool _deployUsedThisTurn = false;

    /// <summary>Profil de l'objet deposable courant (null si aucun configure).</summary>
    public DeployableProfile CurrentDeployable =>
        (_deployables != null && CurrentDeployableIndex >= 0 && CurrentDeployableIndex < _deployables.Length)
            ? _deployables[CurrentDeployableIndex] : null;

    /// <summary>Etat MEMORISE de l'overlay de pose (toggle au clic heros, comme l'overlay d'armes).</summary>
    public bool DeployOverlayEnabled { get; private set; } = false;
    public void ToggleDeployOverlay() { DeployOverlayEnabled = !DeployOverlayEnabled; }
    public void DisableDeployOverlay() { DeployOverlayEnabled = false; }

    /// <summary>L'overlay de pose doit-il s'afficher ? (categorie Objets + active au clic heros).</summary>
    public bool DeployOverlayActive =>
        Category == SelectionCategory.Objects && DeployOverlayEnabled && CurrentDeployable != null;

    public DeployPlaceMode CurrentDeployMode =>
        CurrentDeployable != null ? CurrentDeployable.placeMode : DeployPlaceMode.Adjacent;
    public int CurrentDeployRange =>
        CurrentDeployable != null ? CurrentDeployable.range : 1;
    public Color DeployOverlayColor =>
        CurrentDeployable != null ? CurrentDeployable.overlayColor : new Color(1f, 0.55f, 0.1f, 1f);

    // ----- Bascule de categorie + cycle d'objets (touches D / E / F) ----------

    /// <summary>Bascule vers une categorie (focus) : rengaine le courant, degaine l'item MEMORISE
    /// de la categorie cible. Ne CYCLE jamais (E/F focus la categorie d'abord, cyclent ensuite).</summary>
    public void SwitchCategoryTo(SelectionCategory target)
    {
        if (target == Category) return;
        if (!CanSwitchNow()) return;
        // En entrant dans la categorie Objets, l'overlay de pose s'affiche DIRECTEMENT
        // (mode pose actif d'emblee) pour ne pas se deplacer en croyant poser.
        if (target == SelectionCategory.Objects) DeployOverlayEnabled = true;
        PublishSelectionImmediate(target);   // la barre bascule des la commande
        StartCoroutine(SwitchCategoryRoutine(target));
    }

    /// <summary>Cycle l'objet deposable suivant (touche F quand DEJA en categorie Objets).</summary>
    public void CycleDeployable()
    {
        if (!CanSwitchNow()) return;
        if (_deployables == null || _deployables.Length == 0) return;
        int next = (CurrentDeployableIndex + 1) % _deployables.Length;
        PublishDeployableBar(next);          // la barre bascule des la commande
        StartCoroutine(CycleDeployableRoutine());
    }

    private IEnumerator SwitchCategoryRoutine(SelectionCategory target)
    {
        SetLocked(true);
        bool right = _facingRight;
        yield return StartCoroutine(SheatheCurrentVisible(right));
        Category = target;
        if (target == SelectionCategory.Weapons)
        {
            yield return StartCoroutine(DrawWeaponMemorized(right));
            _weaponOut = true; _objectOut = false;
        }
        else
        {
            yield return StartCoroutine(DrawObjectMemorized(right));
            _objectOut = true; _weaponOut = false;
        }
        SetLocked(false);
        PublishSelection();
    }

    private IEnumerator CycleDeployableRoutine()
    {
        SetLocked(true);
        bool right = _facingRight;
        yield return StartCoroutine(SheatheCurrentVisible(right)); // categorie Objets
        CurrentDeployableIndex = (CurrentDeployableIndex + 1) % _deployables.Length;
        yield return StartCoroutine(DrawObjectMemorized(right));
        _objectOut = true;
        SetLocked(false);
        PublishSelection();
    }

    // Rengaine ce qui est actuellement visible (selon la categorie courante).
    private IEnumerator SheatheCurrentVisible(bool right)
    {
        if (Category == SelectionCategory.Weapons)
        {
            if (_weaponOut || IsInCombat)
            {
                GetSelProfile(CurrentWeapon, right, out _, out var sheathBody, out var layer);
                var sheathLayer = LayerArr(layer, right, s => s.sheathRight, s => s.sheathLeft);
                SetWeaponVisible(true);
                yield return StartCoroutine(PlayAnim(sheathBody, sheathLayer, _sheathFrameTime));
            }
        }
        else
        {
            if (_objectOut)
            {
                var p = CurrentDeployable;
                var sBody = right ? _objectSheathRight : _objectSheathLeft; // anim CORPS partagee
                var vis = p != null ? p.visual : null;                      // calque OBJET (asset)
                var sLayer = vis != null ? (right ? vis.sheathRight : vis.sheathLeft) : null;
                SetWeaponVisible(true);
                yield return StartCoroutine(PlayAnim(sBody, sLayer, _sheathFrameTime));
            }
        }
    }

    private IEnumerator DrawWeaponMemorized(bool right)
    {
        GetSelProfile(CurrentWeapon, right, out var drawBody, out _, out var layer2);
        var drawLayer = LayerArr(layer2, right, s => s.drawRight, s => s.drawLeft);
        SetWeaponVisible(true);
        yield return StartCoroutine(PlayAnim(drawBody, drawLayer, _drawFrameTime));
    }

    private IEnumerator DrawObjectMemorized(bool right)
    {
        var p = CurrentDeployable;
        if (p == null) { SetWeaponVisible(false); yield break; }
        var dBody = right ? _objectDrawRight : _objectDrawLeft;        // anim CORPS partagee
        var vis = p.visual;                                            // calque OBJET (asset)
        var dLayer = vis != null ? (right ? vis.drawRight : vis.drawLeft) : null;
        SetWeaponVisible(true);
        yield return StartCoroutine(PlayAnim(dBody, dLayer, _drawFrameTime));
    }

    // ----- Barre d'interface (icone + compteur) selon la selection ------------

    // Les deux barres sont INDEPENDANTES (arme + objet, cote a cote) : on publie toujours les deux.
    private void PublishSelection() => PublishBothBars();
    private void PublishSelectionImmediate(SelectionCategory cat) => PublishBothBars();

    private void PublishBothBars()
    {
        PublishAmmoFor(CurrentWeapon);
        PublishDeployableBar(CurrentDeployableIndex);
    }

    /// <summary>Objets deposables en stock infini ? (toggle dev OU tcheat GameModeConfig).</summary>
    private bool DeployablesInfinite() =>
        _deployablesUnlimited ||
        (GameModeConfig.Instance != null && GameModeConfig.Instance.CheatInfiniteDeployables);

    /// <summary>Barre OBJET (canal separe) : icone + compteur de l'objet deposable courant.</summary>
    private void PublishDeployableBar(int idx)
    {
        var p = (_deployables != null && idx >= 0 && idx < _deployables.Length) ? _deployables[idx] : null;
        EventBus.Publish(new OnDeployableAmmoChanged
        {
            Visible = p != null,
            Count = p != null ? p.currentAmmo : 0,
            Icon = p != null ? p.ammoIcon : null,
            Infinite = DeployablesInfinite(),
            HideCount = false
        });
    }

    // ----- Pose d'un objet deposable (action GRATUITE, 1/tour, avant l'action) -

    /// <summary>Peut-on poser maintenant ? Categorie Objets, pas deja pose ce tour, pas en anim,
    /// tour du heros (hors tour ennemi), objet + prefab valides.</summary>
    public bool CanDeployNow()
    {
        if (Category != SelectionCategory.Objects) return false;
        if (_deployUsedThisTurn) return false;
        if (IsAnimating) return false;
        var p = CurrentDeployable;
        if (p == null || p.effectPrefab == null) return false;
        var hs = HeroState.Instance;
        if (hs == null || !hs.CanMove) return false;
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive && !tm.IsHeroTurn) return false;
        return true;
    }

    /// <summary>Tente de poser l'objet courant sur la case cliquee. Action GRATUITE (ne finit pas
    /// le tour), 1 seule par tour, a faire AVANT l'action principale. Retourne true si pose.</summary>
    public bool TryPlaceDeployable(Vector2Int cell, Vector3 world)
    {
        // --- Diagnostics : chaque garde logue la raison exacte d'un echec de pose. ---
        if (Category != SelectionCategory.Objects)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> pas en categorie Objets"); return false; }
        if (_deployUsedThisTurn)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> deja pose ce tour (reset au prochain acte / deplacement)"); return false; }
        if (IsAnimating)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> anim degaine/rengaine en cours"); return false; }

        var p = CurrentDeployable;
        if (p == null)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> aucun objet selectionne (tableau Objets deposables vide ?)"); return false; }
        if (p.effectPrefab == null)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> effectPrefab NULL -> assigne le prefab WolfTrap dans le profil (champ Effect Prefab)"); return false; }

        var hs = HeroState.Instance;
        if (hs == null || !hs.CanMove)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> CanMove=false (heros pas au repos)"); return false; }
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive && !tm.IsHeroTurn)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> pas le tour du heros (combat actif)"); return false; }

        var hero = HeroController.Instance;
        if (hero == null) return false;
        int dx = cell.x - hero.GridPosition.x;
        int dy = cell.y - hero.GridPosition.y;
        if (dx == 0 && dy == 0)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> case = case du heros"); return false; }

        bool valid = (p.placeMode == DeployPlaceMode.Adjacent)
            ? (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) <= 1)
            : (Mathf.Abs(dx) + Mathf.Abs(dy) <= p.range);
        if (!valid)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> hors portee de pose (dx=" + dx + " dy=" + dy + ", mode=" + p.placeMode + ")"); return false; }

        if (!IsDeployableCell(cell))
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> case non deposable : il faut un SOL deja REVELE (ni montagne, ni mer, ni mur de cave)"); return false; }
        if (BattlefieldEffectRegistry.HasAt(cell))
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> case deja occupee par un effet"); return false; }

        // Munitions : bloque a 0 (sauf infini) -> shake de la barre objet.
        if (!DeployablesInfinite() && p.currentAmmo <= 0)
        {
            Debug.Log("<color=#FF6666>[DeployDiag]</color> plus de munitions pour " + p.label);
            EventBus.Publish(new OnDeployableAmmoEmpty());
            return false;
        }

        if (p.placeMode == DeployPlaceMode.Thrown)
        {
            // LANCER : projectile du heros vers la cible ; l'effet (fumee) se declenche a l'IMPACT.
            var gridT = ActiveGrid.Current;
            Vector3 from = gridT != null
                ? gridT.GridToWorld(hero.GridPosition.x, hero.GridPosition.y)
                : world;
            var prefab = p.effectPrefab;
            var cellT = cell; var worldT = world;
            ProjectileLauncher.Fire(p.projectile, from, world, 0, () =>
            {
                if (!BattlefieldEffectRegistry.HasAt(cellT))
                    BattlefieldEffectRegistry.Deploy(prefab, cellT, worldT);
            });
        }
        else
        {
            // POSE immediate au sol (piege).
            var eff = BattlefieldEffectRegistry.Deploy(p.effectPrefab, cell, world);
            if (eff == null)
            { Debug.Log("<color=#FF6666>[DeployDiag]</color> Deploy a echoue (prefab invalide ?)"); return false; }
        }

        _deployUsedThisTurn = true;
        _facingRight = dx >= 0;

        // Consommation reelle du compteur (sauf infini). La barre objet est republiee par
        // ReturnToWeaponAfterDeploy (PublishBothBars) juste apres.
        if (!DeployablesInfinite() && p.currentAmmo > 0) p.currentAmmo--;

        Debug.Log("<color=#FFAA33>[Deploy]</color> pose " + p.label
                  + " en (" + cell.x + "," + cell.y + ")");

        // Retour AUTOMATIQUE a l'arme : l'objet a ete deploye (il n'est PLUS en main -> pas de
        // rengaine objet), on degaine directement l'arme memorisee pour faire l'action du tour.
        ReturnToWeaponAfterDeploy();
        return true;
    }

    /// <summary>Apres avoir pose/lance un objet : retour automatique a la categorie Armes.
    /// L'objet a ete UTILISE (deploye) -> PAS de rengaine objet ; on degaine directement l'arme
    /// memorisee. Evite toute confusion (il reste l'action du tour a realiser a l'arme).</summary>
    private void ReturnToWeaponAfterDeploy()
    {
        DisableDeployOverlay();
        PublishSelectionImmediate(SelectionCategory.Weapons);   // la barre bascule sur l'arme
        StartCoroutine(ReturnToWeaponRoutine());
    }

    private IEnumerator ReturnToWeaponRoutine()
    {
        SetLocked(true);
        bool right = _facingRight;
        Category = SelectionCategory.Weapons;
        _objectOut = false;   // l'objet a ete deploye : plus en main (pas de rengaine)
        yield return StartCoroutine(DrawWeaponMemorized(right));   // degaine l'arme memorisee
        _weaponOut = true;
        SetLocked(false);
        PublishSelection();
    }

    /// <summary>Case ou l'on peut poser : revelee, praticable (pas montagne/mer/mur de cave).</summary>
    private bool IsDeployableCell(Vector2Int cell)
    {
        var grid = ActiveGrid.Current;
        if (grid == null || !grid.IsInBounds(cell.x, cell.y)) return false;
        var c = grid.GetCell(cell.x, cell.y);
        if (c == null) return false;
        if (!c.IsRevealed) return false;
        if (c.IsMountainReserved) return false;
        if (grid is UndergroundGrid ug && !ug.IsFloor(cell.x, cell.y)) return false;

        // Pose au SOL (piege, Adjacent) : sol vide -> ni mer, ni ennemi.
        // LANCER (fumigene, Thrown) : sur case revelee, ENNEMI et mer AUTORISES (on vise large).
        var p = CurrentDeployable;
        bool thrown = p != null && p.placeMode == DeployPlaceMode.Thrown;
        if (!thrown)
        {
            if (c.IsCoastWater) return false;
            if (CellHasEnemy(grid, cell.x, cell.y)) return false;
        }
        return true;
    }

    /// <summary>Un ennemi (vivant) occupe-t-il cette case ? Contenu revele OU detection physique
    /// (ennemis en mouvement). Sert a interdire la pose sur une case ennemie (pose + overlay).</summary>
    public static bool CellHasEnemy(IGridContext grid, int x, int y)
    {
        if (grid == null) return false;
        var c = grid.GetCell(x, y);
        if (c != null && c.IsRevealed && c.IsEnemy) return true;
        var world = grid.GridToWorld(x, y);
        var hits = Physics2D.OverlapCircleAll(world, grid.CellStep * 0.3f);
        for (int i = 0; i < hits.Length; i++)
        {
            var e = hits[i].GetComponent<EnemyInstance>();
            if (e != null && !e.IsDead) return true;
        }
        return false;
    }

    // ─── Munitions (arc / javelot) ────────────────────────────────────────────
    private HeroWeaponProfile ProfileFor(HeroWeapon w) =>
        w == HeroWeapon.Bow ? _bow : w == HeroWeapon.Javelin ? _javelin : null;

    private HeroWeaponProfile CurrentRangedProfile => ProfileFor(CurrentWeapon);

    /// <summary>Munitions courantes de l'arme à distance équipée (0 si mêlée).</summary>
    public int CurrentAmmo => CurrentRangedProfile != null ? CurrentRangedProfile.currentAmmo : 0;

    private bool IsInfiniteAmmo() =>
        GameModeConfig.Instance != null && GameModeConfig.Instance.CheatInfiniteAmmo;

    /// <summary>Peut-on tirer côté munitions ? (infini OU stock > 0)</summary>
    private bool HasAmmo()
    {
        if (IsInfiniteAmmo()) return true;
        var p = CurrentRangedProfile;
        return p != null && p.currentAmmo > 0;
    }

    private void InitAmmo()
    {
        if (_bow != null) _bow.currentAmmo = _bow.maxAmmo;
        if (_javelin != null) _javelin.currentAmmo = _javelin.maxAmmo;
        if (_deployables != null)
            foreach (var d in _deployables) if (d != null) d.currentAmmo = d.maxAmmo;
    }

    private void ConsumeAmmo()
    {
        if (IsInfiniteAmmo()) return;
        var p = CurrentRangedProfile;
        if (p != null && p.currentAmmo > 0) p.currentAmmo--;
        PublishAmmo();
    }

    /// <summary>Met à jour la barre de munitions pour l'arme COURANTE.</summary>
    private void PublishAmmo() => PublishAmmoFor(CurrentWeapon);

    /// <summary>Met à jour la barre pour une arme DONNÉE. Permet de basculer la barre DÈS la
    /// commande de switch (clic icône / touche E), avant la fin des animations dégaine/rengaine.</summary>
    private void PublishAmmoFor(HeroWeapon weapon)
    {
        bool ranged = weapon == HeroWeapon.Bow || weapon == HeroWeapon.Javelin;
        if (ranged)
        {
            var p = ProfileFor(weapon);
            EventBus.Publish(new OnAmmoChanged
            {
                Visible = p != null,
                Count = p != null ? p.currentAmmo : 0,
                Icon = p != null ? p.ammoIcon : null,
                Infinite = IsInfiniteAmmo(),
                HideCount = false
            });
        }
        else
        {
            // Épée (mêlée) : on affiche son LOGO, sans chiffre.
            EventBus.Publish(new OnAmmoChanged
            {
                Visible = _swordIcon != null,
                Count = 0,
                Icon = _swordIcon,
                Infinite = false,
                HideCount = true
            });
        }
    }

    private bool _facingRight = true;
    private bool _useAttack2Next = false;
    private Sprite _combatIdleBody = null;
    private Sprite _combatIdleWeapon = null;
    private SpriteRenderer _sr;
    private EnemyInstance _currentEnemy;
    private Coroutine _activeHitCoroutine;

    // Avancée d attaque : position de repos à restaurer si l attaque est interrompue.
    private Vector3 _lungeOrigin;
    private bool _lunging = false;

    /// <summary>Permet de changer l arme plus tard (équipement).</summary>
    public void SetWeapon(WeaponVisualSet weapon) => _weapon = weapon;

    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    private void Start()
    {
        _sr = GetComponent<SpriteRenderer>();
        if (_weaponSr == null)
        {
            var wl = transform.Find("WeaponLayer");
            if (wl != null) _weaponSr = wl.GetComponent<SpriteRenderer>();
        }
        SetWeaponVisible(false); // désarmé au repos
        InitAmmo();
        PublishBothBars();
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnPlayerDamaged>(OnPlayerDamaged);
        EventBus.Subscribe<OnHeroActionComplete>(OnHeroActed);
        EventBus.Subscribe<OnHeroActionPerformed>(OnHeroActedPerf);
    }
    private void OnDisable()
    {
        EventBus.Unsubscribe<OnPlayerDamaged>(OnPlayerDamaged);
        EventBus.Unsubscribe<OnHeroActionComplete>(OnHeroActed);
        EventBus.Unsubscribe<OnHeroActionPerformed>(OnHeroActedPerf);
    }

    // Reset du droit de pose : un nouvel acte principal du heros ouvre un nouveau "tour".
    private void OnHeroActed(OnHeroActionComplete e) => _deployUsedThisTurn = false;
    private void OnHeroActedPerf(OnHeroActionPerformed e) => _deployUsedThisTurn = false;

    private void Update()
    {
        // Touches de selection (E et F suffisent : la 1ere pression FOCUS la categorie
        // en restaurant l'item memorise, la 2e CYCLE dans cette categorie) :
        //   E -> armes  : focus Armes si on est en Objets, sinon cycle l'arme suivante.
        //   F -> objets : focus Objets si on est en Armes, sinon cycle l'objet suivant.
        var kb = Keyboard.current;
        if (kb != null)
        {
            if (kb[Key.E].wasPressedThisFrame)
            {
                if (Category == SelectionCategory.Objects) SwitchCategoryTo(SelectionCategory.Weapons);
                else SwitchWeapon();
            }
            if (kb[Key.F].wasPressedThisFrame)
            {
                if (Category == SelectionCategory.Weapons) SwitchCategoryTo(SelectionCategory.Objects);
                else CycleDeployable();
            }
        }

        // Anti-glitch : des que le héros se déplace, on range le calque tenu (arme OU objet).
        if ((_weaponOut || _objectOut) && !IsInCombat && !IsAnimating
            && HeroState.Instance != null && HeroState.Instance.IsMoving)
        {
            SetWeaponVisible(false);
            _weaponOut = false;
            _objectOut = false;
        }
    }

    // =========================================================================
    // DÉGÂTS REÇUS — flinch visuel SANS verrouillage
    // =========================================================================

    private void OnPlayerDamaged(OnPlayerDamaged evt)
    {
        if (IsAnimating)
        {
            Debug.Log("<color=#FF00FF>[HeroCombat]</color> OnPlayerDamaged — flinch BLOQUE (IsAnimating=true)");
            return;
        }

        bool fromRight = FindAttackerDirection();
        Debug.Log("<color=#FF00FF>[HeroCombat]</color> OnPlayerDamaged — flinch (dmg=" + evt.Damage + ")");

        if (_activeHitCoroutine != null)
        {
            StopCoroutine(_activeHitCoroutine);
            _activeHitCoroutine = null;
        }
        _activeHitCoroutine = StartCoroutine(PlayHitAnimation(fromRight));
    }

    private bool FindAttackerDirection()
    {
        var hero = HeroController.Instance;
        if (hero == null) return true;
        Vector3 heroPos = hero.transform.position;

        var tm = TurnManager.Instance;
        if (tm != null && tm.CurrentAttacker != null && !tm.CurrentAttacker.IsDead)
            return tm.CurrentAttacker.transform.position.x > heroPos.x;

        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead) continue;
            if (!ei.IsAnimating) continue;
            return ei.transform.position.x > heroPos.x;
        }
        return !_facingRight;
    }

    private IEnumerator PlayHitAnimation(bool attackFromRight)
    {
        var hs = HeroState.Instance;
        bool smOwned = false;
        if (hs != null && hs.SM != null)
            smOwned = hs.SM.TryTransitionTo(HeroPhase.Flinching, "PlayHitAnimation start");

        bool lookRight = attackFromRight;

        // Un seul heurt de corps. Armé → on ajoute le calque arme ; désarmé → corps seul.
        Sprite[] body = lookRight ? _hitRight : _hitLeft;
        Sprite[] weapon;
        if (IsInCombat)
        {
            weapon = WeaponArr(lookRight, w => w.hitRight, w => w.hitLeft);
            SetWeaponVisible(true);
        }
        else
        {
            weapon = null;
            SetWeaponVisible(false);
            _weaponOut = false; // le heurt désarmé range la pose de sélection
        }

        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            SetFrame(body, weapon, i);
            yield return new WaitForSeconds(_hitFrameTime);
        }

        // Restaurer l idle
        if (IsInCombat)
        {
            _facingRight = attackFromRight;
            ShowIdle();
        }
        else
        {
            HeroController.Instance?.SetIdleFacing(attackFromRight);
        }

        _activeHitCoroutine = null;

        if (smOwned && hs != null && hs.SM != null
            && hs.SM.CurrentPhase == HeroPhase.Flinching)
            hs.SM.TryTransitionTo(HeroPhase.Idle, "PlayHitAnimation end");
    }

    // =========================================================================
    // API publique
    // =========================================================================

    public void RequestAttack(EnemyInstance enemy)
    {
        if (IsAnimating) return;
        if (enemy == null || enemy.IsDead) return;

        _currentEnemy = enemy;
        UpdateFacing(enemy);

        if (_activeHitCoroutine != null)
        {
            StopCoroutine(_activeHitCoroutine);
            _activeHitCoroutine = null;
        }

        if (!IsInCombat) StartCoroutine(DrawThenAttack(enemy));
        else StartCoroutine(JustAttack(enemy));
    }

    public void RequestFlee(System.Action onDone)
    {
        if (!IsInCombat) { onDone?.Invoke(); return; }
        if (IsAnimating) { StartCoroutine(WaitThenSheath(onDone)); return; }
        StartCoroutine(SheathThenFlee(onDone));
    }

    // =========================================================================
    // Sélection d armes — cycle épée → arc → javelot → épée (touche E / bouton HUD)
    // =========================================================================
    //
    // Action GRATUITE de début de tour : ne consomme pas le tour (pas de OnHeroActionComplete).
    // 1ᵉʳ appui : dégaine l arme courante (épée). Appui suivant : rengaine l arme sortie,
    // passe à la suivante, la dégaine → on voit toujours l arme équipée. Les frame counts
    // peuvent différer par arme (corps + calque jouées au même index, par arme).
    //
    // La sélection NE TOUCHE PAS l arme de combat (_weapon) : zéro impact sur le combat
    // actuel. CurrentWeapon est mémorisé pour l étape « tir » (attaque à distance).
    public void SwitchWeapon()
    {
        if (!CanSwitchNow()) return;
        // La barre de munitions bascule IMMÉDIATEMENT sur la future arme (clic icône / touche E),
        // sans attendre la fin des animations dégaine/rengaine.
        PublishAmmoFor(NextWeapon(CurrentWeapon));
        StartCoroutine(SwitchRoutine());
    }

    /// Switch autorisé quand le héros est à l arrêt et que ce n est PAS le tour ennemi :
    /// en exploration ET au tour du héros en combat (avant d agir, y compris juste après
    /// avoir encaissé un dégât). Bloqué seulement pendant une animation ou le tour ennemi.
    private bool CanSwitchNow()
    {
        if (IsAnimating) return false;
        var hs = HeroState.Instance;
        if (hs == null || !hs.CanMove) return false;
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive && !tm.IsHeroTurn) return false;
        return true;
    }

    private IEnumerator SwitchRoutine()
    {
        SetLocked(true);
        bool right = _facingRight;

        // 1) Rengainer l arme actuellement VISIBLE : soit une arme à distance sortie (sélection),
        //    soit l arme de combat affichée (en combat, l épée est dégainée). L épée hors combat
        //    n est pas "sortie" → rien à rengainer.
        if (_weaponOut || IsInCombat)
        {
            GetSelProfile(CurrentWeapon, right, out _, out var sheathBody, out var layer);
            var sheathLayer = LayerArr(layer, right, s => s.sheathRight, s => s.sheathLeft);
            SetWeaponVisible(true);
            yield return StartCoroutine(PlayAnim(sheathBody, sheathLayer, _sheathFrameTime));
        }

        // 2) Avancer TOUJOURS d une arme : épée → arc → javelot → épée. (On n était PAS déjà
        //    en train de dégainer l arme courante : on passe à la suivante. Donc sur épée, E va
        //    directement à l arc — pas de re-dégaine d épée inutile.)
        CurrentWeapon = NextWeapon(CurrentWeapon);

        // 3) Dégainer la NOUVELLE arme, Y COMPRIS l épée : sa dégaine indique le mode mêlée.
        //    (Le héros tient alors l arme ; HeroController reprend la main au déplacement, qui
        //    range le calque — la dégaine sert de feedback de changement de mode.)
        GetSelProfile(CurrentWeapon, right, out var drawBody, out _, out var layer2);
        var drawLayer = LayerArr(layer2, right, s => s.drawRight, s => s.drawLeft);
        SetWeaponVisible(true);
        yield return StartCoroutine(PlayAnim(drawBody, drawLayer, _drawFrameTime));
        _weaponOut = true;

        SetLocked(false);
        // Action gratuite : PAS de NotifyActionComplete.
    }

    private static HeroWeapon NextWeapon(HeroWeapon w) => w switch
    {
        HeroWeapon.Sword => HeroWeapon.Bow,
        HeroWeapon.Bow => HeroWeapon.Javelin,
        _ => HeroWeapon.Sword
    };

    /// Tableaux de CORPS (dégaine/rengaine) + calque arme d une arme donnée, pour le côté voulu.
    private void GetSelProfile(HeroWeapon w, bool right,
        out Sprite[] drawBody, out Sprite[] sheathBody, out WeaponVisualSet layer)
    {
        switch (w)
        {
            case HeroWeapon.Bow:
                drawBody = right ? _bow?.drawRight : _bow?.drawLeft;
                sheathBody = right ? _bow?.sheathRight : _bow?.sheathLeft;
                layer = _bow?.weapon;
                break;
            case HeroWeapon.Javelin:
                drawBody = right ? _javelin?.drawRight : _javelin?.drawLeft;
                sheathBody = right ? _javelin?.sheathRight : _javelin?.sheathLeft;
                layer = _javelin?.weapon;
                break;
            default: // Sword — réutilise les tableaux de corps existants + WeaponVisualSet
                drawBody = right ? _drawRight : _drawLeft;
                sheathBody = right ? _sheathRight : _sheathLeft;
                layer = _weapon;
                break;
        }
    }

    /// Tableau du calque arme (droite/gauche) depuis un WeaponVisualSet donné.
    private Sprite[] LayerArr(WeaponVisualSet set, bool right,
        System.Func<WeaponVisualSet, Sprite[]> pickRight,
        System.Func<WeaponVisualSet, Sprite[]> pickLeft)
    {
        if (set == null) return null;
        return right ? pickRight(set) : pickLeft(set);
    }

    // =========================================================================
    // Tir à distance (arc / javelot) — base
    // =========================================================================
    //
    // Placeholder : mouvement de JET type goblin (recul puis élan vers la cible, projectile
    // tiré au pic) en attendant les vraies anims dégaine/tir de l arc et du javelot. Le tir
    // CONSOMME le tour (OnHeroActionComplete) → tour ennemi / activation du combat. Dégâts
    // appliqués à l ennemi à l IMPACT (onHit au landing), en DEMI-CŒURS. La révélation
    // (javelot) et le shake d arbre (arc) viendront à la sous-étape suivante.
    private bool _projectileInFlight;

    /// Déclenché par HeroController quand on clique une case à portée avec arc/javelot équipé.
    public void FireRanged(Vector2Int cell, Vector3 toWorld)
    {
        if (!CanFireNow()) return;
        if (!HasAmmo())
        {
            EventBus.Publish(new OnAmmoEmpty()); // feedback « plus de munitions », pas de tir
            return;
        }
        StartCoroutine(FireRoutine(cell, toWorld));
    }

    private bool CanFireNow()
    {
        if (IsAnimating) return false;
        var hs = HeroState.Instance;
        if (hs == null || !hs.CanMove) return false;
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive && !tm.IsHeroTurn) return false;
        return true;
    }

    private IEnumerator FireRoutine(Vector2Int cell, Vector3 toWorld)
    {
        SetLocked(true);
        ConsumeAmmo(); // décrémente le stock + rafraîchit la barre (sauf cheat infini)

        Vector3 origin = transform.position;
        _facingRight = toWorld.x >= origin.x;
        HeroController.Instance?.SetIdleFacing(_facingRight);

        GetRangedStats(CurrentWeapon, out ProjectileType projType, out int dmgHalves);

        Vector2 dir = ((Vector2)(toWorld - origin));
        if (dir.sqrMagnitude > 0.0001f) dir.Normalize(); else dir = Vector2.right;

        // 1) Petit recul (windup).
        float t = 0f, windup = 0.10f;
        while (t < windup)
        {
            t += Time.deltaTime;
            float p = Mathf.Sin((t / windup) * Mathf.PI * 0.5f);
            transform.position = origin - (Vector3)(dir * (_attackLunge * 0.35f) * p);
            yield return null;
        }

        // 2) Élan vers la cible + tir du projectile au pic.
        _projectileInFlight = true;
        bool fired = false;
        t = 0f; float lungeDur = 0.16f;
        while (t < lungeDur)
        {
            t += Time.deltaTime;
            float p = t / lungeDur;
            transform.position = origin + (Vector3)(dir * _attackLunge * Mathf.Sin(p * Mathf.PI));
            if (!fired && p >= 0.5f)
            {
                fired = true;
                Vector3 from = transform.position;
                ProjectileLauncher.Fire(projType, from, toWorld, 0,
                    () => OnProjectileLanded(cell, dmgHalves, CurrentWeapon));
            }
            yield return null;
        }
        transform.position = origin; // retour net à la case

        // 3) Attendre l impact (onHit) avant de rendre la main — l ennemi encaisse d abord.
        float wait = 0f;
        while (_projectileInFlight && wait < 3f) { wait += Time.deltaTime; yield return null; }

        SetLocked(false);
        NotifyActionComplete(); // le tir consomme le tour
    }

    private void OnProjectileLanded(Vector2Int cell, int dmgHalves, HeroWeapon weapon)
    {
        _projectileInFlight = false;

        // 1) Effet d'impact selon l'arme, AVANT la réaction ennemie.
        //    Javelot → révèle la case d'impact (propagation minesweeper incluse).
        //    Arc     → shake l'arbre caché touché (aucune révélation).
        if (weapon == HeroWeapon.Javelin)
            RevealImpactCell(cell);
        else if (weapon == HeroWeapon.Bow)
            ShakeImpactCell(cell);

        // 2) Dégâts si un ennemi (instance) est sur la case d'impact.
        var enemy = EnemyAtCell(cell);
        if (enemy != null && !enemy.IsDead)
        {
            // Origine du tir = case du héros → l ennemi fuit/enquête depuis cette direction s il
            // ne nous a pas repérés (tour d enquête géré dans EnemyInstance/EnemyBehaviour).
            Vector2Int shotOrigin = HeroController.Instance != null
                ? HeroController.Instance.GridPosition
                : new Vector2Int(enemy.GridX, enemy.GridY);
            enemy.ReceiveRangedAttack(dmgHalves, shotOrigin);
        }

        // 3) Javelot planté récupérable : s'il n'a PAS touché d'ennemi, chance de rester planté.
        if (weapon == HeroWeapon.Javelin && enemy == null)
            TryPlantJavelin(cell);
    }

    // ─── Javelot planté récupérable ───────────────────────────────────────────
    private void TryPlantJavelin(Vector2Int cell)
    {
        if (_javelinPlantedItem == null) return;
        if (LootSystem.Instance == null) return;
        if (Random.value > _javelinPlantChance) return; // cassé → perdu

        var grid = ActiveGrid.Current;
        if (grid == null) return;
        Vector3 world = grid.GridToWorld(cell.x, cell.y);
        var c = grid.GetCell(cell.x, cell.y);
        BiomeType biome = c != null ? c.Biome : BiomeType.Forest;
        LootSystem.Instance.SpawnFixedGroundItem(_javelinPlantedItem, 1, world, biome);
    }

    /// <summary>Peut-on encore récupérer un javelot ? (stock pas plein). Utilisé pour bloquer
    /// la collecte AVANT l'animation si on est au max.</summary>
    public bool CanRecoverJavelin() => _javelin != null && _javelin.currentAmmo < _javelin.maxAmmo;

    /// <summary>Récupère 1 javelot (collecte d'un planté). Retourne false si le stock est déjà
    /// plein (le planté reste alors au sol). Appelé par HeroInteraction.</summary>
    public bool TryRecoverJavelin()
    {
        var prof = _javelin;
        if (prof == null) return false;
        if (prof.currentAmmo >= prof.maxAmmo) return false; // plein → ne pas ramasser
        prof.currentAmmo++;
        if (CurrentWeapon == HeroWeapon.Javelin) PublishAmmo();
        return true;
    }

    /// <summary>Javelot : révèle la case d'impact si elle est cachée (propagation minesweeper
    /// incluse via ActiveGrid.RevealCell, comme un clic de révélation). Unifié surface/arène/grotte.</summary>
    private void RevealImpactCell(Vector2Int cell)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) return;
        if (!grid.IsInBounds(cell.x, cell.y)) return;

        var c = grid.GetCell(cell.x, cell.y);
        if (c == null || c.IsRevealed) return; // déjà révélée → rien

        grid.RevealCell(cell.x, cell.y);
        if (grid is UndergroundGrid)
            UndergroundCellView.RefreshAllViews();
    }

    /// <summary>Arc : shake l'arbre caché sur la case d'impact (forêt/plage), sans révélation.
    /// Ne fait rien si la case n'est pas un arbre caché shakable.</summary>
    private void ShakeImpactCell(Vector2Int cell)
    {
        EnemyRoamingSystem.Instance?.ShakeHiddenCell(cell.x, cell.y);
    }

    private EnemyInstance EnemyAtCell(Vector2Int cell)
    {
        foreach (var e in EnemyInstance.All)
            if (e != null && !e.IsDead && e.GridX == cell.x && e.GridY == cell.y)
                return e;
        return null;
    }

    private void GetRangedStats(HeroWeapon w, out ProjectileType projType, out int dmgHalves)
    {
        HeroWeaponProfile p = (w == HeroWeapon.Javelin) ? _javelin : _bow;
        if (p != null)
        {
            projType = p.projectile;
            dmgHalves = Mathf.Max(0, Mathf.RoundToInt(p.damageHearts * 2f));
        }
        else
        {
            projType = (w == HeroWeapon.Javelin) ? ProjectileType.HeroJavelin : ProjectileType.HeroArrow;
            dmgHalves = 2; // 1 cœur par défaut
        }
    }

    // =========================================================================
    // Coroutines internes
    // =========================================================================

    private IEnumerator DrawThenAttack(EnemyInstance enemy)
    {
        SetLocked(true);
        IsInCombat = true;
        _weaponOut = false; // la sélection cède la main au combat

        // La dégaine fait apparaître l arme.
        SetWeaponVisible(true);
        Sprite[] drawBody = _facingRight ? _drawRight : _drawLeft;
        Sprite[] drawWeapon = WeaponArr(_facingRight, w => w.drawRight, w => w.drawLeft);
        yield return StartCoroutine(PlayAnim(drawBody, drawWeapon, _drawFrameTime));

        _combatIdleBody = GetLast(drawBody);
        _combatIdleWeapon = GetLast(drawWeapon);
        ShowIdle();

        yield return StartCoroutine(RunAttack(enemy));

        SetLocked(false);
        NotifyActionComplete();
    }

    private IEnumerator JustAttack(EnemyInstance enemy)
    {
        SetLocked(true);
        yield return StartCoroutine(RunAttack(enemy));
        SetLocked(false);
        NotifyActionComplete();
    }

    /// Attaque : joue corps + arme, inflige les dégâts à la frame de heurt,
    /// puis attend la fin de la réaction ennemie.
    private IEnumerator RunAttack(EnemyInstance enemy)
    {
        UpdateFacing(enemy);

        Sprite[] body, weapon;
        float ft;
        int hitFrame;

        if (!_useAttack2Next)
        {
            body = _facingRight ? _attack1Right : _attack1Left;
            weapon = WeaponArr(_facingRight, w => w.attack1Right, w => w.attack1Left);
            ft = _attack1FrameTime;
            hitFrame = _attack1HitFrame;
            _useAttack2Next = true;
        }
        else
        {
            body = _facingRight ? _attack2Right : _attack2Left;
            weapon = WeaponArr(_facingRight, w => w.attack2Right, w => w.attack2Left);
            ft = _attack2FrameTime;
            hitFrame = _attack2HitFrame;
            _useAttack2Next = false;
        }

        int dmg = Mathf.Max(1, Equipment.Instance?.AttackDamage ?? 1);

        // Avancée vers l ennemi — axe VERTICAL uniquement (haut/bas), jamais gauche/droite :
        // le déplacement latéral est déjà porté par l animation. Corps + arme bougent
        // ensemble (l arme est un enfant du héros) donc restent collés.
        _lungeOrigin = transform.position;
        _lunging = true;
        float lungeDir = 0f;
        if (_attackLunge > 0f && enemy != null)
        {
            float dy = enemy.transform.position.y - _lungeOrigin.y;
            if (Mathf.Abs(dy) > 0.01f) lungeDir = Mathf.Sign(dy); // +1 au-dessus, -1 en dessous
        }

        // Joue l animation ; inflige les dégâts à hitFrame (1-based) pendant la frappe.
        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            SetFrame(body, weapon, i);

            if (lungeDir != 0f && n > 1)
            {
                // Aller-retour doux : 0 → pic → 0 sur toute l animation.
                float prog = (float)i / (n - 1);
                float off = Mathf.Sin(prog * Mathf.PI) * _attackLunge * lungeDir;
                transform.position = _lungeOrigin + new Vector3(0f, off, 0f);
            }

            if (i == hitFrame - 1 && enemy != null && !enemy.IsDead)
                enemy.ReceiveAttack(dmg);
            yield return new WaitForSeconds(ft);
        }

        transform.position = _lungeOrigin; // retour net à la case
        _lunging = false;

        ShowIdle();

        // Attendre la fin de la réaction ennemie (shake + flash) si encore en cours.
        if (enemy != null && !enemy.IsDead)
        {
            float timeout = 3f, elapsed = 0f;
            while (enemy != null && !enemy.IsDead && enemy.IsAnimating && elapsed < timeout)
            {
                elapsed += Time.deltaTime;
                yield return null;
            }
            if (elapsed >= timeout)
                Debug.LogWarning("[HeroCombat] RunAttack — timeout attente reaction ennemi");
            yield return WaitCache.Get(0.15f);
        }
    }

    private IEnumerator WaitThenSheath(System.Action onDone)
    {
        while (IsAnimating) yield return null;
        yield return StartCoroutine(SheathThenFlee(onDone));
    }

    private IEnumerator SheathThenFlee(System.Action onDone)
    {
        SetLocked(true);

        Sprite[] sheathBody = _facingRight ? _sheathRight : _sheathLeft;
        Sprite[] sheathWeapon = WeaponArr(_facingRight, w => w.sheathRight, w => w.sheathLeft);
        yield return StartCoroutine(PlayAnim(sheathBody, sheathWeapon, _sheathFrameTime));

        IsInCombat = false;
        _currentEnemy = null;
        _weaponOut = false;
        SetWeaponVisible(false); // arme rangée

        SetLocked(false);
        HeroController.Instance?.SetIdleSprite();

        onDone?.Invoke();
        // NotifyActionComplete déféré au déplacement (MoveAlongSegments).
    }

    // =========================================================================
    // Signal TurnManager
    // =========================================================================

    private void NotifyActionComplete()
    {
        var tm = TurnManager.Instance;
        if (tm == null) return;
        Debug.Log("<color=#FF00FF>[HeroCombat]</color> → OnHeroActionComplete");
        EventBus.Publish(new OnHeroActionComplete());
    }

    // =========================================================================
    // Reset d urgence
    // =========================================================================

    public void ForceReset()
    {
        StopAllCoroutines();
        _activeHitCoroutine = null;
        if (_lunging) { transform.position = _lungeOrigin; _lunging = false; } // annule l avancée en cours
        IsAnimating = false;
        IsInCombat = false;
        _currentEnemy = null;
        _useAttack2Next = false;
        _weaponOut = false;
        SetWeaponVisible(false);
        HeroController.Instance?.RestoreIdleSprite();
        Debug.Log("<color=#FFAA00>[HeroCombat]</color> ForceReset");
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    // CancelAnimationsForLoad a ete SUPPRIMEE en 6i.
    //
    // Elle avait ete ajoutee en 6h3 pour couper les animations au chargement. Elle
    // faisait moins bien que ForceReset, qui existait deja juste au-dessus : celle-ci
    // annule en plus une fente en cours en restaurant la position, vide l ennemi
    // courant, et surtout RANGE l arme — la ou la mienne la laissait en main, ce qui
    // etait precisement le symptome a corriger.
    //
    // Le chargement passe desormais par HeroState.ResetAll, qui cascade vers
    // ForceReset. Un seul chemin, celui que le projet utilise deja au debut d une
    // partie. Voir SaveGuard.

    private void SetLocked(bool locked)
    {
        IsAnimating = locked;
        if (HeroState.Instance != null)
            HeroState.Instance.SetLockedPhase(locked, HeroPhase.Attacking,
                "HeroCombat.SetLocked=" + locked);
        Debug.Log("<color=#FF00FF>[HeroCombat]</color> SetLocked(" + locked + ")");
    }

    private void UpdateFacing(EnemyInstance enemy)
    {
        if (enemy == null || HeroController.Instance == null) return;
        _facingRight = enemy.transform.position.x
                    >= HeroController.Instance.transform.position.x;
    }

    private void ShowIdle()
    {
        // 6m-2 : un dormeur ne reprend pas le sprite de combat tant qu il dort.
        if (IsSleeping) return;

        // 6k1b : un mort ne revient pas au repos de combat. Benoit avait vu le
        // heros reprendre le sprite idle en lancant une attaque : l action est
        // desormais refusee en amont, et si un autre chemin arrive jusqu ici, il
        // repose le cadavre au lieu de le relever.
        var hsDead = HeroState.Instance;
        if (hsDead != null && hsDead.IsDead) { ShowDeadIdle(); return; }

        if (_sr != null && _combatIdleBody != null) _sr.sprite = _combatIdleBody;
        if (_weaponSr != null)
        {
            SetWeaponVisible(true);
            _weaponSr.sprite = _combatIdleWeapon;
        }
    }

    /// Joue une paire corps/arme en synchronisation.
    private IEnumerator PlayAnim(Sprite[] body, Sprite[] weapon, float frameTime)
    {
        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            SetFrame(body, weapon, i);
            yield return new WaitForSeconds(frameTime);
        }
    }

    /// Pose la frame i du corps et de l arme (arme = null si pas de sprite à cet index).
    // =========================================================================
    // Chute mortelle (chantier ⑥ 6k1)
    // =========================================================================

    /// <summary>
    /// La chute mortelle est-elle en train de jouer ? C est ce que la sequence de
    /// mort attend — plutot qu une duree calculee de son cote, qui se desynchroniserait
    /// au premier reglage d images.
    /// </summary>
    [Tooltip("Sprite tenu une fois la chute finie, regard a droite. Vide : la " +
             "derniere image de la chute reste affichee.")]
    [SerializeField] private Sprite _deadIdleRight;
    [Tooltip("Idem, regard a gauche.")]
    [SerializeField] private Sprite _deadIdleLeft;

    // =========================================================================
    // Sommeil (chantier 6m-2) — boucle de face, reglable dans l'inspecteur
    // =========================================================================

    [Header("Sommeil (6m-2)")]
    [Tooltip("Images de la boucle de sommeil, de face. Le NOMBRE de frames = la " +
             "taille de ce tableau (regle-la dans l'inspecteur). Vide : la pose " +
             "courante est conservee comme placeholder.")]
    [SerializeField] private Sprite[] _sleepFrames;
    [Tooltip("Duree d'affichage de chaque image de sommeil (secondes).")]
    [SerializeField, Range(0.03f, 1f)] private float _sleepFrameTime = 0.15f;

    public bool IsPlayingDeath { get; private set; }

    /// <summary>Le heros dort-il ? Garde interne : empeche ShowIdle de relever le dormeur.</summary>
    public bool IsSleeping { get; private set; }

    /// <summary>
    /// 6k2 : le sens dans lequel le heros regarde — donc celui de la chute, puisque
    /// PlayDeath choisit son animation dessus. Le registre des morts le lit juste
    /// avant la chute pour savoir quel skull poser.
    /// </summary>
    public bool FaceDroite => _facingRight;

    /// <summary>
    /// Pose l image du mort au repos : le « dead idle ». Si aucun sprite n est
    /// renseigne, on ne touche a RIEN — la derniere image de la chute reste donc
    /// en place, ce qui est exactement le rendu voulu.
    ///
    /// C est le seul point par lequel le cadavre reprend un sprite, et les deux
    /// retours a l idle (ShowIdle ici, SetIdleSprite dans HeroController) y
    /// renvoient au lieu de ressusciter le heros.
    /// </summary>
    public void ShowDeadIdle()
    {
        SetWeaponVisible(false);
        _weaponOut = false;
        _objectOut = false;

        Sprite s = _facingRight ? _deadIdleRight : _deadIdleLeft;
        if (s == null) s = _facingRight ? _deadIdleLeft : _deadIdleRight;
        if (s != null && _sr != null) _sr.sprite = s;
    }

    // =========================================================================
    // Sommeil (chantier 6m-2)
    //
    // Meme principe que la chute mortelle : on arrete d abord toute coroutine
    // d anim en cours (StopAllCoroutines), puis on boucle les images de sommeil
    // jusqu au reveil. L arme est rangee — on ne dort pas l epee a la main.
    //
    // Si aucune image n est reglee, la pose courante reste affichee : c est la
    // pose provisoire de la sous-etape 6m-2a, remplacee par tes frames quand tu
    // les assignes (6m-3). RestController reste identique dans les deux cas.
    // =========================================================================

    public void ShowSleeping()
    {
        IsSleeping = true;
        StopAllCoroutines();
        _activeHitCoroutine = null;
        SetWeaponVisible(false);
        _weaponOut = false;
        _objectOut = false;
        StartCoroutine(SleepLoop());
    }

    private IEnumerator SleepLoop()
    {
        // Pas d images : on garde le sprite courant (placeholder) et on ne boucle rien.
        if (_sleepFrames == null || _sleepFrames.Length == 0) yield break;

        int i = 0;
        while (true)
        {
            if (_sr != null && _sleepFrames[i] != null) _sr.sprite = _sleepFrames[i];
            if (_weaponSr != null) _weaponSr.sprite = null;
            i = (i + 1) % _sleepFrames.Length;
            yield return new WaitForSeconds(_sleepFrameTime);
        }
    }

    public void StopSleeping()
    {
        if (!IsSleeping) return;
        IsSleeping = false;
        StopAllCoroutines();
        // Le retour a l idle est fait par l appelant (HeroController.TeleportToCave
        // puis SetIdleSprite au reveil) : ce composant ne ressuscite pas un sprite
        // de combat de lui-meme.
    }

    /// <summary>
    /// Joue la chute mortelle, une fois, et TIENT la derniere image.
    ///
    /// ─── POURQUOI ELLE ARRETE TOUT D ABORD ───
    ///
    /// Le coup qui tue arrive forcement pendant quelque chose : un heurt, une
    /// attaque, un rengainage. Ces coroutines reposeraient l idle a leur terme, par-
    /// dessus le cadavre. On les arrete donc avant de commencer — et comme elles
    /// vivent toutes sur ce composant, StopAllCoroutines suffit.
    ///
    /// ─── POURQUOI EN TEMPS REEL ───
    ///
    /// La fin de la sequence remettra timeScale a zero. Si cette animation dependait
    /// du temps de jeu, il suffirait qu autre chose mette le jeu en pause pour
    /// qu elle se figeat a mi-chute. WaitForSecondsRealtime l en rend immune.
    ///
    /// Si aucun sprite n est renseigne, la methode ne fait rien et se termine
    /// aussitot : la sequence enchaine sur le game over sans attendre, c est-a-dire
    /// exactement le comportement d avant. Rien ne reste bloque faute de reglage.
    /// </summary>
    public void PlayDeath()
    {
        if (IsPlayingDeath) return;

        // Le drapeau est pose ICI, avant de lancer la coroutine, et pas dedans.
        //
        // Unity execute le debut d une coroutine des le StartCoroutine, donc le poser
        // dans DeathAnimation marcherait. Mais la sequence de mort attend ce drapeau
        // juste apres cet appel : le faire dependre d un detail du moteur, c est se
        // reposer sur une subtilite au lieu d une garantie. Ici, l ordre est a nous.
        IsPlayingDeath = true;

        StopAllCoroutines();
        _activeHitCoroutine = null;
        StartCoroutine(DeathAnimation());
    }

    private System.Collections.IEnumerator DeathAnimation()
    {
        // La machine a etats autorise Dead depuis toutes les phases : c etait prevu
        // des sa conception, et personne ne s en etait encore servi.
        HeroState.Instance?.SM?.TryTransitionTo(HeroPhase.Dead, "chute mortelle");

        // Une seule serie renseignee sert dans les deux sens.
        Sprite[] body = _facingRight ? _deathRight : _deathLeft;
        if (body == null || body.Length == 0) body = _facingRight ? _deathLeft : _deathRight;

        // On meurt desarme : l arme ne doit pas rester en main sur le cadavre.
        SetWeaponVisible(false);
        _weaponOut = false;
        _objectOut = false;

        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            SetFrame(body, null, i);
            yield return new WaitForSecondsRealtime(_deathFrameTime);
        }

        // Et on s arrete la. Pas de ShowIdle, pas de SetIdleFacing : le heros est
        // mort. ShowDeadIdle pose le sprite de mort au repos s il est renseigne,
        // et sinon ne touche a rien — la derniere image de la chute tient.
        ShowDeadIdle();
        IsPlayingDeath = false;
    }

    private void SetFrame(Sprite[] body, Sprite[] weapon, int i)
    {
        if (_sr != null && body != null && i < body.Length && body[i] != null)
            _sr.sprite = body[i];
        if (_weaponSr != null)
            _weaponSr.sprite = (weapon != null && i < weapon.Length) ? weapon[i] : null;
    }

    private void SetWeaponVisible(bool visible)
    {
        if (_weaponSr != null) _weaponSr.enabled = visible;
    }

    /// Récupère un tableau d arme (droite/gauche) depuis le WeaponVisualSet courant.
    private Sprite[] WeaponArr(bool right,
        System.Func<WeaponVisualSet, Sprite[]> pickRight,
        System.Func<WeaponVisualSet, Sprite[]> pickLeft)
    {
        if (_weapon == null) return null;
        return right ? pickRight(_weapon) : pickLeft(_weapon);
    }

    private Sprite GetLast(Sprite[] arr)
    {
        if (arr == null) return null;
        for (int i = arr.Length - 1; i >= 0; i--)
            if (arr[i] != null) return arr[i];
        return null;
    }
}
