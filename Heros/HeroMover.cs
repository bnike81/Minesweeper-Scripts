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
///   - la navigation surface : A* unifie marche+saut (PathfindAndMove -> RunAStarJumps),
///     execute par ExecuteMixedPath.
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

        // Systeme UNIFIE : un seul A* mele marche et saut (RunAStarJumps). Le chemin renvoye
        // contient des aretes de saut (pas non adjacents) ; ExecuteMixedPath execute les runs
        // de marche (course) et les sauts (HeroJump).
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

    // R-2 : exécuter un chemin DÉJÀ calculé (marche + sauts, éventuellement un saut-révélation
    // final vers une case non révélée). Utilisé par HeroRevealer pour la révélation enchaînée.
    public IEnumerator RunMixedPath(Vector2Int start, List<Vector2Int> path, IGridContext gm)
    {
        yield return StartCoroutine(ExecuteMixedPath(start, path, gm));
    }

    // =========================================================================
    // EXECUTION D'UN CHEMIN MIXTE (J2) — marche + sauts issus de RunAStarJumps
    // =========================================================================

    private IEnumerator ExecuteMixedPath(Vector2Int start, List<Vector2Int> path, IGridContext gm)
    {
        var cur = start;
        int i = 0;
        int safety = 0;

        // C1-c (tour) : TOUT le chemin (marche + sauts) compte pour UNE SEULE action. On
        // supprime le signal de fin d'action de chaque segment intermédiaire ; il sera émis
        // une seule fois à l'arrivée finale (plus bas), pour que les ennemis ne jouent
        // qu'APRÈS la destination — et pas au moment où l'on rengaine pour sauter.
        if (_hero != null) _hero.SuppressActionComplete = true;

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

        // C1 : décision dégaine/rengaine UNIQUEMENT à la DESTINATION FINALE du chemin.
        // Pendant le déplacement, rien ne se dégaine/rengaine (une traversée de radius ne change
        // rien). À l'arrivée, selon qu'on est perçu ou non :
        //   • perçu + épée pas en main → DÉGAINE (on finit en confrontation, ex. destination dans
        //     un radius, ou redégaine après un saut encore en confrontation) ;
        //   • plus perçu + épée en main → RENGAINE (on quitte la confrontation) ;
        //   • perçu + déjà en main → rien ; non perçu + pas en main (traversée) → rien.
        // Collecte d'item en cours à l'arrivée : on LAISSE l'anim Collect se TERMINER avant de
        // décider dégaine/rengaine, pour que Collect et le dégaine ne se jouent pas en même temps.
        // (HeroInteraction.TryCollect, appelé dans NotifyArrivalAfterMove, pose IsUILocked pendant
        // le ramassage puis le libère au callback de ItemPickupUI.) Finir la 1ʳᵉ action, puis la 2ᵉ.
        var hsCollect = HeroState.Instance;
        if (hsCollect != null && hsCollect.IsUILocked)
        {
            float toCollect = 6f;   // garde-fou > SafetyUnlock (5 s) côté HeroInteraction
            while (hsCollect.IsUILocked && toCollect > 0f) { toCollect -= Time.deltaTime; yield return null; }
        }

        var combatEnd = HeroCombat.Instance;
        var tmEnd = TurnManager.Instance;
        if (combatEnd != null && tmEnd != null && combatEnd.CurrentWeapon == HeroWeapon.Sword)
        {
            bool perceived = tmEnd.HeroPerceived;
            if (perceived && !combatEnd.IsInCombat)
            {
                bool drawn = false;
                combatEnd.DrawForJump(() => drawn = true);
                float toD = 2f;
                while (!drawn && toD > 0f) { toD -= Time.deltaTime; yield return null; }
            }
            else if (!perceived && combatEnd.IsInCombat)
            {
                bool sheathed = false;
                combatEnd.SheatheForJump(() => sheathed = true);
                float toS = 2f;
                while (!sheathed && toS > 0f) { toS -= Time.deltaTime; yield return null; }
            }
        }

        // C1-c (tour) : fin de l'action unique. On réémet le signal UNE fois, ici, à la
        // destination finale → c'est maintenant que les ennemis prennent leur tour (jamais
        // au milieu d'un enchaînement marche+sauts). L'ordre importe : la redégaine ci-dessus
        // a déjà remis l'épée en main avant ce signal.
        if (_hero != null) _hero.SuppressActionComplete = false;
        if (TurnManager.Instance != null)
            EventBus.Publish(new OnHeroActionComplete());

        // Ramassage POST-FUITE. Si un collect restait en attente a la destination (TryCollect l'a
        // differe parce que le combat etait actif pendant le trajet) ET que le combat vient de se
        // TERMINER (fuite → Inactive, resolu par le re-check dans OnHeroActionDone ci-dessus), on
        // ramasse MAINTENANT — donc APRES la rengaine : ordre « rengaine puis ramassage ». Gere
        // aussi le cas d'un trajet qui finit par un SAUT (NotifyArrivalAfterMove non rappele).
        // Si le combat CONTINUE (cas normal, pas de fuite), on ne traine pas l'intention : on la
        // resout comme avant (report post-combat / clic manuel).
        var stCollect = HeroState.Instance;
        if (stCollect != null && stCollect.CollectOnArrival)
        {
            var tmC = TurnManager.Instance;
            if (tmC == null || !tmC.IsActive)
                HeroInteraction.Instance?.TryCollect(_hero.GridPosition);
            else
                stCollect.CollectOnArrival = false;
        }
    }

    private int Cheby(Vector2Int d) => Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y));

    // =========================================================================
    // MOUVEMENT FLUIDE
    // =========================================================================

    public IEnumerator MoveAlongSegments(List<HeroMoveSegment> segments)
    {
        _state.BeginMove("MoveAlongSegments start");

        // ── Stamina SPATIALE (S1/S2) ─────────────────────────────────────────
        // Le coût n'est plus lié au drapeau combat mais à la PERCEPTION : un pas coûte 1
        // seulement si sa case de DÉPART est dans un rayon de perception
        // (TurnManager.HeroPerceived) ; hors rayon = gratuit et non compté. Le « 1ʳᵉ action
        // du tour gratuite » (FreeSteps) et le seuil « ≥ 2 pour une action payante » sont
        // gérés par StaminaManager.StepPerceived(). Plus de troncature a priori (la perception
        // change au fil du trajet) : on évalue case par case, et on ARRÊTE à l'effondrement.
        var stam = StaminaManager.Instance;
        bool collapsed = false;
        // ── Fin stamina ─────────────────────────────────────────────────────

        foreach (var seg in segments)
        {
            if (collapsed) break;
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

                // S1/S2 : coût SPATIAL. Le pas « compte » s'il se fait EN confrontation :
                // case de DÉPART perçue (HeroPerceived, temps réel) OU case d'ARRIVÉE perçue
                // (IsCellPerceived(cellTo)). Tester l'arrivée fait que le pas qui ENTRE dans un
                // rayon est LUI-MÊME la 1re action (gratuite via free-first). Départ perçu garde
                // « sortie payante ». Les deux bouts hors rayon : gratuit, non compté.
                bool srcPerceived = TurnManager.Instance != null && TurnManager.Instance.HeroPerceived;
                bool dstPerceived = TurnManager.Instance != null && TurnManager.Instance.IsCellPerceived(cellTo);
                if (stam != null && (srcPerceived || dstPerceived))
                {
                    // 1re action du tour gratuite ; sinon 1 pt. À 0 → effondrement : on ARRÊTE le
                    // trajet (pas non joué). L'état « épuisé » lui-même (statut + notification) est
                    // posé par StaminaManager à la fin de l'action — une seule logique d'épuisement.
                    if (stam.StepPerceived() == StaminaManager.MoveStepResult.Collapsed)
                    {
                        collapsed = true;
                        break;   // on NE fait PAS ce pas ; le foreach s'arrête via 'collapsed'
                    }
                }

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

                // S1/S2 : SORTIE de perception (depart percu, arrivee non percue) → on rouvre la
                // fenetre « 1re action gratuite », comme au debut d'un tour heros. Ainsi, en
                // exploration, re-entrer dans un rayon redonne une action gratuite, et traverser
                // deux rayons distincts renouvelle la gratuite entre les deux. Tant qu'on reste
                // percu (meme rayons superposes), pas de rafraichissement. Fait APRES avoir paye
                // ce pas de sortie (donc la sortie reste payante).
                if (stam != null && srcPerceived && !dstPerceived)
                    stam.RefreshFreeAction();
            }
        }

        _state.EndMove("MoveAlongSegments done");
        _anim?.ResetRun();
        if (HeroCombat.Instance != null && HeroCombat.Instance.IsInCombat)
            HeroCombat.Instance.RestoreCombatIdle();   // C1-b : épée en main
        else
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
