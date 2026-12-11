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

        var path = _pf.RunAStar(start, adj, gm, _hero.GridPosition);

        if (path != null && path.Count > 0)
        {
            _state.EndCalc("PathfindAndMove path found");
            var segs = BuildSegments(start, path);
            yield return StartCoroutine(MoveAlongSegments(segs));
            yield break;
        }

        _state.EndCalc("PathfindAndMove no direct path");
        yield return StartCoroutine(NavigateLoop(start, adj, gm));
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

        // F2 anti-oscillation : memoire des cases deja atteintes par saut. Sans elle,
        // le choix d'atterrissage (meilleur Heuristic vers la cible) pouvait renvoyer
        // vers la case de depart -> ping-pong A<->B jusqu'a maxJumps sans arriver.
        var visited = new HashSet<Vector2Int> { current };

        while (current != target && jumps <= maxJumps)
        {
            _pf.BuildBlockedCache();
            var path = _pf.RunAStar(current, target, gm, current);

            if (path != null && path.Count > 0)
            {
                var segs = BuildSegments(current, path);
                yield return StartCoroutine(MoveAlongSegments(segs));
                break;
            }

            if (_debugPath) Debug.Log("[Hero] Pas de chemin depuis " + current);

            var landing = _pf.FindJumpLanding(current, target, gm, current, visited);  // F3 : exclut les visitees
            if (!landing.HasValue)
            {
                _pf.LogNoJump(current, target, gm);
                EventBus.Publish(new OnNotification
                {
                    Message = "Inaccessible depuis ici !",
                    Type = NotificationType.Warning
                });
                break;
            }

            // F2 : si le meilleur atterrissage est une case deja atteinte, on tourne
            // en rond -> on s'arrete proprement au lieu de reboucler (anti ping-pong).
            if (visited.Contains(landing.Value))
            {
                if (_debugPath) Debug.Log("[Hero] Saut annule : atterrissage deja visite "
                    + landing.Value + " (oscillation evitee)");
                EventBus.Publish(new OnNotification
                {
                    Message = "Inaccessible depuis ici !",
                    Type = NotificationType.Warning
                });
                break;
            }

            var jump = HeroJump.Instance;
            if (jump == null) break;

            var launchpad = _pf.PendingLaunchpad;
            if (launchpad.HasValue && launchpad.Value != current)
            {
                Debug.Log("[Hero] Courir vers launchpad " + launchpad.Value);
                var lpPath = _pf.RunAStar(current, launchpad.Value, gm, current);
                if (lpPath != null && lpPath.Count > 0)
                {
                    yield return StartCoroutine(MoveAlongSegments(BuildSegments(current, lpPath)));
                    current = _hero.GridPosition;
                    _pf.BuildBlockedCache();
                }
            }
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

            Debug.Log("[Hero] Saut auto vers " + landing.Value);
            bool jumped = jump.TryJumpToRevealed(current, landing.Value, gm);
            if (!jumped) { Debug.Log("[Hero] Saut refuse"); break; }

            yield return new WaitUntil(() => !jump.IsJumping);
            current = _hero.GridPosition;
            visited.Add(current);                   // F2 : enregistrer la case atteinte
            _pf.BuildBlockedCache();
            jumps++;
            yield return null;
        }
    }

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
