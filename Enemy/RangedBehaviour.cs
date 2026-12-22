using System.Collections;
using UnityEngine;

/// <summary>
/// RangedBehaviour — logique de DÉCISION des ennemis à distance (archer, lanceur…) :
/// kiting (recul/tir/avance par bandes de distance), tir sur place, recul vers la case
/// qui maximise la distance. Extrait d'EnemyBehaviour (refactor Tier 2, Axe B — pattern
/// Stratégie). Vit sur le MÊME GameObject que l'ennemi.
///
/// Les PRIMITIVES partagées (déplacement MoveTo/MoveTowardHero, jet ThrowLunge, projectiles
/// FireProjectile/WaitProjectilesLanded) restent sur EnemyBehaviour — le coordinateur/contexte —
/// et sont appelées ici via `_core`. Cette classe ne porte que le « quand/comment décider »
/// propre au ranged ; EnemyBehaviour.TakeTurn l'appelle via RangedTurn.
/// </summary>
public class RangedBehaviour : MonoBehaviour
{
    private EnemyBehaviour _core;
    public void Init(EnemyBehaviour core) { _core = core; }

    /// Tour d un ennemi a distance. Distances en LOSANGE (Manhattan). Une action par tour.
    ///   D > perception                 → perd de vue ("?")
    ///   D < min-1                       → trop pres : recule (si bloque : tire si en portee)
    ///   D == min-1 (bord interne)       → nearMinRetreatChance : recule, sinon tire
    ///   min ≤ D < range (zone confort)  → tire
    ///   D == range (bord externe)       → maxRangeAdvanceChance : avance, sinon tire
    ///   D > range (≤ perception)        → avance
    /// Modele HYBRIDE : PERCEPTION en losange (Manhattan), DECISION en Chebyshev.
    public IEnumerator RangedTurn(Vector2Int heroPos, int manhattan, int cheby, int perception)
    {
        int range = _core.AttackRange;             // portee max de tir (cases, Chebyshev)
        int minDist = _core.PreferredMinDistance;  // distance mini souhaitee (cases, Chebyshev)

        // Hors perception LOSANGE (Manhattan) → ne voit pas / n agit pas → "?"
        if (manhattan > perception)
        {
            yield return StartCoroutine(
                _core.Indicators.ShowIndicator("?", new Color(0.4f, 0.7f, 1f)));
            yield break;
        }

        // ── Dans le losange : decisions en Chebyshev (cheby) ──

        // Trop pres (sous le bord interne) → recule ; si bloque et en portee → tire.
        if (cheby < minDist - 1)
        {
            yield return StartCoroutine(RetreatOrFire(heroPos, cheby, range));
            yield break;
        }

        // Bord interne (D = min-1) → proba de recul, sinon tir. JAMAIS d avance ici.
        if (cheby == minDist - 1)
        {
            if (Random.value < _core.NearMinRetreatChance)
            {
                Debug.Log("[EnemyBeh] " + _core.Ei.EnemyType + " → bord interne, RECUL (cheby=" + cheby + ")");
                yield return StartCoroutine(RetreatOrFire(heroPos, cheby, range));
            }
            else
            {
                Debug.Log("[EnemyBeh] " + _core.Ei.EnemyType + " → bord interne, TIR (cheby=" + cheby + ")");
                yield return StartCoroutine(FireInPlace());
            }
            yield break;
        }

        // Bord externe (D = portee max) → proba d avance, sinon tir.
        if (cheby == range)
        {
            if (Random.value < _core.MaxRangeAdvanceChance)
            {
                Debug.Log("[EnemyBeh] " + _core.Ei.EnemyType + " → bord externe, AVANCE (cheby=" + cheby + ")");
                yield return StartCoroutine(_core.MoveTowardHero(heroPos));
            }
            else
            {
                Debug.Log("[EnemyBeh] " + _core.Ei.EnemyType + " → bord externe, TIR (cheby=" + cheby + ")");
                yield return StartCoroutine(FireInPlace());
            }
            yield break;
        }

        // Chebyshev au-dela de la portee mais toujours dans le losange → avance.
        if (cheby > range)
        {
            Debug.Log("[EnemyBeh] " + _core.Ei.EnemyType + " → APPROCHE (cheby=" + cheby + ")");
            yield return StartCoroutine(_core.MoveTowardHero(heroPos));
            yield break;
        }

        // Zone de tir confortable (min ≤ cheby < range) → tire sur place. JAMAIS d avance ici.
        Debug.Log("[EnemyBeh] " + _core.Ei.EnemyType + " → TIR (cheby=" + cheby + ")");
        yield return StartCoroutine(FireInPlace());
    }

    /// Recule d une case (max distance). Si acule et en portee de tir, tire a la place.
    private IEnumerator RetreatOrFire(Vector2Int heroPos, int dist, int range)
    {
        bool moved = false;
        yield return StartCoroutine(MoveAwayFromHero(heroPos, r => moved = r));
        if (!moved && dist <= range)
        {
            Debug.Log("[EnemyBeh] " + _core.Ei.EnemyType + " → ACCULE, tire (D=" + dist + ")");
            yield return StartCoroutine(FireInPlace());
        }
    }

    /// Oriente vers le heros et tire.
    private IEnumerator FireInPlace()
    {
        _core.Ei.UpdateFacing();
        yield return StartCoroutine(RangedAttack());
    }

    /// Joue l animation d attaque a distance puis tire le projectile au bon moment.
    /// Archer (avec animator) = anim d arc dediee ; tout autre ranged = mouvement de JET
    /// autonome (ThrowLunge) qui fonctionne MEME sans EnemyAnimator sur l ennemi.
    private IEnumerator RangedAttack()
    {
        if (_core.Ei.IsDead) yield break;

        // Archer : anim d arc si un EnemyAnimator est present ; sinon mouvement de jet.
        if (_core.Ei.EnemyType == CellContent.Enemy_BanditArcher && _core.Anim != null)
            yield return StartCoroutine(_core.Anim.ArcherAttackAnim(_core.FireProjectile));
        else
            yield return StartCoroutine(_core.ThrowLunge(_core.FireProjectile)); // goblin lance, etc.

        // Attendre que le projectile ait ATTERRI avant de rendre la main (sinon le flinch
        // du heros serait coupe par le cleanup de la sequence de tour).
        yield return StartCoroutine(_core.WaitProjectilesLanded());
    }

    /// Recule vers la case revelee valide qui MAXIMISE la distance (losange) au heros.
    /// N accepte qu une case strictement plus eloignee ; sinon ne bouge pas (bloque).
    /// onResult(true) si un deplacement a eu lieu, (false) si bloque.
    private IEnumerator MoveAwayFromHero(Vector2Int heroPos, System.Action<bool> onResult)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        // Distance en CASES (Chebyshev) — coherent avec RangedTurn : un recul = +1 exactement.
        int curD = Mathf.Max(Mathf.Abs(heroPos.x - _core.Ei.GridX), Mathf.Abs(heroPos.y - _core.Ei.GridY));

        var dirs = new Vector2Int[]
        {
            new Vector2Int( 0, 1), new Vector2Int( 0,-1),
            new Vector2Int( 1, 0), new Vector2Int(-1, 0),
            new Vector2Int( 1, 1), new Vector2Int(-1, 1),
            new Vector2Int( 1,-1), new Vector2Int(-1,-1)
        };

        Vector2Int best = new Vector2Int(-1, -1);
        int bestD = curD; // il faut faire STRICTEMENT mieux que la distance actuelle

        foreach (var d in dirs)
        {
            int nx = _core.Ei.GridX + d.x;
            int ny = _core.Ei.GridY + d.y;
            if (!IsValidStep(grid, nx, ny, heroPos)) continue;

            int d2 = Mathf.Max(Mathf.Abs(heroPos.x - nx), Mathf.Abs(heroPos.y - ny));
            if (d2 > bestD) { bestD = d2; best = new Vector2Int(nx, ny); }
        }

        if (best.x < 0) { onResult?.Invoke(false); yield break; } // acule

        yield return StartCoroutine(_core.MoveTo(best));
        onResult?.Invoke(true);
    }

    /// Case franchissable : dans la grille, revelee, pas le heros, pas un mur/montagne/eau,
    /// pas occupee par un autre ennemi. Commun approche/recul, tous contextes de grille.
    private bool IsValidStep(IGridContext grid, int nx, int ny, Vector2Int heroPos)
    {
        if (nx < 0 || ny < 0 || nx >= grid.Width || ny >= grid.Height) return false;

        Cell cell = grid.GetCell(nx, ny);
        if (cell == null || !cell.IsRevealed) return false;
        if (nx == heroPos.x && ny == heroPos.y) return false;
        if (grid is UndergroundGrid ug && !ug.IsFloor(nx, ny)) return false;
        if (cell.IsMountainReserved || cell.IsCoastWater) return false;

        foreach (var other in EnemyInstance.All)
        {
            if (other == _core.Ei || other.IsDead) continue;
            if (other.GridX == nx && other.GridY == ny) return false;
        }
        return true;
    }
}
