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

    // HC-c1 : calque arme (_weaponSr) + visuel d'arme (_weapon) deplaces sur HeroSpriteAnimator.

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

    // HC-b : le javelot planté (_javelinPlantedItem/_javelinPlantChance) est parti sur
    // HeroRangedCombat avec TryPlantJavelin. La RECUPERATION (CanRecoverJavelin/
    // TryRecoverJavelin) reste ici : elle touche le profil d'ammo _javelin.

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


    // HC-c1 : tous les sprites de corps (degaine/attaque1/attaque2/rengaine/heurt) deplaces sur HeroSpriteAnimator.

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

    // HC-a : les sprites de mort (_deathRight/_deathLeft/_deathFrameTime) sont partis
    // sur HeroPoses, avec dead-idle et sommeil.

    // =========================================================================
    // Frames de heurt (1-based) et timings
    // =========================================================================

    [Header("=== Frame de heurt (1-based) ===")]
    [Tooltip("Frame de l attaque 1 où les dégâts sont infligés.")]
    [SerializeField, Min(1)] private int _attack1HitFrame = 5;
    [Tooltip("Frame de l attaque 2 où les dégâts sont infligés.")]
    [SerializeField, Min(1)] private int _attack2HitFrame = 7;

    // HC-c1 : timings d'anim combat deplaces sur HeroSpriteAnimator.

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

    /// <summary>Une arme à distance (arc/javelot) est-elle équipée ?</summary>
    public bool IsRangedEquipped =>
        CurrentWeapon == HeroWeapon.Bow || CurrentWeapon == HeroWeapon.Javelin;

    /// <summary>Portée (cases, Chebyshev) de l arme à distance courante. 1 si mêlée.</summary>
    public int CurrentWeaponRange =>
        CurrentWeapon == HeroWeapon.Javelin ? (_javelin != null ? _javelin.range : 3)
      : CurrentWeapon == HeroWeapon.Bow ? (_bow != null ? _bow.range : 4)
      : 1;

    // HC-b : overlay de visée déplacé sur HeroRangedCombat. Façade ci-dessous.
    public bool AimOverlayEnabled => _ranged != null && _ranged.AimOverlayEnabled;
    public void ToggleAimOverlay() => _ranged?.ToggleAimOverlay();
    public void DisableAimOverlay() => _ranged?.DisableAimOverlay();

    // =========================================================================
    // Categorie de selection + objets deposables : etat, selection, pose
    // =========================================================================

    /// <summary>Categorie active : Armes (epee/arc/javelot) ou Objets deposables.</summary>
    public SelectionCategory Category { get; private set; } = SelectionCategory.Weapons;

    /// <summary>Index de l'objet deposable MEMORISE (conserve a travers les bascules).</summary>
    public int CurrentDeployableIndex { get; private set; } = 0;

    /// <summary>Un objet deposable est-il tenu (sorti) via la selection ?</summary>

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
            _anim.WeaponOut = true; _anim.ObjectOut = false;
        }
        else
        {
            yield return StartCoroutine(DrawObjectMemorized(right));
            _anim.ObjectOut = true; _anim.WeaponOut = false;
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
        _anim.ObjectOut = true;
        SetLocked(false);
        PublishSelection();
    }

    // Rengaine ce qui est actuellement visible (selon la categorie courante).
    private IEnumerator SheatheCurrentVisible(bool right)
    {
        if (Category == SelectionCategory.Weapons)
        {
            if (_anim.WeaponOut || IsInCombat)
            {
                GetSelProfile(CurrentWeapon, right, out _, out var sheathBody, out var layer);
                var sheathLayer = LayerArr(layer, right, s => s.sheathRight, s => s.sheathLeft);
                SetWeaponVisible(true);
                yield return StartCoroutine(_anim.PlayAnim(sheathBody, sheathLayer, _anim.SheathFrameTime));
            }
        }
        else
        {
            if (_anim.ObjectOut)
            {
                var p = CurrentDeployable;
                var sBody = _anim.ObjectSheath(right); // anim CORPS partagee
                var vis = p != null ? p.visual : null;                      // calque OBJET (asset)
                var sLayer = vis != null ? (right ? vis.sheathRight : vis.sheathLeft) : null;
                SetWeaponVisible(true);
                yield return StartCoroutine(_anim.PlayAnim(sBody, sLayer, _anim.SheathFrameTime));
            }
        }
    }

    private IEnumerator DrawWeaponMemorized(bool right)
    {
        GetSelProfile(CurrentWeapon, right, out var drawBody, out _, out var layer2);
        var drawLayer = LayerArr(layer2, right, s => s.drawRight, s => s.drawLeft);
        SetWeaponVisible(true);
        yield return StartCoroutine(_anim.PlayAnim(drawBody, drawLayer, _anim.DrawFrameTime));
    }

    private IEnumerator DrawObjectMemorized(bool right)
    {
        var p = CurrentDeployable;
        if (p == null) { SetWeaponVisible(false); yield break; }
        var dBody = _anim.ObjectDraw(right);        // anim CORPS partagee
        var vis = p.visual;                                            // calque OBJET (asset)
        var dLayer = vis != null ? (right ? vis.drawRight : vis.drawLeft) : null;
        SetWeaponVisible(true);
        yield return StartCoroutine(_anim.PlayAnim(dBody, dLayer, _anim.DrawFrameTime));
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
        _anim.ObjectOut = false;   // l'objet a ete deploye : plus en main (pas de rengaine)
        yield return StartCoroutine(DrawWeaponMemorized(right));   // degaine l'arme memorisee
        _anim.WeaponOut = true;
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
    public bool HasAmmo()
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

    public void ConsumeAmmo()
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
    private HeroPoses _poses;                 // HC-a : poses (mort / dead-idle / sommeil)
    private HeroRangedCombat _ranged;         // HC-b : tir (arc / javelot) + overlay de visée
    private HeroSpriteAnimator _anim;         // HC-c1 : autorite du rendu / animations
    private EnemyInstance _currentEnemy;
    private Coroutine _activeHitCoroutine;

    // Avancée d attaque : position de repos à restaurer si l attaque est interrompue.
    private Vector3 _lungeOrigin;
    private bool _lunging = false;

    /// <summary>Permet de changer l arme plus tard (équipement).</summary>
    public void SetWeapon(WeaponVisualSet weapon) => _anim?.SetWeapon(weapon);

    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    private void Start()
    {
        _anim = GetComponent<HeroSpriteAnimator>();          // HC-c1
        if (_anim == null) Debug.LogError("[HeroCombat] HeroSpriteAnimator manquant sur le GO!");
        _poses = GetComponent<HeroPoses>();                  // HC-a
        if (_poses == null) Debug.LogError("[HeroCombat] HeroPoses manquant sur le GO!");
        _ranged = GetComponent<HeroRangedCombat>();          // HC-b
        if (_ranged == null) Debug.LogError("[HeroCombat] HeroRangedCombat manquant sur le GO!");
        SetWeaponVisible(false); // désarmé au repos (via facade -> animateur)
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
        if ((_anim.WeaponOut || _anim.ObjectOut) && !IsInCombat && !IsAnimating
            && HeroState.Instance != null && HeroState.Instance.IsMoving)
        {
            SetWeaponVisible(false);
            _anim.WeaponOut = false;
            _anim.ObjectOut = false;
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
        Sprite[] body = _anim.SwordHit(lookRight);
        Sprite[] weapon;
        if (IsInCombat)
        {
            weapon = _anim.WeaponArr(lookRight, w => w.hitRight, w => w.hitLeft);
            SetWeaponVisible(true);
        }
        else
        {
            weapon = null;
            SetWeaponVisible(false);
            _anim.WeaponOut = false; // le heurt désarmé range la pose de sélection
        }

        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            SetFrame(body, weapon, i);
            yield return new WaitForSeconds(_anim.HitFrameTime);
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
        if (_anim.WeaponOut || IsInCombat)
        {
            GetSelProfile(CurrentWeapon, right, out _, out var sheathBody, out var layer);
            var sheathLayer = LayerArr(layer, right, s => s.sheathRight, s => s.sheathLeft);
            SetWeaponVisible(true);
            yield return StartCoroutine(_anim.PlayAnim(sheathBody, sheathLayer, _anim.SheathFrameTime));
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
        yield return StartCoroutine(_anim.PlayAnim(drawBody, drawLayer, _anim.DrawFrameTime));
        _anim.WeaponOut = true;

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
                drawBody = _anim.SwordDraw(right);
                sheathBody = _anim.SwordSheath(right);
                layer = _anim.MeleeWeaponVisual;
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
    // HC-b : le tir (FireRanged + sequence + impact + javelot plante) est parti
    // sur HeroRangedCombat. Facade ci-dessous ; les services (munitions, stats,
    // SetLocked, NotifyActionComplete...) restent exposes par le coeur.
    public void FireRanged(Vector2Int cell, Vector3 toWorld) => _ranged?.FireRanged(cell, toWorld);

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

    // HC-b : RevealImpactCell / ShakeImpactCell / EnemyAtCell sont partis sur
    // HeroRangedCombat (effets d'impact, ranged-only). GetRangedStats reste
    // (lit les profils _bow/_javelin du coeur) et est expose.
    public void GetRangedStats(HeroWeapon w, out ProjectileType projType, out int dmgHalves)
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
        _anim.WeaponOut = false; // la sélection cède la main au combat

        // La dégaine fait apparaître l arme.
        SetWeaponVisible(true);
        Sprite[] drawBody = _anim.SwordDraw(_facingRight);
        Sprite[] drawWeapon = _anim.WeaponArr(_facingRight, w => w.drawRight, w => w.drawLeft);
        yield return StartCoroutine(_anim.PlayAnim(drawBody, drawWeapon, _anim.DrawFrameTime));

        _combatIdleBody = _anim.GetLast(drawBody);
        _combatIdleWeapon = _anim.GetLast(drawWeapon);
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
            body = _anim.SwordAttack1(_facingRight);
            weapon = _anim.WeaponArr(_facingRight, w => w.attack1Right, w => w.attack1Left);
            ft = _anim.Attack1FrameTime;
            hitFrame = _attack1HitFrame;
            _useAttack2Next = true;
        }
        else
        {
            body = _anim.SwordAttack2(_facingRight);
            weapon = _anim.WeaponArr(_facingRight, w => w.attack2Right, w => w.attack2Left);
            ft = _anim.Attack2FrameTime;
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

        Sprite[] sheathBody = _anim.SwordSheath(_facingRight);
        Sprite[] sheathWeapon = _anim.WeaponArr(_facingRight, w => w.sheathRight, w => w.sheathLeft);
        yield return StartCoroutine(_anim.PlayAnim(sheathBody, sheathWeapon, _anim.SheathFrameTime));

        IsInCombat = false;
        _currentEnemy = null;
        _anim.WeaponOut = false;
        SetWeaponVisible(false); // arme rangée

        SetLocked(false);
        HeroController.Instance?.SetIdleSprite();

        onDone?.Invoke();
        // NotifyActionComplete déféré au déplacement (MoveAlongSegments).
    }

    // =========================================================================
    // Signal TurnManager
    // =========================================================================

    public void NotifyActionComplete()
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
        _anim.WeaponOut = false;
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

    public void SetLocked(bool locked)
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

        _anim.SetBodySprite(_combatIdleBody);
        _anim.SetWeaponVisible(true);
        _anim.SetWeaponSprite(_combatIdleWeapon);
    }

    // HC-a : dead-idle (_deadIdleRight/_deadIdleLeft) et sommeil (_sleepFrames/
    // _sleepFrameTime) sont partis sur HeroPoses, avec IsPlayingDeath / IsSleeping
    // (exposes en facade plus bas). FaceDroite reste ici : le coeur possede le facing.

    /// <summary>
    /// 6k2 : le sens dans lequel le heros regarde — donc celui de la chute, puisque
    /// PlayDeath choisit son animation dessus. Le registre des morts le lit juste
    /// avant la chute pour savoir quel skull poser.
    /// </summary>
    public bool FaceDroite => _facingRight;
    public void SetFacing(bool right) { _facingRight = right; }   // HC-b : écrit par HeroRangedCombat
    public float AttackLunge => _attackLunge;                     // HC-b : lu par HeroRangedCombat

    // HC-a : les poses (ShowDeadIdle / ShowSleeping / StopSleeping / PlayDeath) sont
    // parties sur HeroPoses. Le coeur garde la facade publique (API inchangee pour
    // SaveGuard, RestController, HeroController, DeathSequence...) + les primitives
    // de dessin que HeroPoses utilise.
    public void ShowDeadIdle() => _poses?.ShowDeadIdle();
    public void ShowSleeping() => _poses?.ShowSleeping();
    public void StopSleeping() => _poses?.StopSleeping();
    public void PlayDeath() => _poses?.PlayDeath();
    public bool IsPlayingDeath => _poses != null && _poses.IsPlayingDeath;
    public bool IsSleeping => _poses != null && _poses.IsSleeping;

    // Primitives de dessin exposees pour les composants d'anim (HeroPoses, puis
    // les suivants). Le coeur reste seul proprietaire des SpriteRenderer + facing.
    public void SetBodySprite(Sprite s) => _anim?.SetBodySprite(s);
    public void ClearWeaponAndObject() => _anim?.ClearWeaponAndObject();

    /// <summary>Coupe TOUTES les anims de combat (coeur + composants d'anim) avant
    /// une pose, sinon une anim en cours repeindrait l'idle par-dessus le cadavre.
    /// Grandit a chaque extraction (comme StopHeroCoroutines pour HeroController).</summary>
    public void StopCombatAnimations()
    {
        StopAllCoroutines();
        _activeHitCoroutine = null;
        _poses?.StopAllCoroutines();
    }

    public void SetFrame(Sprite[] body, Sprite[] weapon, int i) => _anim?.SetFrame(body, weapon, i);

    public void SetWeaponVisible(bool visible) => _anim?.SetWeaponVisible(visible);


}
