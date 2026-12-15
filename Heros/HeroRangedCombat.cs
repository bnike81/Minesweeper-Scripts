using UnityEngine;
using System.Collections;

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

    private HeroCombat _core;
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
}
