using UnityEngine;

/// <summary>Armes sélectionnables par le héros (cycle de sélection épée → arc → javelot).</summary>
public enum HeroWeapon { Sword, Bow, Javelin }

/// <summary>
/// HeroCombat v14 — COORDINATEUR du combat du heros (refactor pre-alpha termine, Tier 1).
///
/// Le god-object d origine a ete entierement decoupe en composants a responsabilite unique,
/// tous sur le MEME GameObject que ce coeur :
///   - HeroPoses           (HC-a)  : mort / dead-idle / sommeil.
///   - HeroRangedCombat    (HC-b)  : tir arc / javelot + overlay de visee.
///   - HeroSpriteAnimator  (HC-c1) : TOUTE l animation (calque arme, sprites corps/objet, timings).
///   - HeroLoadout         (HC-c2) : equipement (selection d arme, categorie, objets, munitions).
///   - HeroMelee           (HC-c3) : combat corps-a-corps (attaque, heurt recu, fuite).
///
/// Ce coeur ne contient plus de logique metier : il possede l ETAT PARTAGE (IsInCombat,
/// IsAnimating, facing) et expose des FACADES publiques qui delguent aux composants, pour que
/// les appelants externes (HeroInputRouter, HUD, HeroInteraction, EnemyInstance, SaveGuard,
/// DeathSequence...) continuent d appeler HeroCombat.Instance.X sans changement. Il porte aussi
/// le signal TurnManager, le verrou, le ForceReset et le CellHasEnemy statique.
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
    // État partagé (coeur)
    // =========================================================================

    public bool IsInCombat { get; private set; } = false;
    public bool IsAnimating { get; private set; } = false;

    /// <summary>Un heurt recu (flinch) est-il en cours ? -> HeroMelee.</summary>
    public bool IsFlinching => _melee != null && _melee.IsFlinching;

    /// <summary>Change l etat de combat. Ecrit par HeroMelee (degaine / fuite).</summary>
    public void SetInCombat(bool inCombat) { IsInCombat = inCombat; }

    private bool _facingRight = true;

    /// <summary>
    /// 6k2 : le sens dans lequel le heros regarde — donc celui de la chute, puisque
    /// PlayDeath choisit son animation dessus. Le coeur est le SEUL proprietaire du facing ;
    /// HeroMelee / HeroLoadout / HeroRangedCombat le lisent/ecrivent via ces accesseurs.
    /// </summary>
    public bool FaceDroite => _facingRight;
    public void SetFacing(bool right) { _facingRight = right; }

    /// <summary>
    /// Oriente le héros pour faire FACE à un ennemi (source de vérité unique de l'orientation
    /// en confrontation). S'il y a un décalage horizontal, on regarde vers l'ennemi. Alignés
    /// VERTICALEMENT (dx=0, l'un au-dessus/dessous de l'autre), on se met en MIROIR de son regard
    /// — sinon les deux regarderaient du même côté. L'ennemi reste la référence : il décide son
    /// propre regard, le héros s'y adapte. Appelé à l'attaque, la parade, l'esquive et au rebond.
    /// </summary>
    public void FaceEnemy(EnemyInstance enemy)
    {
        var hero = HeroController.Instance;
        if (enemy == null || hero == null) return;
        int dx = enemy.GridX - hero.GridPosition.x;
        int dy = enemy.GridY - hero.GridPosition.y;
        // Combat (sprites côté, gauche/droite) : vers l'ennemi, ou MIROIR de son regard si aligné
        // verticalement (dx=0) → ennemi regarde à droite ⇒ héros à gauche, et inversement.
        SetFacing(dx != 0 ? dx > 0 : !enemy.FacingRight);
        // Idle 4-directions (_lastDir de l'animateur) : vers l'ennemi (haut/bas/gauche/droite).
        // Nécessaire pour que l'idle (combat OU hors combat) suive la dernière confrontation.
        hero.SetFacingDir(new Vector2Int(dx, dy));
    }

    // =========================================================================
    // FACADES EQUIPEMENT (HC-c2) — delguent a HeroLoadout
    // =========================================================================

    public HeroWeapon CurrentWeapon => _loadout != null ? _loadout.CurrentWeapon : HeroWeapon.Sword;
    public bool IsRangedEquipped => _loadout != null && _loadout.IsRangedEquipped;
    public int CurrentWeaponRange => _loadout != null ? _loadout.CurrentWeaponRange : 1;
    public SelectionCategory Category => _loadout != null ? _loadout.Category : SelectionCategory.Weapons;
    public int CurrentDeployableIndex => _loadout != null ? _loadout.CurrentDeployableIndex : 0;
    public DeployableProfile CurrentDeployable => _loadout != null ? _loadout.CurrentDeployable : null;

    public bool DeployOverlayEnabled => _loadout != null && _loadout.DeployOverlayEnabled;
    public void ToggleDeployOverlay() => _loadout?.ToggleDeployOverlay();
    public void DisableDeployOverlay() => _loadout?.DisableDeployOverlay();
    public bool DeployOverlayActive => _loadout != null && _loadout.DeployOverlayActive;

    public DeployPlaceMode CurrentDeployMode => _loadout != null ? _loadout.CurrentDeployMode : DeployPlaceMode.Adjacent;
    public int CurrentDeployRange => _loadout != null ? _loadout.CurrentDeployRange : 1;
    public Color DeployOverlayColor => _loadout != null ? _loadout.DeployOverlayColor : new Color(1f, 0.55f, 0.1f, 1f);

    public void SwitchCategoryTo(SelectionCategory target) => _loadout?.SwitchCategoryTo(target);
    public void CycleDeployable() => _loadout?.CycleDeployable();
    public bool CanDeployNow() => _loadout != null && _loadout.CanDeployNow();
    public bool TryPlaceDeployable(Vector2Int cell, Vector3 world) => _loadout != null && _loadout.TryPlaceDeployable(cell, world);

    public void SwitchWeapon() => _loadout?.SwitchWeapon();

    public int CurrentAmmo => _loadout != null ? _loadout.CurrentAmmo : 0;
    public bool HasAmmo() => _loadout != null && _loadout.HasAmmo();
    public void ConsumeAmmo() => _loadout?.ConsumeAmmo();

    public bool CanRecoverJavelin() => _loadout != null && _loadout.CanRecoverJavelin();
    public bool TryRecoverJavelin() => _loadout != null && _loadout.TryRecoverJavelin();

    public void GetRangedStats(HeroWeapon w, out ProjectileType projType, out int dmgHalves)
    {
        if (_loadout != null) { _loadout.GetRangedStats(w, out projType, out dmgHalves); return; }
        projType = (w == HeroWeapon.Javelin) ? ProjectileType.HeroJavelin : ProjectileType.HeroArrow;
        dmgHalves = 2;
    }

    // =========================================================================
    // FACADES COMBAT MELEE (HC-c3) — delguent a HeroMelee
    // =========================================================================

    public void RequestAttack(EnemyInstance enemy) => _melee?.RequestAttack(enemy);

    /// <summary>Parade (2b) : joue l anim de parade corps + arme. Appele a l impact
    /// quand le joueur a clique droit a temps (degats deja annules cote ennemi).</summary>
    public void PlayParry(EnemyInstance attacker) => _melee?.PlayParry(attacker);   // mêlée (règle miroir)
    public void PlayParry(bool attackFromRight) => _melee?.PlayParry(attackFromRight); // flèche parée (position)

    /// <summary>C1-b : réaffiche l'idle de combat (épée en main) après un déplacement.</summary>
    public void RestoreCombatIdle() => _melee?.ShowCombatIdle();

    /// <summary>S4 : après la SORTIE d'épuisement, rejoue la dégaine de l'arme si on est encore
    /// en confrontation (sinon idle). Appelé par HeroSpriteAnimator en fin d'anim de sortie.</summary>
    public void DrawAfterFatigue() => _melee?.DrawAfterFatigue();

    /// <summary>S6 : anim de sortie de fatigue en cours (le tour ennemi l'attend entre deux actions).</summary>
    public bool IsFatigueExiting => _anim != null && _anim.IsFatigueExiting;

    /// <summary>C1-c : rengaine l'épée avant un saut (pas de saut arme en main). onDone à la fin.</summary>
    public void SheatheForJump(System.Action onDone)
    { if (_melee != null) _melee.SheatheForJump(onDone); else onDone?.Invoke(); }

    /// <summary>C1-c : redégaine l'épée à l'atterrissage si encore en confrontation. onDone à la fin.</summary>
    public void DrawForJump(System.Action onDone)
    { if (_melee != null) _melee.DrawForJump(onDone); else onDone?.Invoke(); }
    public void RequestFlee(System.Action onDone)
    {
        if (_melee != null) _melee.RequestFlee(onDone);
        else onDone?.Invoke();
    }

    /// <summary>Avancée d attaque — lue par HeroRangedCombat.</summary>
    public float AttackLunge => _melee != null ? _melee.AttackLunge : 0.35f;

    // =========================================================================
    // FACADES TIR (HC-b) — delguent a HeroRangedCombat
    // =========================================================================

    public void FireRanged(Vector2Int cell, Vector3 toWorld) => _ranged?.FireRanged(cell, toWorld);

    /// <summary>Esquive (2b-beta) — arc en main. true si une case valide existe (mouvement
    /// lance, degats a annuler cote appelant) ; false si esquive impossible (le coup porte).</summary>
    public bool PlayDodge(Vector3 attackerWorld, EnemyInstance attacker) => _ranged != null && _ranged.PlayDodge(attackerWorld, attacker);
    public bool PlayDodge(Vector3 attackerWorld) => _ranged != null && _ranged.PlayDodge(attackerWorld); // tir (attaquant non identifié)

    public bool AimOverlayEnabled => _ranged != null && _ranged.AimOverlayEnabled;
    public void ToggleAimOverlay() => _ranged?.ToggleAimOverlay();
    public void DisableAimOverlay() => _ranged?.DisableAimOverlay();

    // =========================================================================
    // FACADES POSES (HC-a) — delguent a HeroPoses
    // =========================================================================

    public void ShowDeadIdle() => _poses?.ShowDeadIdle();
    public void ShowSleeping() => _poses?.ShowSleeping();
    public void StopSleeping() => _poses?.StopSleeping();
    public void PlayDeath() => _poses?.PlayDeath();
    public bool IsPlayingDeath => _poses != null && _poses.IsPlayingDeath;

    /// <summary>Duree d'une frame de l'anim de mort (pour synchroniser le rebond-mortel).</summary>
    public float DeathFrameTime => _poses != null ? _poses.DeathFrameTime : 0.12f;
    public bool IsSleeping => _poses != null && _poses.IsSleeping;

    // =========================================================================
    // Primitives de dessin + arme (HC-c1) — delguent a HeroSpriteAnimator
    // =========================================================================

    public void SetWeapon(WeaponVisualSet weapon) => _anim?.SetWeapon(weapon);
    public void SetBodySprite(Sprite s) => _anim?.SetBodySprite(s);
    public void ClearWeaponAndObject() => _anim?.ClearWeaponAndObject();
    public void SetFrame(Sprite[] body, Sprite[] weapon, int i) => _anim?.SetFrame(body, weapon, i);
    public void SetWeaponVisible(bool visible) => _anim?.SetWeaponVisible(visible);

    /// <summary>Un ennemi (vivant) occupe-t-il cette case ? Contenu revele OU detection physique
    /// (ennemis en mouvement). Utilitaire STATIQUE sans etat -> reste sur le coeur (lu par
    /// HeroLoadout + overlays).</summary>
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

    // =========================================================================
    // Refs composants
    // =========================================================================

    private HeroPoses _poses;                 // HC-a
    private HeroRangedCombat _ranged;         // HC-b
    private HeroSpriteAnimator _anim;         // HC-c1
    private HeroLoadout _loadout;             // HC-c2
    private HeroMelee _melee;                 // HC-c3

    // =========================================================================
    // Cycle de vie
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
        _loadout = GetComponent<HeroLoadout>();              // HC-c2
        if (_loadout == null) Debug.LogError("[HeroCombat] HeroLoadout manquant sur le GO!");
        _melee = GetComponent<HeroMelee>();                  // HC-c3
        if (_melee == null) Debug.LogError("[HeroCombat] HeroMelee manquant sur le GO!");
        SetWeaponVisible(false); // désarmé au repos (via facade -> animateur)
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
    // Verrou
    // =========================================================================

    public void SetLocked(bool locked)
    {
        IsAnimating = locked;
        if (HeroState.Instance != null)
            HeroState.Instance.SetLockedPhase(locked, HeroPhase.Attacking,
                "HeroCombat.SetLocked=" + locked);
        Debug.Log("<color=#FF00FF>[HeroCombat]</color> SetLocked(" + locked + ")");
    }

    // =========================================================================
    // Arrets / reset d urgence (orchestrent les composants)
    // =========================================================================

    /// <summary>Coupe TOUTES les anims de combat (melee + poses + selection/pose) avant
    /// une pose, sinon une anim en cours repeindrait l'idle par-dessus le cadavre.</summary>
    public void StopCombatAnimations()
    {
        StopAllCoroutines();
        _melee?.StopMelee();
        _ranged?.StopRanged();
        _poses?.StopAllCoroutines();
        _loadout?.StopAllCoroutines();
    }

    // CancelAnimationsForLoad a ete SUPPRIMEE en 6i (voir SaveGuard). Le chargement
    // passe par HeroState.ResetAll -> ForceReset.
    public void ForceReset()
    {
        StopAllCoroutines();
        _loadout?.StopAllCoroutines();   // selection / pose
        _melee?.ForceResetMelee();       // attaque / heurt + annule l avancee + vide l ennemi
        _ranged?.StopRanged();           // tir en vol : stoppe la sequence + le flag
        _poses?.ResetPoses();            // sommeil / chute + drapeaux IsSleeping/IsPlayingDeath
        IsAnimating = false;
        IsInCombat = false;
        if (_anim != null) _anim.WeaponOut = false;
        SetWeaponVisible(false);
        HeroController.Instance?.RestoreIdleSprite();
        Debug.Log("<color=#FFAA00>[HeroCombat]</color> ForceReset");
    }
}
