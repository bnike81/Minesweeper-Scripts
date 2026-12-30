using UnityEngine;
using System.Collections;
using UnityEngine.InputSystem;

/// <summary>
/// Profil d une arme NON corps-à-corps (arc, javelot) pour la SÉLECTION : son animation de
/// corps dégaine/rengaine (frame counts propres) + son calque arme (WeaponVisualSet). L épée
/// réutilise les tableaux de corps de HeroSpriteAnimator + son WeaponVisualSet.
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
/// degaine/rengaine (PARTAGEE sur HeroSpriteAnimator) + calque d'objet tenu (sprites lus au meme
/// index que le corps), mode de pose, portee, couleur d'overlay et prefab d'effet instancie a la pose.
/// </summary>
[System.Serializable]
public class DeployableProfile
{
    public string label = "Objet";

    [Header("Visuel de l'objet (asset independant - calque objet degaine/rengaine)")]
    [Tooltip("DeployableVisualSet : sprites du calque objet, combines avec l'anim corps objet " +
             "PARTAGEE de HeroSpriteAnimator. Un asset par objet (piege, fumigene, ...).")]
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
/// HeroLoadout — HC-c2 (refactor pre-alpha). Composant extrait de HeroCombat.
///
/// Autorite unique de l'EQUIPEMENT du heros : la selection d'arme (cycle epee → arc →
/// javelot), la bascule de categorie (armes ↔ objets), le cycle et la pose des objets
/// deposables, le systeme de munitions (arc/javelot/objets) et les barres HUD associees.
///
/// Il ne parle qu'a deux voisins :
///   - VERS LE BAS : HeroSpriteAnimator (_anim) pour toute l'animation degaine/rengaine.
///   - VERS LE HAUT : HeroCombat (_combat) pour le facing (FaceDroite/SetFacing), l'etat
///     de combat (IsInCombat/IsAnimating) et le verrou (SetLocked). Aucun lien direct avec
///     le combat melee : la selection et le melee sont independants.
///
/// HeroCombat garde une facade publique (CurrentWeapon, Category, SwitchWeapon,
/// TryPlaceDeployable, HasAmmo, GetRangedStats...) qui delegue ici, pour que les appelants
/// externes (HUD, HeroInputRouter, HeroInteraction, HeroRangedCombat) ne changent pas.
///
/// A placer sur le MEME GameObject que HeroCombat / HeroSpriteAnimator.
/// </summary>
public class HeroLoadout : MonoBehaviour
{
    [Header("=== Sélection d'armes (touche E / bouton HUD) ===")]
    [Tooltip("Profil de l ARC (dégaine/rengaine propres + calque arme). Épée = tableaux de " +
             "corps de HeroSpriteAnimator + son WeaponVisualSet.")]
    [SerializeField]
    private HeroWeaponProfile _bow = new HeroWeaponProfile
    { label = "Arc", range = 4, damageHearts = 1f, projectile = ProjectileType.HeroArrow };
    [Tooltip("Profil du JAVELOT (dégaine/rengaine propres + calque arme).")]
    [SerializeField]
    private HeroWeaponProfile _javelin = new HeroWeaponProfile
    { label = "Javelot", range = 3, damageHearts = 1f, projectile = ProjectileType.HeroJavelin };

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

    // =========================================================================
    // Refs voisins
    // =========================================================================

    private HeroCombat _combat;             // facing / etat combat / verrou (vers le haut)
    private HeroSpriteAnimator _anim;       // animation degaine/rengaine (vers le bas)

    // =========================================================================
    // Etat de selection
    // =========================================================================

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

    /// <summary>Categorie active : Armes (epee/arc/javelot) ou Objets deposables.</summary>
    public HeroCombat.SelectionCategory Category { get; private set; } = HeroCombat.SelectionCategory.Weapons;

    /// <summary>Index de l'objet deposable MEMORISE (conserve a travers les bascules).</summary>
    public int CurrentDeployableIndex { get; private set; } = 0;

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
        Category == HeroCombat.SelectionCategory.Objects && DeployOverlayEnabled && CurrentDeployable != null;

    public HeroCombat.DeployPlaceMode CurrentDeployMode =>
        CurrentDeployable != null ? CurrentDeployable.placeMode : HeroCombat.DeployPlaceMode.Adjacent;
    public int CurrentDeployRange =>
        CurrentDeployable != null ? CurrentDeployable.range : 1;
    public Color DeployOverlayColor =>
        CurrentDeployable != null ? CurrentDeployable.overlayColor : new Color(1f, 0.55f, 0.1f, 1f);

    // =========================================================================
    // Cycle de vie
    // =========================================================================

    private void Awake()
    {
        _combat = GetComponent<HeroCombat>();
        if (_combat == null) Debug.LogError("[HeroLoadout] HeroCombat manquant sur le GO!");
        _anim = GetComponent<HeroSpriteAnimator>();
        if (_anim == null) Debug.LogError("[HeroLoadout] HeroSpriteAnimator manquant sur le GO!");
    }

    private void Start()
    {
        InitAmmo();
        PublishBothBars();
    }

    private void OnEnable()
    {
        // Reset du droit de pose : un nouvel acte principal du heros ouvre un nouveau "tour".
        EventBus.Subscribe<OnHeroActionComplete>(OnHeroActed);
        EventBus.Subscribe<OnHeroActionPerformed>(OnHeroActedPerf);
    }
    private void OnDisable()
    {
        EventBus.Unsubscribe<OnHeroActionComplete>(OnHeroActed);
        EventBus.Unsubscribe<OnHeroActionPerformed>(OnHeroActedPerf);
    }

    private void OnHeroActed(OnHeroActionComplete e) => _deployUsedThisTurn = false;
    private void OnHeroActedPerf(OnHeroActionPerformed e) => _deployUsedThisTurn = false;

    private void Update()
    {
        // Touches de selection (E et F suffisent : la 1ere pression FOCUS la categorie
        // en restaurant l'item memorise, la 2e CYCLE dans cette categorie) :
        //   E -> armes  : focus Armes si on est en Objets, sinon cycle l'arme suivante.
        //   F -> objets : focus Objets si on est en Armes, sinon cycle l'objet suivant.
        // S3 (fatigue) : épuisé → aucune sélection/changement d arme ni d objet (touches E/F).
        // SwitchWeapon() est déjà verrouillé via CanSwitchNow→CanMove, mais la bascule de
        // catégorie et le cycle d objet ne passent pas par là : on gate l entrée d un coup ici.
        var kb = Keyboard.current;
        if (kb != null && !StatusHolder.HeroActionsBlocked)
        {
            if (kb[Key.E].wasPressedThisFrame)
            {
                if (Category == HeroCombat.SelectionCategory.Objects) SwitchCategoryTo(HeroCombat.SelectionCategory.Weapons);
                else SwitchWeapon();
            }
            if (kb[Key.F].wasPressedThisFrame)
            {
                if (Category == HeroCombat.SelectionCategory.Weapons) SwitchCategoryTo(HeroCombat.SelectionCategory.Objects);
                else CycleDeployable();
            }
        }

        // C8.1 — CTRL bascule l'accroupissement. Hors du gate E/F ci-dessus car la règle est
        // différente : SE RELEVER est toujours permis (même épuisé/bloqué) ; S'ACCROUPIR n'est
        // permis qu'en MODE LIBRE (hors combat ET hors perception). En confrontation, CTRL ne
        // peut donc que relever, jamais accroupir (le relevé d'office au repérage est géré par
        // TurnManager).
        if (kb != null && (kb[Key.LeftCtrl].wasPressedThisFrame || kb[Key.RightCtrl].wasPressedThisFrame))
        {
            if (StatusHolder.HeroIsCrouched)
            {
                StatusHolder.StandUp();
            }
            else
            {
                var tm = TurnManager.Instance;
                bool freeMode = tm == null || (!tm.IsActive && !tm.HeroPerceived);
                if (freeMode) StatusHolder.Crouch();
            }
        }

        // Anti-glitch : des que le héros se déplace, on range le calque tenu (arme OU objet).
        if (_anim != null && (_anim.WeaponOut || _anim.ObjectOut)
            && _combat != null && !_combat.IsInCombat && !_combat.IsAnimating
            && HeroState.Instance != null && HeroState.Instance.IsMoving)
        {
            _anim.SetWeaponVisible(false);
            _anim.WeaponOut = false;
            _anim.ObjectOut = false;
        }
    }

    // =========================================================================
    // Bascule de categorie + cycle d'objets (touches D / E / F)
    // =========================================================================

    /// <summary>Bascule vers une categorie (focus) : rengaine le courant, degaine l'item MEMORISE
    /// de la categorie cible. Ne CYCLE jamais (E/F focus la categorie d'abord, cyclent ensuite).</summary>
    public void SwitchCategoryTo(HeroCombat.SelectionCategory target)
    {
        if (target == Category) return;
        if (!CanSwitchNow()) return;
        // En entrant dans la categorie Objets, l'overlay de pose s'affiche DIRECTEMENT
        // (mode pose actif d'emblee) pour ne pas se deplacer en croyant poser.
        if (target == HeroCombat.SelectionCategory.Objects) DeployOverlayEnabled = true;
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

    private IEnumerator SwitchCategoryRoutine(HeroCombat.SelectionCategory target)
    {
        _combat.SetLocked(true);
        bool right = _combat.FaceDroite;
        yield return StartCoroutine(SheatheCurrentVisible(right));
        Category = target;
        if (target == HeroCombat.SelectionCategory.Weapons)
        {
            yield return StartCoroutine(DrawWeaponMemorized(right));
            _anim.WeaponOut = true; _anim.ObjectOut = false;
        }
        else
        {
            yield return StartCoroutine(DrawObjectMemorized(right));
            _anim.ObjectOut = true; _anim.WeaponOut = false;
        }
        _combat.SetLocked(false);
        PublishSelection();
    }

    private IEnumerator CycleDeployableRoutine()
    {
        _combat.SetLocked(true);
        bool right = _combat.FaceDroite;
        yield return StartCoroutine(SheatheCurrentVisible(right)); // categorie Objets
        CurrentDeployableIndex = (CurrentDeployableIndex + 1) % _deployables.Length;
        yield return StartCoroutine(DrawObjectMemorized(right));
        _anim.ObjectOut = true;
        _combat.SetLocked(false);
        PublishSelection();
    }

    // Rengaine ce qui est actuellement visible (selon la categorie courante).
    private IEnumerator SheatheCurrentVisible(bool right)
    {
        if (Category == HeroCombat.SelectionCategory.Weapons)
        {
            if (_anim.WeaponOut || _combat.IsInCombat)
            {
                GetSelProfile(CurrentWeapon, right, out _, out var sheathBody, out var layer);
                var sheathLayer = LayerArr(layer, right, s => s.sheathRight, s => s.sheathLeft);
                _anim.SetWeaponVisible(true);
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
                _anim.SetWeaponVisible(true);
                yield return StartCoroutine(_anim.PlayAnim(sBody, sLayer, _anim.SheathFrameTime));
            }
        }
    }

    private IEnumerator DrawWeaponMemorized(bool right)
    {
        GetSelProfile(CurrentWeapon, right, out var drawBody, out _, out var layer2);
        var drawLayer = LayerArr(layer2, right, s => s.drawRight, s => s.drawLeft);
        _anim.SetWeaponVisible(true);
        yield return StartCoroutine(_anim.PlayAnim(drawBody, drawLayer, _anim.DrawFrameTime));
        // Idle de combat partage = pose « arme en main » de l'arme COURANTE (corps + calque).
        GetSelProfile(CurrentWeapon, true, out var idleBodyR, out _, out var idleLayerSetR);
        GetSelProfile(CurrentWeapon, false, out var idleBodyL, out _, out var idleLayerSetL);
        _anim.SetCombatIdle(
            _anim.GetLast(idleBodyR), _anim.GetLast(LayerArr(idleLayerSetR, true, s => s.drawRight, s => s.drawLeft)),
            _anim.GetLast(idleBodyL), _anim.GetLast(LayerArr(idleLayerSetL, false, s => s.drawRight, s => s.drawLeft)));
        // Point 5 : la COURSE en combat suit desormais le set de l'arme COURANTE (ici layer2).
        _anim.SetCurrentWeaponSet(layer2);
    }

    private IEnumerator DrawObjectMemorized(bool right)
    {
        var p = CurrentDeployable;
        if (p == null) { _anim.SetWeaponVisible(false); yield break; }
        var dBody = _anim.ObjectDraw(right);        // anim CORPS partagee
        var vis = p.visual;                                            // calque OBJET (asset)
        var dLayer = vis != null ? (right ? vis.drawRight : vis.drawLeft) : null;
        _anim.SetWeaponVisible(true);
        yield return StartCoroutine(_anim.PlayAnim(dBody, dLayer, _anim.DrawFrameTime));
    }

    // =========================================================================
    // Barre d'interface (icone + compteur) selon la selection
    // =========================================================================

    // Les deux barres sont INDEPENDANTES (arme + objet, cote a cote) : on publie toujours les deux.
    private void PublishSelection() => PublishBothBars();
    private void PublishSelectionImmediate(HeroCombat.SelectionCategory cat) => PublishBothBars();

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

    // =========================================================================
    // Pose d'un objet deposable (action GRATUITE, 1/tour, avant l'action)
    // =========================================================================

    /// <summary>Peut-on poser maintenant ? Categorie Objets, pas deja pose ce tour, pas en anim,
    /// tour du heros (hors tour ennemi), objet + prefab valides.</summary>
    public bool CanDeployNow()
    {
        if (Category != HeroCombat.SelectionCategory.Objects) return false;
        if (_deployUsedThisTurn) return false;
        if (_combat != null && _combat.IsAnimating) return false;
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
        if (Category != HeroCombat.SelectionCategory.Objects)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> pas en categorie Objets"); return false; }
        if (_deployUsedThisTurn)
        { Debug.Log("<color=#FF6666>[DeployDiag]</color> deja pose ce tour (reset au prochain acte / deplacement)"); return false; }
        if (_combat != null && _combat.IsAnimating)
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

        bool valid = (p.placeMode == HeroCombat.DeployPlaceMode.Adjacent)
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

        if (p.placeMode == HeroCombat.DeployPlaceMode.Thrown)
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
        if (_combat != null) _combat.SetFacing(dx >= 0);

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
        PublishSelectionImmediate(HeroCombat.SelectionCategory.Weapons);   // la barre bascule sur l'arme
        StartCoroutine(ReturnToWeaponRoutine());
    }

    private IEnumerator ReturnToWeaponRoutine()
    {
        _combat.SetLocked(true);
        bool right = _combat.FaceDroite;
        Category = HeroCombat.SelectionCategory.Weapons;
        _anim.ObjectOut = false;   // l'objet a ete deploye : plus en main (pas de rengaine)
        yield return StartCoroutine(DrawWeaponMemorized(right));   // degaine l'arme memorisee
        _anim.WeaponOut = true;
        _combat.SetLocked(false);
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
        bool thrown = p != null && p.placeMode == HeroCombat.DeployPlaceMode.Thrown;
        if (!thrown)
        {
            if (c.IsCoastWater) return false;
            if (HeroCombat.CellHasEnemy(grid, cell.x, cell.y)) return false;
        }
        return true;
    }

    // =========================================================================
    // Munitions (arc / javelot / objets)
    // =========================================================================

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

    // =========================================================================
    // Sélection d armes — cycle épée → arc → javelot → épée (touche E / bouton HUD)
    // =========================================================================
    //
    // Action GRATUITE de début de tour : ne consomme pas le tour (pas de OnHeroActionComplete).
    // 1ᵉʳ appui : dégaine l arme courante (épée). Appui suivant : rengaine l arme sortie,
    // passe à la suivante, la dégaine → on voit toujours l arme équipée. Les frame counts
    // peuvent différer par arme (corps + calque jouées au même index, par arme).
    //
    // La sélection NE TOUCHE PAS l arme de combat (_weapon de l animateur) : zéro impact sur le
    // combat actuel. CurrentWeapon est mémorisé pour l étape « tir » (attaque à distance).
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
        // 6m-2 : DORMANCE. Point de passage unique de TOUTE sélection d'arme/objet
        // — touche E, touche F, clic sur l'icône (InventoryUI → SwitchWeapon) et
        // bascule de catégorie passent tous ici. Endormi, on refuse en amont : ni
        // changement d'icône (PublishSelectionImmediate/PublishAmmoFor viennent
        // APRÈS ce test), ni animation rengaine/dégaine (les coroutines aussi).
        // Même source de vérité que les autres gardes de sommeil : RestController.
        // (Le jour du « dormant passif » par ennemi, sa condition s'ajoute ici.)
        if (RestController.Instance != null && RestController.Instance.IsResting) return false;

        if (_combat != null && _combat.IsAnimating) return false;
        var hs = HeroState.Instance;
        if (hs == null || !hs.CanMove) return false;
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive && !tm.IsHeroTurn) return false;
        return true;
    }

    private IEnumerator SwitchRoutine()
    {
        _combat.SetLocked(true);
        bool right = _combat.FaceDroite;

        // 1) Rengainer l arme actuellement VISIBLE : soit une arme à distance sortie (sélection),
        //    soit l arme de combat affichée (en combat, l épée est dégainée). L épée hors combat
        //    n est pas "sortie" → rien à rengainer.
        if (_anim.WeaponOut || _combat.IsInCombat)
        {
            GetSelProfile(CurrentWeapon, right, out _, out var sheathBody, out var layer);
            var sheathLayer = LayerArr(layer, right, s => s.sheathRight, s => s.sheathLeft);
            _anim.SetWeaponVisible(true);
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
        _anim.SetWeaponVisible(true);
        yield return StartCoroutine(_anim.PlayAnim(drawBody, drawLayer, _anim.DrawFrameTime));
        // Idle de combat partage = pose « arme en main » de l'arme COURANTE (corps + calque).
        GetSelProfile(CurrentWeapon, true, out var idleBodyR, out _, out var idleLayerSetR);
        GetSelProfile(CurrentWeapon, false, out var idleBodyL, out _, out var idleLayerSetL);
        _anim.SetCombatIdle(
            _anim.GetLast(idleBodyR), _anim.GetLast(LayerArr(idleLayerSetR, true, s => s.drawRight, s => s.drawLeft)),
            _anim.GetLast(idleBodyL), _anim.GetLast(LayerArr(idleLayerSetL, false, s => s.drawRight, s => s.drawLeft)));
        // Point 5 : la COURSE en combat suit desormais le set de l'arme COURANTE (ici layer2).
        _anim.SetCurrentWeaponSet(layer2);
        _anim.WeaponOut = true;

        _combat.SetLocked(false);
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
            default: // Sword — réutilise les tableaux de corps de l animateur + son WeaponVisualSet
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
    // Stats de tir + javelot plante (lecture des profils arc/javelot)
    // =========================================================================
    //
    // HC-b : le tir lui-meme (FireRanged + sequence + impact) vit sur HeroRangedCombat ; il
    // demande ici (via la facade HeroCombat) les stats de l arme et la consommation de munitions.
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
}
