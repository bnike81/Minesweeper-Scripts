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
    }

    private void OnEnable() => EventBus.Subscribe<OnPlayerDamaged>(OnPlayerDamaged);
    private void OnDisable() => EventBus.Unsubscribe<OnPlayerDamaged>(OnPlayerDamaged);

    private void Update()
    {
        // Touche E : switch d arme (action gratuite, début de tour, hors combat).
        if (Keyboard.current != null && Keyboard.current[Key.E].wasPressedThisFrame)
            SwitchWeapon();

        // Anti-glitch : dès que le héros se déplace, on range le calque arme de la sélection
        // (le corps repasse en marche/idle via HeroController ; le calque ne doit pas flotter).
        if (_weaponOut && !IsInCombat && !IsAnimating
            && HeroState.Instance != null && HeroState.Instance.IsMoving)
        {
            SetWeaponVisible(false);
            _weaponOut = false;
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