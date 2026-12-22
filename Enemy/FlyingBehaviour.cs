using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// FlyingBehaviour — logique de DÉCISION des ennemis volants (mêlée aérienne) : pique au
/// contact puis recul, orbite autour du héros, plongée, pathfinding de vol (BFS). Extrait
/// d'EnemyBehaviour (refactor Tier 2, Axe B — pattern Stratégie). Vit sur le MÊME GameObject
/// que l'ennemi.
///
/// Le vol traverse et se pose sur les cases non révélées et la mer, mais est bloqué par les
/// murs de grotte et les montagnes. Les PRIMITIVES partagées (déplacement MoveTo, jet
/// ThrowLunge, atterrissage IsFlyingLanding, directions Dirs8, InPerception) restent sur
/// EnemyBehaviour — le coordinateur/contexte — et sont appelées via `_core`. EnemyBehaviour
/// .TakeTurn appelle FlyingTurn.
/// </summary>
public class FlyingBehaviour : MonoBehaviour
{
    private EnemyBehaviour _core;
    public void Init(EnemyBehaviour core) { _core = core; }

    // Decisions en CASES (Chebyshev). Perception = forme volante (InPerception).
    //   hors perception  → "?"
    //   D = 1 (colle)    → attaque, puis recule (FlyMoveSteps pas) vers la distance externe
    //   D = 2            → FlyAdvanceAttackChance : avance 1 / attaque / recule 1 ; sinon orbite
    //   D = 3            → FlyOrbitChance : orbite ; sinon plonge (jusqu au contact) + attaque
    //   D > R (si R>3)   → approche puis attaque si au contact
    public IEnumerator FlyingTurn(Vector2Int heroPos, int manhattan, int cheby, int perception)
    {
        // Hors perception (forme volante) → "?"
        int dx0 = heroPos.x - _core.Ei.GridX, dy0 = heroPos.y - _core.Ei.GridY;
        if (!EnemyBehaviour.InPerception(EnemyBehaviorType.FlyingMelee, dx0, dy0, perception))
        {
            yield return StartCoroutine(
                _core.Indicators.ShowIndicator("?", new Color(0.4f, 0.7f, 1f)));
            yield break;
        }

        // D = 1 (colle) : attaque puis recule vers la distance externe.
        if (cheby <= 1)
        {
            Debug.Log("[Flying] " + _core.Ei.EnemyType + " → D=1 ATTAQUE puis recul");
            yield return StartCoroutine(FlyingBite());
            yield return StartCoroutine(FlyRetreatSteps(heroPos, _core.FlyOrbitFarDist, _core.FlyMoveSteps));
            yield break;
        }

        // D = 2 : avance+attaque+recul (proba) sinon orbite.
        if (cheby == 2)
        {
            if (Random.value < _core.FlyAdvanceAttackChance)
            {
                Debug.Log("[Flying] " + _core.Ei.EnemyType + " → D=2 AVANCE+ATTAQUE+RECUL");
                yield return StartCoroutine(FlyStepTowardHero(heroPos));
                if (ChebyToHero(heroPos) <= 1)
                    yield return StartCoroutine(FlyingBite());
                yield return StartCoroutine(FlyRetreatSteps(heroPos, _core.FlyOrbitNearDist, 1));
            }
            else
            {
                Debug.Log("[Flying] " + _core.Ei.EnemyType + " → D=2 ORBITE");
                yield return StartCoroutine(FlyOrbit(heroPos));
            }
            yield break;
        }

        // D = 3 : orbite (proba) sinon plonge au contact + attaque.
        if (cheby == 3)
        {
            if (Random.value < _core.FlyOrbitChance)
            {
                Debug.Log("[Flying] " + _core.Ei.EnemyType + " → D=3 ORBITE");
                yield return StartCoroutine(FlyOrbit(heroPos));
            }
            else
            {
                Debug.Log("[Flying] " + _core.Ei.EnemyType + " → D=3 PLONGEE+ATTAQUE");
                yield return StartCoroutine(FlyStepsTowardHero(heroPos, _core.FlyMoveSteps));
                if (ChebyToHero(heroPos) <= 1)
                    yield return StartCoroutine(FlyingBite());
            }
            yield break;
        }

        // D > R (seulement si perception configuree > 3) : approche puis attaque au contact.
        Debug.Log("[Flying] " + _core.Ei.EnemyType + " → APPROCHE (cheby=" + cheby + ")");
        yield return StartCoroutine(FlyStepsTowardHero(heroPos, _core.FlyMoveSteps));
        if (ChebyToHero(heroPos) <= 1)
            yield return StartCoroutine(FlyingBite());
    }

    /// Distance en CASES (Chebyshev) de l ennemi au heros (position grille courante).
    private int ChebyToHero(Vector2Int heroPos)
        => Mathf.Max(Mathf.Abs(heroPos.x - _core.Ei.GridX), Mathf.Abs(heroPos.y - _core.Ei.GridY));

    /// Pique/morsure au contact : elan vers le heros avec degats au pic. Autonome (sans
    /// EnemyAnimator) via ThrowLunge → marche avec le sprite actuel. N est appele qu au contact.
    private IEnumerator FlyingBite()
    {
        if (_core.Ei.IsDead) yield break;
        _core.Ei.UpdateFacing();
        yield return StartCoroutine(_core.ThrowLunge(() =>
        {
            if (!_core.Ei.IsDead) _core.Ei.EnemyAttackDamage();
        }));
    }

    /// Un pas d UNE case qui RAPPROCHE le plus du heros (Chebyshev), sans se poser sur le heros.
    private IEnumerator FlyStepTowardHero(Vector2Int heroPos, System.Action<bool> onResult = null)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        int curD = ChebyToHero(heroPos);
        Vector2Int best = new Vector2Int(-1, -1);
        int bestD = curD;

        foreach (var d in EnemyBehaviour.Dirs8)
        {
            int nx = _core.Ei.GridX + d.x, ny = _core.Ei.GridY + d.y;
            if (!_core.IsFlyingLanding(grid, nx, ny, heroPos)) continue;
            int d2 = Mathf.Max(Mathf.Abs(heroPos.x - nx), Mathf.Abs(heroPos.y - ny));
            if (d2 < bestD) { bestD = d2; best = new Vector2Int(nx, ny); }
        }

        if (best.x < 0) { onResult?.Invoke(false); yield break; }
        yield return StartCoroutine(_core.MoveTo(best));
        onResult?.Invoke(true);
    }

    /// Jusqu a maxSteps pas vers le heros. S arrete au contact (l attaque suit) ou si bloque.
    private IEnumerator FlyStepsTowardHero(Vector2Int heroPos, int maxSteps)
    {
        for (int s = 0; s < maxSteps; s++)
        {
            if (ChebyToHero(heroPos) <= 1) yield break; // au contact → on laisse la place a l attaque
            bool moved = false;
            yield return StartCoroutine(FlyStepTowardHero(heroPos, r => moved = r));
            if (!moved) yield break;
        }
    }

    /// Jusqu a maxSteps pas qui ELOIGNENT vers targetDist (cases, Chebyshev). Stoppe une fois
    /// la distance atteinte ou si aucun pas n ameliore.
    private IEnumerator FlyRetreatSteps(Vector2Int heroPos, int targetDist, int maxSteps)
    {
        for (int s = 0; s < maxSteps; s++)
        {
            if (ChebyToHero(heroPos) >= targetDist) yield break;
            bool moved = false;
            yield return StartCoroutine(FlyStepToBand(heroPos, targetDist, r => moved = r));
            if (!moved) yield break;
        }
    }

    /// Un pas d UNE case qui rapproche la distance au heros de la bande targetDist (Chebyshev).
    /// N accepte qu un pas qui AMELIORE strictement l ecart a la bande ; sinon ne bouge pas.
    /// Depart aleatoire entre candidats egaux → variete d orbite.
    private IEnumerator FlyStepToBand(Vector2Int heroPos, int targetDist, System.Action<bool> onResult = null)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        int curErr = Mathf.Abs(ChebyToHero(heroPos) - targetDist);
        var cands = new List<Vector2Int>();
        int bestErr = curErr;

        foreach (var d in EnemyBehaviour.Dirs8)
        {
            int nx = _core.Ei.GridX + d.x, ny = _core.Ei.GridY + d.y;
            if (!_core.IsFlyingLanding(grid, nx, ny, heroPos)) continue;
            int nd = Mathf.Max(Mathf.Abs(heroPos.x - nx), Mathf.Abs(heroPos.y - ny));
            int err = Mathf.Abs(nd - targetDist);
            if (err < bestErr) { bestErr = err; cands.Clear(); cands.Add(new Vector2Int(nx, ny)); }
            else if (err == bestErr && err < curErr) cands.Add(new Vector2Int(nx, ny));
        }

        if (cands.Count == 0) { onResult?.Invoke(false); yield break; }
        var pick = cands[Random.Range(0, cands.Count)];
        yield return StartCoroutine(_core.MoveTo(pick));
        onResult?.Invoke(true);
    }

    /// Orbite : vise la distance externe (FlyOrbitFarChance) ou interne, choisit une case
    /// ALEATOIRE a cette distance atteignable en <= FlyMoveSteps pas, et s y rend (chemin BFS).
    private IEnumerator FlyOrbit(Vector2Int heroPos)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) yield break;

        int targetDist = (Random.value < _core.FlyOrbitFarChance) ? _core.FlyOrbitFarDist : _core.FlyOrbitNearDist;

        Dictionary<Vector2Int, Vector2Int> parent;
        var reach = FlyingReachable(grid, heroPos, _core.FlyMoveSteps, out parent);
        if (reach.Count == 0) yield break;

        // Candidats exactement a la distance cible ; sinon, les plus proches de la cible.
        var atTarget = new List<Vector2Int>();
        var fallback = new List<Vector2Int>();
        int bestErr = int.MaxValue;
        foreach (var c in reach)
        {
            int cd = Mathf.Max(Mathf.Abs(heroPos.x - c.x), Mathf.Abs(heroPos.y - c.y));
            if (cd == targetDist) atTarget.Add(c);
            int err = Mathf.Abs(cd - targetDist);
            if (err < bestErr) { bestErr = err; fallback.Clear(); fallback.Add(c); }
            else if (err == bestErr) fallback.Add(c);
        }

        var pool = atTarget.Count > 0 ? atTarget : fallback;
        if (pool.Count == 0) yield break;
        var dest = pool[Random.Range(0, pool.Count)];

        yield return StartCoroutine(FlyFollowPath(dest, parent));
    }

    /// Cases d atterrissage atteignables en <= maxSteps pas de vol (BFS 8-directions sur
    /// terrain franchissable). Remplit parent pour reconstruire le chemin.
    private List<Vector2Int> FlyingReachable(
        IGridContext grid, Vector2Int heroPos, int maxSteps,
        out Dictionary<Vector2Int, Vector2Int> parent)
    {
        var start = new Vector2Int(_core.Ei.GridX, _core.Ei.GridY);
        var steps = new Dictionary<Vector2Int, int> { { start, 0 } };
        parent = new Dictionary<Vector2Int, Vector2Int>();
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(start);
        var landings = new List<Vector2Int>();

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            int s = steps[cur];
            if (s >= maxSteps) continue;

            foreach (var d in EnemyBehaviour.Dirs8)
            {
                var np = new Vector2Int(cur.x + d.x, cur.y + d.y);
                if (steps.ContainsKey(np)) continue;
                // On ne traverse que par des cases d atterrissage valides → jamais au-dessus
                // du heros ou d un autre ennemi ; se pose librement sur mer / non revele.
                if (!_core.IsFlyingLanding(grid, np.x, np.y, heroPos)) continue;
                steps[np] = s + 1;
                parent[np] = cur;
                queue.Enqueue(np);
                landings.Add(np);
            }
        }
        return landings;
    }

    /// Anime le deplacement le long du chemin BFS reconstruit (start → dest), un pas a la fois.
    private IEnumerator FlyFollowPath(Vector2Int dest, Dictionary<Vector2Int, Vector2Int> parent)
    {
        var path = new List<Vector2Int>();
        var start = new Vector2Int(_core.Ei.GridX, _core.Ei.GridY);
        var cur = dest;
        int guard = 0;
        while (cur != start && guard++ < 64)
        {
            path.Add(cur);
            if (!parent.TryGetValue(cur, out var p)) yield break; // chemin casse
            cur = p;
        }
        path.Reverse();
        foreach (var step in path)
            yield return StartCoroutine(_core.MoveTo(step));
    }
}
