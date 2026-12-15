using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeroMover — R1b (refactor pre-alpha).
///
/// Moteur de deplacement du heros, extrait de HeroController. Il possede :
///   - le decoupage d'un chemin en segments (BuildSegments + DominantDir) ;
///   - le deplacement fluide case par case (MoveAlongSegments), avec la gestion
///     stamina en combat et l'animation de course (deleguee a HeroSpriteAnimator) ;
///   - la navigation surface : pathfinding direct (PathfindAndMove) et navigation
///     avec sauts automatiques (NavigateLoop).
///
/// HeroController reste le COORDINATEUR : il garde l'autorite de la position
/// (GridPosition / SetGridPosition / GridToWorld), la vitesse (MoveSpeed) et la
/// logique d'arrivee (NotifyArrivalAfterMove : pieges, collecte, PNJ adjacent,
/// signal de fin d'action). HeroMover appelle ces points au lieu de les posseder.
///
/// NOTE perimetre : la variante cave (PathfindAndMoveGrid + son A* inline
/// RunAStarGrid/FindAdjacentFreeGrid) reste sur HeroController pour l'instant ;
/// cet A* est du pathfinding et rejoindra HeroPathfinder en R2. Ces methodes
/// delegent deja leur marche a ce composant via MoveAlongSegments/BuildSegments.
///
/// A placer sur le MEME GameObject que HeroController.
/// </summary>
[RequireComponent(typeof(HeroController))]
public class HeroMover : MonoBehaviour
{
    [Header("=== Debug ===")]
    [SerializeField] private bool _debugPath = false;

    [Header("=== Navigation par sauts ===")]
    [Tooltip("Marge (en cases) pour PREFERER un saut a la marche. On saute si " +
             "coutSaut + marge < coutMarche. 0 = saute des que c'est strictement plus court " +
             "(agressif : saute la colonne d'arbres). 2-3 = prudent (le saut revele du fog, " +
             "donc on ne saute que si le detour a pied est nettement plus long).")]
    [SerializeField, Range(0f, 4f)] private float _jumpPreferMargin = 1f;

    private static readonly List<HeroMoveSegment> _moveSegments = new List<HeroMoveSegment>(8);

    private HeroController _hero;
    private HeroSpriteAnimator _anim;
    private HeroState _state;
    private HeroPathfinder _pf;

    private void Start()
    {
        _hero = GetComponent<HeroController>();
        _anim = GetComponent<HeroSpriteAnimator>();
        _state = HeroState.Instance ?? FindObjectOfType<HeroState>();
        _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();

        if (_hero == null) Debug.LogError("[HeroMover] HeroController manquant sur le GO!");
        if (_state == null) Debug.LogError("[HeroMover] HeroState introuvable!");
    }

    // =========================================================================
    // NAVIGATION SURFACE
    // IGridContext au lieu de GridManager — fonctionne surface ET cave
    // =========================================================================

    public IEnumerator PathfindAndMove(Vector2Int start, Vector2Int target, IGridContext gm)
    {
        if (_state.IsCalculating) yield break;
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) { Debug.LogError("[Hero] HeroPathfinder null!"); yield break; }
        }
        _state.BeginCalc("PathfindAndMove start");

        _pf.BuildBlockedCache();

        // Un seul chemin : _pf fonctionne via IGridContext → surface + cave
        Vector2Int adj = _pf.IsBlocked(target, gm, _hero.GridPosition)
            ? _pf.FindNearestFree(target, start, gm)
            : target;

        if (adj == start) { _state.EndCalc("PathfindAndMove adj=start"); yield break; }

        yield return null;

        // J1/J2 — systeme UNIFIE : un seul A* mele marche et saut (RunAStarJumps). Le chemin
        // renvoye contient des aretes de saut (pas non adjacents) ; ExecuteMixedPath execute
        // les runs de marche (course) et les sauts (HeroJump). Remplace la boucle gloutonne
        // NavigateLoop (conservee dormante ci-dessous, retiree en J3).
        var path = _pf.RunAStarJumps(start, adj, gm, start);
        _state.EndCalc("PathfindAndMove RunAStarJumps");
        if (path != null && path.Count > 0)
        {
            yield return StartCoroutine(ExecuteMixedPath(start, path, gm));
        }
        else
        {
            EventBus.Publish(new OnNotification
            { Message = "Inaccessible depuis ici !", Type = NotificationType.Warning });
        }
    }

    public IEnumerator NavigateLoop(Vector2Int start, Vector2Int target, IGridContext gm)
    {
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) yield break;
        }
        var current = start;
        int maxJumps = 5;
        int jumps = 0;

        // Heros sur une case fog : d'abord rejoindre la case revelee la plus proche.
        if (!_pf.IsRevealed(current, gm))
        {
            var near = _pf.FindNearestRevealedFrom(current, gm, current);
            if (near.HasValue)
            {
                var j = HeroJump.Instance;
                if (j != null)
                {
                    j.TryJumpToRevealed(current, near.Value, gm);
                    yield return new WaitUntil(() => !j.IsJumping);
                    current = _hero.GridPosition;
                }
            }
        }

        // F2/F3 anti-oscillation : memoire des cases deja atteintes par saut.
        var visited = new HashSet<Vector2Int> { current };

        while (current != target && jumps <= maxJumps)
        {
            _pf.BuildBlockedCache();

            // Option MARCHE : A* sur le terrain revele (cout = longueur du chemin).
            var path = _pf.RunAStar(current, target, gm, current);
            float walkCost = (path != null && path.Count > 0) ? path.Count : float.MaxValue;

            // Option SAUT : meilleur atterrissage vers la cible (hors cases deja visitees).
            // Cout = distance(current->launchpad) + 1 (le saut) + distance(atterrissage->cible).
            var landing = _pf.FindJumpLanding(current, target, gm, current, visited);
            var launchpad = _pf.PendingLaunchpad;
            float jumpCost = float.MaxValue;
            if (landing.HasValue && !visited.Contains(landing.Value))
            {
                float toLaunch = (launchpad.HasValue && launchpad.Value != current)
                    ? _pf.Heuristic(current, launchpad.Value) : 0f;
                jumpCost = toLaunch + 1f + _pf.Heuristic(landing.Value, target);
            }

            if (_debugPath)
                Debug.Log("[HeroNav] " + current + "->" + target
                    + " marche=" + (walkCost == float.MaxValue ? "X" : walkCost.ToString("0.0"))
                    + " saut=" + (jumpCost == float.MaxValue ? "X" : jumpCost.ToString("0.0"))
                    + " landing=" + (landing.HasValue ? landing.Value.ToString() : "-")
                    + " margin=" + _jumpPreferMargin);

            // Aucune des deux options : on dump le contexte et on s'arrete proprement.
            if (walkCost == float.MaxValue && jumpCost == float.MaxValue)
            {
                DumpJumpContext(current, target, gm);
                _pf.LogNoJump(current, target, gm);
                EventBus.Publish(new OnNotification
                { Message = "Inaccessible depuis ici !", Type = NotificationType.Warning });
                break;
            }

            // ③ Choix du PLUS COURT : on saute si le saut est plus court que la marche (a la
            // marge pres), OU si la marche est impossible. Sinon on marche.
            bool preferJump = jumpCost != float.MaxValue
                && (walkCost == float.MaxValue || jumpCost + _jumpPreferMargin < walkCost);

            if (!preferJump)
            {
                // MARCHER le chemin A* jusqu'a la cible.
                yield return StartCoroutine(MoveAlongSegments(BuildSegments(current, path)));
                break;
            }

            // --- Branche SAUT ---
            var jump = HeroJump.Instance;
            if (jump == null) break;

            // Courir jusqu'au launchpad intermediaire si besoin...
            if (launchpad.HasValue && launchpad.Value != current)
            {
                if (_debugPath) Debug.Log("[HeroNav] Courir vers launchpad " + launchpad.Value);
                var lpPath = _pf.RunAStar(current, launchpad.Value, gm, current);
                if (lpPath != null && lpPath.Count > 0)
                {
                    yield return StartCoroutine(MoveAlongSegments(BuildSegments(current, lpPath)));
                    current = _hero.GridPosition;
                    _pf.BuildBlockedCache();
                }
            }
            // ...ou se rapprocher si l'atterrissage est au-dela de la portee de saut.
            else if (Mathf.Max(Mathf.Abs(landing.Value.x - current.x),
                               Mathf.Abs(landing.Value.y - current.y)) > jump.MaxJumpDistance)
            {
                var lp = _pf.FindLaunchPadFor(current, landing.Value, gm,
                    current, jump.MaxJumpDistance);
                if (lp.HasValue && lp.Value != current)
                {
                    var lpPath = _pf.RunAStar(current, lp.Value, gm, current);
                    if (lpPath != null && lpPath.Count > 0)
                    {
                        yield return StartCoroutine(MoveAlongSegments(BuildSegments(current, lpPath)));
                        current = _hero.GridPosition;
                        _pf.BuildBlockedCache();
                    }
                }
            }

            if (_debugPath) Debug.Log("[HeroNav] Saut auto vers " + landing.Value);
            bool jumped = jump.TryJumpToRevealed(current, landing.Value, gm);
            if (!jumped) { if (_debugPath) Debug.Log("[HeroNav] Saut refuse"); break; }

            yield return new WaitUntil(() => !jump.IsJumping);
            current = _hero.GridPosition;
            visited.Add(current);
            _pf.BuildBlockedCache();
            jumps++;
            yield return null;
        }
    }

    /// <summary>Diagnostic ①/② : dump de l'etat de la grille autour de `from`, dans les 8
    /// directions jusqu'a la portee 5, pour voir s'il existe une case REVELEE au-dela des
    /// 3 cases du scan actuel (prouve si c'est la portee de scan qui bride le saut).</summary>
    private void DumpJumpContext(Vector2Int from, Vector2Int target, IGridContext gm)
    {
        var dirs = new[]
        {
            Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right,
            new Vector2Int(1,1), new Vector2Int(-1,1),
            new Vector2Int(1,-1), new Vector2Int(-1,-1)
        };
        Debug.Log("[HeroNav] CONTEXTE " + from + "->" + target
            + " (dx=" + (target.x - from.x) + " dy=" + (target.y - from.y)
            + ") portee scan actuelle=3 :");
        foreach (var d in dirs)
        {
            string line = "  " + d + ": ";
            for (int dd = 1; dd <= 5; dd++)
            {
                var c = from + d * dd;
                if (!_pf.InBounds(c, gm)) { line += "[BORD]"; break; }
                var cell = gm.GetCell(c.x, c.y);
                if (cell == null) { line += "[NULL]"; break; }
                line += !cell.IsRevealed ? "[FOG]"
                      : (_pf.IsBlocked(c, gm, from) ? "[REV-BLK]" : "[REV-OK]");
                line += " ";
            }
            Debug.Log(line);
        }
    }

    // =========================================================================
    // EXECUTION D'UN CHEMIN MIXTE (J2) — marche + sauts issus de RunAStarJumps
    // =========================================================================

    private IEnumerator ExecuteMixedPath(Vector2Int start, List<Vector2Int> path, IGridContext gm)
    {
        var cur = start;
        int i = 0;
        int safety = 0;
        while (i < path.Count && safety++ < 64)
        {
            // 1) Accumuler un run de pas ADJACENTS (marche).
            int j = i;
            var prev = cur;
            while (j < path.Count && Cheby(path[j] - prev) <= 1) { prev = path[j]; j++; }

            if (j > i)
            {
                var walkPath = path.GetRange(i, j - i);
                yield return StartCoroutine(MoveAlongSegments(BuildSegments(cur, walkPath)));
                cur = _hero.GridPosition;
                i = j;
                if (i >= path.Count) break;
            }

            // 2) Arete de SAUT : cur -> path[i] (pas non adjacent, borne a MaxJumpDistance).
            var jump = HeroJump.Instance;
            if (jump == null) { if (_debugPath) Debug.Log("[HeroNav] HeroJump absent"); break; }
            if (_debugPath) Debug.Log("[HeroNav] Saut (chemin unifie) " + cur + " -> " + path[i]);
            bool jumped = jump.TryJumpToRevealed(cur, path[i], gm);
            if (!jumped) { if (_debugPath) Debug.Log("[HeroNav] Saut refuse " + path[i]); break; }
            yield return new WaitUntil(() => !jump.IsJumping);
            cur = _hero.GridPosition;
            i++;
            _pf.BuildBlockedCache();
            yield return null;
        }
    }

    private int Cheby(Vector2Int d) => Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y));

    // =========================================================================
    // MOUVEMENT FLUIDE
    // =========================================================================

    public IEnumerator MoveAlongSegments(List<HeroMoveSegment> segments)
    {
        _state.BeginMove("MoveAlongSegments start");

        // ── Stamina : tronquer le trajet (combat uniquement) ────────────────
        bool _staminaActive = TurnManager.Instance != null && TurnManager.Instance.IsActive;
        var stam = _staminaActive ? StaminaManager.Instance : null;
        if (stam != null && segments.Count > 0)
        {
            int totalCells = 0;
            foreach (var seg in segments)
            {
                var diff = seg.To - seg.From;
                totalCells += Mathf.Max(Mathf.Abs(diff.x), Mathf.Abs(diff.y));
            }

            int affordable = stam.MaxAffordableSteps();
            if (affordable <= 0 && totalCells > 0)
            {
                _state.EndMove("MoveAlongSegments stamina epuise");
                _anim?.ResetRun();
                _anim?.SetIdle();
                EventBus.Publish(new OnNotification
                { Message = "Épuisé !", Type = NotificationType.Warning });
                yield break;
            }

            if (totalCells > affordable)
            {
                var truncated = new List<HeroMoveSegment>();
                int remaining = affordable;
                foreach (var s in segments)
                {
                    var diff = s.To - s.From;
                    int segCells = Mathf.Max(Mathf.Abs(diff.x), Mathf.Abs(diff.y));
                    if (segCells <= remaining)
                    {
                        truncated.Add(s);
                        remaining -= segCells;
                    }
                    else if (remaining > 0)
                    {
                        var dir = Vector2Int.zero;
                        if (diff.x != 0) dir.x = diff.x > 0 ? 1 : -1;
                        if (diff.y != 0) dir.y = diff.y > 0 ? 1 : -1;
                        var partialTo = s.From + dir * remaining;
                        truncated.Add(new HeroMoveSegment(s.From, partialTo, s.SpriteDir));
                        remaining = 0;
                    }
                    if (remaining <= 0) break;
                }
                segments = truncated;
            }
            // Consommation cell par cell se fait dans la boucle ci-dessous
        }
        // ── Fin stamina ─────────────────────────────────────────────────────

        foreach (var seg in segments)
        {
            // Decomposer le segment en cases individuelles pour consommer stamina case par case
            var segDiff = seg.To - seg.From;
            int segCells = Mathf.Max(Mathf.Abs(segDiff.x), Mathf.Abs(segDiff.y));
            var segDir = Vector2Int.zero;
            if (segDiff.x != 0) segDir.x = segDiff.x > 0 ? 1 : -1;
            if (segDiff.y != 0) segDir.y = segDiff.y > 0 ? 1 : -1;

            _anim?.SetFacing(seg.SpriteDir);

            for (int c = 0; c < segCells; c++)
            {
                var cellFrom = seg.From + segDir * c;
                var cellTo = seg.From + segDir * (c + 1);

                // Consommer 1 pt endurance par case (combat uniquement)
                if (stam != null)
                    stam.ConsumeMove(1);

                var wFrom = _hero.GridToWorld(cellFrom);
                var wTo = _hero.GridToWorld(cellTo);
                float dist = Vector3.Distance(wFrom, wTo);
                float dur = Mathf.Max(dist / _hero.MoveSpeed, 0.01f);
                float elapsed = 0f;

                while (elapsed < dur)
                {
                    elapsed += Time.deltaTime;
                    transform.position = Vector3.Lerp(wFrom, wTo, Mathf.Clamp01(elapsed / dur));
                    _anim?.TickRun(seg.SpriteDir, Time.deltaTime);
                    yield return null;
                }

                transform.position = wTo;
                // 3c : etait _gridPos = cellTo. Appele a CHAQUE segment, donc la
                // dissimulation suit le heros case par case pendant qu'il traverse
                // un nuage — exactement comme l'ancienne lecture positionnelle.
                _hero.SetGridPosition(cellTo);
            }
        }

        _state.EndMove("MoveAlongSegments done");
        _anim?.ResetRun();
        _anim?.SetIdle();

        // R1b : toute la logique d'arrivee (pieges, collecte, PNJ adjacent, signal
        // de fin d'action — qui lit _suppressActionComplete) reste au coordinateur.
        _hero.NotifyArrivalAfterMove();
    }

    public List<HeroMoveSegment> BuildSegments(Vector2Int start, List<Vector2Int> path)
    {
        _moveSegments.Clear();
        var segs = _moveSegments;
        var cur = start;
        int i = 0;

        while (i < path.Count)
        {
            var firstDir = path[i] - cur;
            int run = 1;
            while (i + run < path.Count
                && (path[i + run] - path[i + run - 1]) == firstDir)
                run++;

            var to = path[i + run - 1];
            segs.Add(new HeroMoveSegment(cur, to, DominantDir(to - cur)));
            cur = to;
            i += run;
        }
        return segs;
    }

    private Vector2Int DominantDir(Vector2Int d)
    {
        if (d == Vector2Int.zero) return Vector2Int.down;
        if (Mathf.Abs(d.x) >= Mathf.Abs(d.y))
            return d.x > 0 ? Vector2Int.right : Vector2Int.left;
        return d.y > 0 ? Vector2Int.up : Vector2Int.down;
    }

    // =========================================================================
    // DEPLACEMENT CAVE (R2a) — arrive de HeroController ; l'A* cave vit dans
    // HeroPathfinder (RunAStarCave / FindAdjacentFreeCave). Entree publique :
    // HeroController.MoveOnGrid (facade).
    // =========================================================================

    /// <summary>
    /// Pathfind + deplacement sur IGridContext (cave).
    /// IsBlocked = gm.IsBlocked() -> respecte les murs cave ET ennemis reveles.
    /// Les cases non revelees sont traversables (pas d'arbres en cave).
    /// </summary>
    public IEnumerator PathfindAndMoveGrid(Vector2Int target, IGridContext gm)
    {
        if (_state.IsCalculating) yield break;
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) { Debug.LogError("[Hero] HeroPathfinder null!"); yield break; }
        }
        _state.BeginCalc("PathfindAndMoveGrid start");
        _pf.BuildBlockedCache();

        // Resoudre la case adjacente si la cible est bloquee (ennemi/mur)
        var dest = gm.IsBlocked(target.x, target.y)
            ? _pf.FindAdjacentFreeCave(target, gm) : target;

        if (!dest.HasValue || dest.Value == _hero.GridPosition)
        { _state.EndCalc("PathfindAndMoveGrid no dest"); yield break; }

        yield return null;

        // A* sur la cave — accepte cases non revelees comme traversables
        var path = _pf.RunAStarCave(_hero.GridPosition, dest.Value, gm);
        _state.EndCalc("PathfindAndMoveGrid path computed");

        if (path != null && path.Count > 0)
        {
            yield return StartCoroutine(MoveAlongSegments(BuildSegments(_hero.GridPosition, path)));
        }
        else
        {
            EventBus.Publish(new OnNotification
            { Message = "Inaccessible !", Type = NotificationType.Warning });
        }
    }
}
