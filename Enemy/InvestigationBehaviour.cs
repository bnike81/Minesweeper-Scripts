using System.Collections;
using UnityEngine;

/// <summary>
/// InvestigationBehaviour — tour d'ENQUÊTE d'un ennemi touché à distance sans avoir repéré
/// le héros : 50/50 fuir l'origine du tir ou enquêter vers elle ; s'il bouge en enquêtant et
/// voit alors le héros → « ! » de repérage. Extrait d'EnemyBehaviour (refactor Tier 2, Axe B —
/// pattern Stratégie). Vit sur le MÊME GameObject que l'ennemi.
///
/// Le déplacement dépend du type (sol 1 case / volant FlyMoveSteps pas). Les PRIMITIVES
/// partagées (MoveTo, IsFlyingLanding, Dirs8, InPerception, indicateurs) et l'ÉTAT d'enquête
/// (ShotOrigin, posé par MarkInvestigation) restent sur EnemyBehaviour — le coordinateur — et
/// sont appelés via `_core`. EnemyBehaviour.TakeTurn appelle InvestigationTurn.
/// </summary>
public class InvestigationBehaviour : MonoBehaviour
{
    private EnemyBehaviour _core;
    public void Init(EnemyBehaviour core) { _core = core; }

    // « ! » surpris (pas d alerte), puis 50/50 : FUIR l origine du tir, ou ENQUÊTER vers elle.
    // En enquêtant, si on bouge et qu on voit le héros → « ! » + alerte, fin du tour. Bloqué
    // (aucune case valide) → on subit. Déplacement = celui du type. Un seul tour.
    public IEnumerator InvestigationTurn(Vector2Int heroPos)
    {
        // Le « ! » surpris (orange) a DÉJÀ été affiché à l intro par le TurnManager
        // (ShowIntroIndicatorAndWait, pendant le shake). On ne le remontre pas ici.

        Vector2Int origin = _core.ShotOrigin;
        bool investigate = Random.value >= 0.5f; // 50% fuir / 50% enquêter

        bool moved = false;
        yield return StartCoroutine(InvestigationMove(origin, investigate, r => moved = r));

        // Si on a ENQUÊTÉ et bougé : voit-on le héros maintenant ? → « ! » ROUGE de rencontre.
        if (investigate && moved)
        {
            int dx = heroPos.x - _core.Ei.GridX, dy = heroPos.y - _core.Ei.GridY;
            if (EnemyBehaviour.InPerception(_core.Behavior, dx, dy, _core.PerceptionRadius))
                yield return StartCoroutine(_core.Indicators.ShowAlertAndWait());
        }
        // Fuir, ou bloqué, ou pas vu : rien d autre. (Pas d attaque : on ne sait pas où on est.)
    }

    /// Un déplacement d enquête selon le type : volant = jusqu à FlyMoveSteps pas (règles de vol) ;
    /// sol (mêlée/ranged) = 1 pas sur case révélée. toward=true → vers l origine, false → fuir.
    private IEnumerator InvestigationMove(Vector2Int refCell, bool toward, System.Action<bool> onResult)
    {
        if (_core.Behavior == EnemyBehaviorType.FlyingMelee)
        {
            bool movedAny = false;
            for (int s = 0; s < _core.FlyMoveSteps; s++)
            {
                bool moved = false;
                yield return StartCoroutine(FlyStepRef(refCell, toward, r => moved = r));
                if (moved) movedAny = true; else break;
            }
            onResult?.Invoke(movedAny);
            yield break;
        }

        bool movedGround = false;
        yield return StartCoroutine(GroundStepRef(refCell, toward, r => movedGround = r));
        onResult?.Invoke(movedGround);
    }

    /// Un pas au SOL (mêlée/ranged) vers (toward) ou loin (!toward) d une case de référence,
    /// sur cases révélées franchissables. Renvoie true si bougé.
    private IEnumerator GroundStepRef(Vector2Int refCell, bool toward, System.Action<bool> onResult)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        int curDist = Mathf.Abs(refCell.x - _core.Ei.GridX) + Mathf.Abs(refCell.y - _core.Ei.GridY);
        Vector2Int best = new Vector2Int(-1, -1);
        int bestDist = curDist;

        foreach (var d in EnemyBehaviour.Dirs8)
        {
            int nx = _core.Ei.GridX + d.x, ny = _core.Ei.GridY + d.y;
            if (!GroundWalkable(grid, nx, ny)) continue;
            int nd = Mathf.Abs(refCell.x - nx) + Mathf.Abs(refCell.y - ny);
            bool better = toward ? (nd < bestDist) : (nd > bestDist);
            if (better) { bestDist = nd; best = new Vector2Int(nx, ny); }
        }

        if (best.x < 0) { onResult?.Invoke(false); yield break; }
        yield return StartCoroutine(_core.MoveTo(best));
        onResult?.Invoke(true);
    }

    /// Un pas VOLANT vers/loin d une case de référence (règles de vol). Renvoie true si bougé.
    private IEnumerator FlyStepRef(Vector2Int refCell, bool toward, System.Action<bool> onResult)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        int curD = Mathf.Max(Mathf.Abs(refCell.x - _core.Ei.GridX), Mathf.Abs(refCell.y - _core.Ei.GridY));
        Vector2Int best = new Vector2Int(-1, -1);
        int bestD = curD;

        foreach (var d in EnemyBehaviour.Dirs8)
        {
            int nx = _core.Ei.GridX + d.x, ny = _core.Ei.GridY + d.y;
            if (!_core.IsFlyingLanding(grid, nx, ny, refCell)) continue;
            int nd = Mathf.Max(Mathf.Abs(refCell.x - nx), Mathf.Abs(refCell.y - ny));
            bool better = toward ? (nd < bestD) : (nd > bestD);
            if (better) { bestD = nd; best = new Vector2Int(nx, ny); }
        }

        if (best.x < 0) { onResult?.Invoke(false); yield break; }
        yield return StartCoroutine(_core.MoveTo(best));
        onResult?.Invoke(true);
    }

    /// Case franchissable au SOL (mêlée/ranged) : révélée, pas mur grotte / montagne / mer,
    /// pas occupée par un autre ennemi ni par le héros.
    private bool GroundWalkable(IGridContext grid, int x, int y)
    {
        if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) return false;
        Cell cell = grid.GetCell(x, y);
        if (cell == null || !cell.IsRevealed) return false;
        if (grid is UndergroundGrid ug && !ug.IsFloor(x, y)) return false;
        if (cell.IsMountainReserved || cell.IsCoastWater) return false;
        foreach (var other in EnemyInstance.All)
            if (other != _core.Ei && !other.IsDead && other.GridX == x && other.GridY == y) return false;
        var hero = HeroController.Instance;
        if (hero != null && hero.GridPosition.x == x && hero.GridPosition.y == y) return false;
        return true;
    }
}
