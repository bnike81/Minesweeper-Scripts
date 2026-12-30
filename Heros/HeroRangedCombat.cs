using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeroRangedCombat — HC-b (refactor pre-alpha de HeroCombat).
///
/// Comportement de tir a distance (arc / javelot), extrait de HeroCombat :
/// sequence de tir (recul + elan + lancer du projectile), effet d'impact
/// (revelation javelot / shake arc), degats a l'ennemi touche, javelot plante
/// recuperable au sol, et l'overlay de visee.
///
/// HeroCombat reste le COEUR et conserve les SERVICES PARTAGES que le tir
/// consomme : munitions (HasAmmo / ConsumeAmmo), profils d'arme et stats de tir
/// (GetRangedStats), arme courante (CurrentWeapon), facing (SetFacing / FaceDroite),
/// avancee d'attaque (AttackLunge), verrou et fin d'action (SetLocked /
/// NotifyActionComplete), flag IsAnimating. Les requetes derivees lues par
/// l'input router (IsRangedEquipped, CurrentWeaponRange, CurrentAmmo) et la
/// recuperation du javelot (CanRecoverJavelin / TryRecoverJavelin, qui touchent
/// le profil d'ammo) restent sur le coeur.
///
/// HeroCombat garde la facade publique (FireRanged, AimOverlayEnabled,
/// ToggleAimOverlay, DisableAimOverlay) qui delegue ici — input router et HUD
/// inchanges.
///
/// A placer sur le MEME GameObject que HeroCombat.
/// </summary>
[RequireComponent(typeof(HeroCombat))]
public class HeroRangedCombat : MonoBehaviour
{
    [Header("=== Javelot planté (récupérable) ===")]
    [Tooltip("ItemData de l item FIXE planté (javelot au sol). Assigne l asset Javelot ici.")]
    [SerializeField] private ItemData _javelinPlantedItem;
    [Tooltip("Probabilité que le javelot reste planté (récupérable) au lieu de se casser, " +
             "quand il n atteint pas d ennemi. 0.5 = 50%.")]
    [SerializeField, Range(0f, 1f)] private float _javelinPlantChance = 0.5f;

    [Header("=== Esquive (2b-beta, arc en main) ===")]
    [Tooltip("Distance de l'esquive en FRACTION de case (0.5 = demi-case). Le heros glisse de " +
             "cette fraction vers la case d'esquive, puis revient. Position logique inchangee.")]
    [SerializeField, Range(0.1f, 1f)] private float _dodgeDistance = 0.5f;
    [Tooltip("Duree du glissement ALLER (vers la case d'esquive), en secondes.")]
    [SerializeField, Range(0.03f, 0.3f)] private float _dodgeOutTime = 0.08f;
    [Tooltip("Maintien a la position d'esquive avant le retour, en secondes.")]
    [SerializeField, Range(0f, 0.3f)] private float _dodgeHold = 0.05f;
    [Tooltip("Duree du glissement RETOUR (vers la case d'origine), en secondes.")]
    [SerializeField, Range(0.05f, 0.4f)] private float _dodgeBackTime = 0.16f;

    private HeroCombat _core;
    private HeroSpriteAnimator _anim;    // esquive : sprites du corps
    private bool _projectileInFlight;

    /// <summary>Overlay de visée (arc/javelot) affiché ? Basculé par clic sur le héros,
    /// état MÉMORISÉ à travers les switchs d'arme.</summary>
    public bool AimOverlayEnabled { get; private set; } = false;
    public void ToggleAimOverlay() { AimOverlayEnabled = !AimOverlayEnabled; }
    public void DisableAimOverlay() { AimOverlayEnabled = false; }

    /// <summary>Arret d urgence du tir (appele par HeroCombat.ForceReset /
    /// StopCombatAnimations) : coupe la sequence de tir en vol pour qu elle ne rende pas la
    /// main (SetLocked / NotifyActionComplete) ni ne fasse glisser le heros apres une mort /
    /// un chargement. Le projectile deja lance, lui, retombe seul via son callback.</summary>
    public void StopRanged()
    {
        StopAllCoroutines();
        _projectileInFlight = false;
    }

    private void Awake()
    {
        _core = GetComponent<HeroCombat>();
        if (_core == null) Debug.LogError("[HeroRangedCombat] HeroCombat manquant sur le GO!");
        _anim = GetComponent<HeroSpriteAnimator>();
    }

    public void FireRanged(Vector2Int cell, Vector3 toWorld)
    {
        if (!CanFireNow()) return;
        if (!_core.HasAmmo())
        {
            EventBus.Publish(new OnAmmoEmpty()); // feedback « plus de munitions », pas de tir
            return;
        }
        StartCoroutine(FireRoutine(cell, toWorld));
    }

    private bool CanFireNow()
    {
        if (_core.IsAnimating) return false;
        if (StatusHolder.HeroIsCrouched) return false;   // C8 : pas de tir accroupi (mode furtif)
        var hs = HeroState.Instance;
        if (hs == null || !hs.CanMove) return false;
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive && !tm.IsHeroTurn) return false;
        return true;
    }

    private IEnumerator FireRoutine(Vector2Int cell, Vector3 toWorld)
    {
        _core.SetLocked(true);
        _core.ConsumeAmmo(); // décrémente le stock + rafraîchit la barre (sauf cheat infini)

        Vector3 origin = transform.position;
        bool right = toWorld.x >= origin.x;
        _core.SetFacing(right);
        HeroController.Instance?.SetIdleFacing(right);

        _core.GetRangedStats(_core.CurrentWeapon, out ProjectileType projType, out int dmgHalves);

        Vector2 dir = ((Vector2)(toWorld - origin));
        if (dir.sqrMagnitude > 0.0001f) dir.Normalize(); else dir = Vector2.right;

        float lunge = _core.AttackLunge;

        // 1) Petit recul (windup).
        float t = 0f, windup = 0.10f;
        while (t < windup)
        {
            t += Time.deltaTime;
            float p = Mathf.Sin((t / windup) * Mathf.PI * 0.5f);
            transform.position = origin - (Vector3)(dir * (lunge * 0.35f) * p);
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
            transform.position = origin + (Vector3)(dir * lunge * Mathf.Sin(p * Mathf.PI));
            if (!fired && p >= 0.5f)
            {
                fired = true;
                Vector3 from = transform.position;
                var weapon = _core.CurrentWeapon;
                ProjectileLauncher.Fire(projType, from, toWorld, 0,
                    () => OnProjectileLanded(cell, dmgHalves, weapon));
            }
            yield return null;
        }
        transform.position = origin; // retour net à la case

        // 3) Attendre l impact (onHit) avant de rendre la main — l ennemi encaisse d abord.
        float wait = 0f;
        while (_projectileInFlight && wait < 3f) { wait += Time.deltaTime; yield return null; }

        _core.SetLocked(false);
        _core.NotifyActionComplete(); // le tir consomme le tour
    }

    private void OnProjectileLanded(Vector2Int cell, int dmgHalves, HeroWeapon weapon)
    {
        _projectileInFlight = false;

        // 1) Effet d'impact selon l'arme, AVANT la réaction ennemie.
        if (weapon == HeroWeapon.Javelin)
            RevealImpactCell(cell);
        else if (weapon == HeroWeapon.Bow)
            ShakeImpactCell(cell);

        // 2) Dégâts si un ennemi (instance) est sur la case d'impact.
        var enemy = EnemyAtCell(cell);
        if (enemy != null && !enemy.IsDead)
        {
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

    /// <summary>Javelot : révèle la case d'impact si elle est cachée (propagation minesweeper
    /// incluse via ActiveGrid.RevealCell). Unifié surface/arène/grotte.</summary>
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

    /// <summary>Arc : shake l'arbre caché sur la case d'impact (forêt/plage), sans révélation.</summary>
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

    // =========================================================================
    // ESQUIVE (2b-beta) — arc en main. Appelee via la facade HeroCombat.PlayDodge()
    // depuis EnemyInstance (melee) et ProjectileLauncher (distance), a l'impact.
    // Si une case valide existe : degats annules cote appelant, ici geometrie +
    // mouvement + anim. Position LOGIQUE du heros inchangee (il revient a sa case).
    // =========================================================================

    // 8 directions, ordre anti-horaire : E, NE, N, NO, O, SO, S, SE.
    private static readonly Vector2Int[] Dirs8 =
    {
        new Vector2Int( 1,  0), // 0 E
        new Vector2Int( 1,  1), // 1 NE
        new Vector2Int( 0,  1), // 2 N
        new Vector2Int(-1,  1), // 3 NO
        new Vector2Int(-1,  0), // 4 O
        new Vector2Int(-1, -1), // 5 SO
        new Vector2Int( 0, -1), // 6 S
        new Vector2Int( 1, -1), // 7 SE
    };

    /// <summary>
    /// Tente une esquive. true si une case valide existe (et lance le mouvement) ; false si
    /// aucune case dispo (esquive impossible → l'appelant laisse le coup porter). 'attackerWorld'
    /// = position monde de l'attaquant (ennemi melee ou tireur).
    /// </summary>
    public bool PlayDodge(Vector3 attackerWorld, EnemyInstance attacker)
    {
        if (!TryComputeDodgeCell(attackerWorld, out Vector2Int target)) return false;
        StartCoroutine(DodgeRoutine(target, attacker));
        return true;
    }

    /// <summary>Esquive d'un tir dont l'attaquant n'est connu que par sa position (ProjectileLauncher) :
    /// pas d'EnemyInstance → orientation par la direction d'esquive (fallback dans DodgeRoutine).</summary>
    public bool PlayDodge(Vector3 attackerWorld) => PlayDodge(attackerWorld, null);

    private bool TryComputeDodgeCell(Vector3 attackerWorld, out Vector2Int target)
    {
        target = default;
        var hc = HeroController.Instance;
        var gm = ActiveGrid.Current;
        if (hc == null || gm == null) return false;

        Vector2Int hero = hc.GridPosition;
        Vector3 heroW = hc.transform.position;

        // src = direction (8 sens) VERS l'attaquant = d'ou vient le coup.
        int sx = Sgn(attackerWorld.x - heroW.x);
        int sy = Sgn(attackerWorld.y - heroW.y);
        if (sx == 0 && sy == 0) sx = 1;                 // securite (ne devrait pas arriver)
        int srcIdx = IndexOfDir(new Vector2Int(sx, sy));
        if (srcIdx < 0) return false;

        // Les 3 cases VERS l'attaquant (src + ses 2 voisines) sont exclues. Les 5 autres sont
        // candidates, classees par proximite avec la direction OPPOSEE a l'attaque (away = +4).
        int awayIdx = (srcIdx + 4) % 8;

        var ordered = new List<Vector2Int>(5);
        ordered.Add(Dirs8[awayIdx]);                                      // prio 1 : pile a l'oppose
        AddPairShuffled(ordered, (awayIdx + 1) % 8, (awayIdx + 7) % 8);   // prio 2 : les 2 autour (50/50)
        AddPairShuffled(ordered, (awayIdx + 2) % 8, (awayIdx + 6) % 8);   // prio 3 : les 2 dernieres (50/50)

        foreach (var d in ordered)
        {
            Vector2Int cell = hero + d;
            if (CellOk(gm, cell)) { target = cell; return true; }
        }
        return false;
    }

    /// <summary>Case valide pour esquiver : en bornes + revelee + traversable (pas
    /// montagne/eau/mur/terrain non-sol) + pas d'ennemi + pas d'arbre/decor. Les items au sol
    /// ne genent PAS.</summary>
    private bool CellOk(IGridContext gm, Vector2Int p)
    {
        if (!gm.IsInBounds(p.x, p.y)) return false;
        var c = gm.GetCell(p.x, p.y);
        if (c == null || !c.IsRevealed) return false;
        if (c.IsObstacle) return false;                         // montagne / eau / terrain non-sol
        if (c.IsEnemy) return false;                            // ennemi deja present
        if (CellOccupancy.IsOccupied(p.x, p.y)) return false;   // arbre / rocher / decor bloquant
        // Interieur / grotte : murs structurels (reveles mais infranchissables).
        if ((ActiveGrid.Layer == GridLayer.Indoor || ActiveGrid.Layer == GridLayer.Underground)
            && gm.IsBlocked(p.x, p.y)) return false;
        return true;
    }

    private IEnumerator DodgeRoutine(Vector2Int target, EnemyInstance attacker)
    {
        var hc = HeroController.Instance;
        Vector3 origin = transform.position;
        Vector3 full = hc != null ? hc.GridToWorld(target) : origin;
        Vector3 dodgePos = origin + (full - origin) * Mathf.Clamp01(_dodgeDistance);

        // Reste FACE à l'attaquant (grande règle : face au dernier ennemi à avoir agi sur le
        // héros), même en reculant. À défaut d'attaquant connu, on oriente vers la direction
        // d'esquive (sinon on garde le facing courant).
        bool right;
        if (attacker != null) { _core.FaceEnemy(attacker); right = _core.FaceDroite; }
        else
        {
            right = dodgePos.x > origin.x + 0.001f ? true
                  : dodgePos.x < origin.x - 0.001f ? false
                  : _core.FaceDroite;
            _core.SetFacing(right);
        }

        Sprite[] body = _anim != null ? _anim.DodgeBody(right) : null;
        int n = body != null ? body.Length : 0;
        float total = Mathf.Max(0.0001f, _dodgeOutTime + _dodgeHold + _dodgeBackTime);

        // ALLER (ease-out vers la case d'esquive)
        float t = 0f;
        while (t < _dodgeOutTime)
        {
            if (HeroState.HeroIsDead) yield break;
            t += Time.deltaTime;
            float p = Mathf.Sin(Mathf.Clamp01(t / _dodgeOutTime) * Mathf.PI * 0.5f);
            transform.position = Vector3.Lerp(origin, dodgePos, p);
            SetDodgeFrame(body, n, t / total);
            yield return null;
        }
        transform.position = dodgePos;

        // MAINTIEN
        float h = 0f;
        while (h < _dodgeHold)
        {
            if (HeroState.HeroIsDead) yield break;
            h += Time.deltaTime;
            SetDodgeFrame(body, n, (_dodgeOutTime + h) / total);
            yield return null;
        }

        // RETOUR a la case d'origine
        t = 0f;
        while (t < _dodgeBackTime)
        {
            if (HeroState.HeroIsDead) yield break;
            t += Time.deltaTime;
            float p = Mathf.Clamp01(t / _dodgeBackTime);
            transform.position = Vector3.Lerp(dodgePos, origin, p);
            SetDodgeFrame(body, n, (_dodgeOutTime + _dodgeHold + t) / total);
            yield return null;
        }
        transform.position = origin;

        // Retour a l'idle de COMBAT de l'arme courante (porteur partage) : l'arc reste affiche,
        // plus de dague parasite. Si le calque d'arc est vide, seul le corps « tient l'arc ».
        if (_anim != null) _anim.ShowCombatIdle();
        else HeroController.Instance?.SetIdleFacing(right);
    }

    private void SetDodgeFrame(Sprite[] body, int n, float progress)
    {
        if (_anim == null || body == null || n <= 0) return;
        int i = Mathf.Clamp(Mathf.FloorToInt(Mathf.Clamp01(progress) * n), 0, n - 1);
        _anim.SetBodySprite(body[i]);
    }

    // ---- utilitaires geometrie ----
    private static int Sgn(float v) => v > 0.01f ? 1 : (v < -0.01f ? -1 : 0);

    private static int IndexOfDir(Vector2Int d)
    {
        for (int i = 0; i < Dirs8.Length; i++)
            if (Dirs8[i] == d) return i;
        return -1;
    }

    private static void AddPairShuffled(List<Vector2Int> list, int idxA, int idxB)
    {
        if (Random.value < 0.5f) { list.Add(Dirs8[idxA]); list.Add(Dirs8[idxB]); }
        else { list.Add(Dirs8[idxB]); list.Add(Dirs8[idxA]); }
    }
}
