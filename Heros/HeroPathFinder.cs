using UnityEngine;
using UnityEngine.InputSystem;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeroPathfinder - Tout ce qui concerne le calcul de chemin et navigation.
/// Separe de HeroController pour la lisibilite.
/// Utilise par HeroController via HeroPathfinder.Instance.
/// </summary>
public class HeroPathfinder : MonoBehaviour
{
    public static HeroPathfinder Instance { get; private set; }

    private HeroJumpNavigator _jumpNav;   // PF-a : navigation par sauts (fog)

    [Header("=== Pathfinding ===")]
    [Tooltip("Penalite virage 90deg")]
    [SerializeField, Range(0f, 3f)] private float _turnPenalty = 0.5f;
    [Tooltip("Bonus continuite direction")]
    [SerializeField, Range(0f, 1f)] private float _diagBonus = 0.1f;

    [Tooltip("J1 — cout d'un SAUT par case franchie dans l'A* unifie marche+saut. >1 pour " +
             "que la marche gagne a longueur egale : le saut n'est choisi que s'il raccourcit " +
             "vraiment le trajet. Defaut 1.5.")]
    [SerializeField] private float _jumpStepCost = 1.5f;

    [Tooltip("J1 — cout FIXE ajoute a CHAQUE saut (en plus du cout par case). C'est le bouton " +
             "principal de reticence : le saut n'est choisi que si le detour a pied evite " +
             "depasse ~ce cout. Monte-le pour que la marche reste prioritaire sur les petits " +
             "ecarts, baisse-le pour sauter plus volontiers. Defaut 3.")]
    [SerializeField] private float _jumpFlatCost = 3f;

    // Cache obstacles - reconstruit avant chaque A*
    private static readonly HashSet<Vector2Int> _blockedCache = new HashSet<Vector2Int>();
    private bool _cacheBuilt = false;
    private float _cellStep = GridGeometry.CellStep;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
        _jumpNav = GetComponent<HeroJumpNavigator>();   // PF-a
        if (_jumpNav == null) Debug.LogError("[HeroPathfinder] HeroJumpNavigator manquant sur le GO!");
    }

    private void Start()
    {
        _cellStep = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
    }

    private void OnEnable() { EventBus.Subscribe<OnGridGenerated>(OnGrid); }
    private void OnDisable() { EventBus.Unsubscribe<OnGridGenerated>(OnGrid); }
    private void OnGrid(OnGridGenerated e)
        => _cellStep = ActiveGrid.Current?.CellStep ?? _cellStep;

    // =========================================================================
    // API publique - appelee par HeroController
    // =========================================================================

    public void BuildBlockedCache()
    {
        _blockedCache.Clear();

        // Conversion monde -> grille DÉLÉGUÉE à la grille active (chantier ②, 2d).
        //
        // Avant, chaque boucle ci-dessous faisait sa propre division :
        //     int wy = Mathf.RoundToInt(obj.transform.position.y / step);
        // Or UndergroundGrid applique un décalage _worldOriginY dans son
        // GridToWorld / WorldToGrid. En grotte, cette division produisait donc un
        // indice GLOBAL, alors que IsBlocked() est interrogé en coordonnées
        // LOCALES à la couche : les deux ne se rencontraient pas. Ça ne se voyait
        // pas, parce que les grottes ne contiennent aujourd hui que des ennemis —
        // qui sont ajoutés plus bas via ei.GridX/GridY, donc correctement. Le jour
        // où un décor ou un PNJ existera sous terre, ça se verrait.
        var grid = ActiveGrid.Current;
        if (grid == null) { _cacheBuilt = true; return; }

        // ── WorldObject — EXCLURE les GroundItem (fix v13 precedent) ─────────
        foreach (var wo in FindObjectsOfType<WorldObject>())
        {
            if (wo.GetComponent<GroundItem>() != null) continue;
            var gp = grid.WorldToGrid(wo.transform.position);
            _blockedCache.Add(gp);
        }

        // ── NPC ──────────────────────────────────────────────────────────────
        foreach (var npc in FindObjectsOfType<NPC>())
        {
            var gp = grid.WorldToGrid(npc.transform.position);
            _blockedCache.Add(gp);
        }

        // ── EnemyInstance — v13 FIX : utiliser GridX/GridY, pas transform ────
        // Les sprites d ennemis ont des offsets visuels qui cassent l arrondi
        // depuis transform.position. On lit directement les coordonnees
        // logiques qui sont la source de verite.
        foreach (var ei in FindObjectsOfType<EnemyInstance>())
        {
            if (ei.IsDead) continue; // ignorer les ennemis morts
            _blockedCache.Add(new Vector2Int(ei.GridX, ei.GridY));
        }

        // ── MerchantNPC ──────────────────────────────────────────────────────
        foreach (var m in FindObjectsOfType<MerchantNPC>())
        {
            var gp = grid.WorldToGrid(m.transform.position);
            _blockedCache.Add(gp);
        }

        // ── CampfireNPC ──────────────────────────────────────────────────────
        foreach (var c in FindObjectsOfType<CampfireNPC>())
        {
            var gp = grid.WorldToGrid(c.transform.position);
            _blockedCache.Add(gp);
        }

        _cacheBuilt = true;
    }

    public bool IsBlocked(Vector2Int pos, IGridContext gm, Vector2Int heroPos)
    {
        if (!InBounds(pos, gm)) return true;
        if (pos == heroPos) return false;
        // Cases montagne = infranchissables
        var cell = gm.GetCell(pos.x, pos.y);
        if (cell != null && (cell.IsMountainReserved || cell.IsCoastWater)) return true;

        // ── Obstacles STRUCTURELS de l intérieur ──────────────────────────────
        //
        // En intérieur, les murs ne sont pas des cases « non révélées » : toutes
        // les cellules d IndoorTilemapGrid sont ForceReveal() dès la construction,
        // parce qu une cabane n a rien à cacher. Les obstacles y viennent des
        // tuiles (wallBackground, collisions, absence de background), que seule
        // IndoorTilemapGrid.IsBlocked sait lire. Sans ce test, une fois les bornes
        // corrigées, le héros traverserait les murs de la cabane.
        //
        // Le test est volontairement LIMITÉ à l intérieur. Sur la surface,
        // GridManager.IsBlocked répond « case dangereuse ET révélée » — donc un
        // piège révélé. Or marcher sur un piège est une mécanique du jeu : le
        // héros doit pouvoir s y faire prendre. Déléguer partout interdirait de
        // marcher sur les pièges. La sémantique d IsBlocked diffère donc d une
        // grille à l autre, et c est une question à reprendre proprement — elle
        // est notée, mais ce n est pas une correction de bug.
        if (ActiveGrid.Layer == GridLayer.Indoor && gm.IsBlocked(pos.x, pos.y))
            return true;

        // ── Murs/contours STRUCTURELS de la grotte ────────────────────────────
        //
        // Même piège qu'en intérieur, pour une raison voisine : en grotte, les
        // murs de contour et la roche pleine (_isFloor == false) sont ForceReveal()
        // dès la génération — ce sont donc des cases RÉVÉLÉES. Le test !IsRevealed
        // ci-dessous ne peut pas les attraper, et sans délégation le pathfinder les
        // croyait marchables : le héros traversait alors murs et contours.
        //
        // Seul UndergroundGrid.IsBlocked connaît _isFloor. On lui délègue donc en
        // grotte, exactement comme en intérieur. C'est sûr ici — contrairement à la
        // surface où marcher sur un piège révélé est voulu : en grotte, IsBlocked
        // ne bloque NI les pièges NI le sol (révélé comme caché, ce dernier déjà
        // filtré plus bas), mais seulement les murs/contours, le sol encore caché
        // et l'ennemi révélé. Les portails (ouvertures) y restent praticables.
        // Le survol du sol caché, lui, reste géré par le SAUT (IsHardWall), pas ici.
        if (ActiveGrid.Layer == GridLayer.Underground && gm.IsBlocked(pos.x, pos.y))
            return true;

        if (!IsRevealed(pos, gm)) return true;
        return _cacheBuilt && _blockedCache.Contains(pos);
    }

    // La surcharge « compatibilité GridManager direct » a été SUPPRIMÉE ici
    // (chantier ②, phase 2c). Elle ne faisait que transtyper son paramètre en
    // IGridContext et rappeler la vraie méthode ci-dessus. Tous les appelants
    // passent déjà un IGridContext — à l intérieur de ce fichier comme depuis
    // HeroController, qui fournit ActiveGrid.Current — donc elle ne servait plus,
    // et la garder après migration en aurait fait un doublon exact.

    public bool IsRevealed(Vector2Int p, IGridContext gm)
    {
        if (!InBounds(p, gm)) return false;
        var cell = gm.GetCell(p.x, p.y);
        return cell != null && cell.IsRevealed;
    }

    /// <summary>
    /// Bornes de la grille ACTIVE — on les demande à la grille.
    ///
    /// C était auparavant :
    ///     p.x >= 0 && p.y >= 0 && p.x < gm.Width && p.y < gm.Height
    ///
    /// Ce test suppose qu une grille commence à (0,0). C est vrai de la surface, de
    /// la grotte et de l arène — mais PAS de l intérieur : IndoorTilemapGrid tire
    /// ses bornes du cellBounds de sa Tilemap, donc son origine est l endroit où
    /// les tuiles ont été peintes, souvent négatif. Width et Height n y sont que la
    /// TAILLE (_bounds.size), pas le maximum atteignable.
    ///
    /// Conséquence : dans une cabane dont les tuiles commencent à x = -4, toutes
    /// les cases de x négatif étaient jugées hors grille. IsRevealed renvoyait donc
    /// false, IsBlocked renvoyait true, et le héros ne pouvait aller nulle part —
    /// ni se déplacer, ni ressortir : il restait planté sur la case de la porte.
    ///
    /// IGridContext.IsInBounds existe déjà et chaque grille l implémente avec ses
    /// VRAIES bornes. Pour la surface, la grotte et l arène le résultat est
    /// identique au test précédent (leurs IsInBounds sont bien 0-basés), donc ce
    /// changement n a aucun effet là-bas.
    /// </summary>
    public bool InBounds(Vector2Int p, IGridContext gm)
        => gm != null && gm.IsInBounds(p.x, p.y);

    public float Heuristic(Vector2Int a, Vector2Int b)
    {
        int dx = Mathf.Abs(a.x - b.x);
        int dy = Mathf.Abs(a.y - b.y);
        return dx + dy - 0.586f * Mathf.Min(dx, dy);
    }

    // =========================================================================
    // A* Pathfinding
    // =========================================================================

    // Buffers statiques A* � z�ro allocation � chaque d�placement h�ros
    private static readonly List<HeroANode> _astarOpen = new List<HeroANode>(64);
    private static readonly HashSet<Vector2Int> _astarClosed = new HashSet<Vector2Int>();
    private static readonly Dictionary<Vector2Int, Vector2Int> _astarCameFrom = new Dictionary<Vector2Int, Vector2Int>();
    private static readonly Dictionary<Vector2Int, float> _astarGScore = new Dictionary<Vector2Int, float>();
    private static readonly Dictionary<Vector2Int, Vector2Int> _astarDirMap = new Dictionary<Vector2Int, Vector2Int>();
    private static readonly List<Vector2Int> _astarResult = new List<Vector2Int>(32);

    public List<Vector2Int> RunAStar(Vector2Int start, Vector2Int goal,
        IGridContext gm, Vector2Int heroPos)
    {
        _astarOpen.Clear();
        _astarClosed.Clear();
        _astarCameFrom.Clear();
        _astarGScore.Clear();
        _astarGScore[start] = 0f;
        _astarDirMap.Clear();
        _astarDirMap[start] = Vector2Int.zero;

        var open = _astarOpen;
        var closed = _astarClosed;
        var cameFrom = _astarCameFrom;
        var gScore = _astarGScore;
        var dirMap = _astarDirMap;

        open.Add(new HeroANode(start, Heuristic(start, goal)));
        int iter = 0;

        while (open.Count > 0 && iter++ < 1500)
        {
            int bi = 0;
            for (int i = 1; i < open.Count; i++)
                if (open[i].F < open[bi].F) bi = i;
            var cur = open[bi]; open.RemoveAt(bi);

            if (cur.Pos == goal) return Reconstruct(cameFrom, goal, start);
            closed.Add(cur.Pos);

            var prevDir = dirMap.GetValueOrDefault(cur.Pos, Vector2Int.zero);
            foreach (var (next, cost) in GetNeighbours(cur.Pos, gm, heroPos))
            {
                if (closed.Contains(next)) continue;
                var newDir = next - cur.Pos;
                float penalty = CalcTurnPenalty(prevDir, newDir);
                float bonus = (prevDir != Vector2Int.zero && newDir == prevDir)
                                ? _diagBonus : 0f;
                float g = gScore.GetValueOrDefault(cur.Pos, float.MaxValue)
                                + cost + penalty - bonus;

                if (g < gScore.GetValueOrDefault(next, float.MaxValue))
                {
                    gScore[next] = g;
                    cameFrom[next] = cur.Pos;
                    dirMap[next] = newDir;
                    open.Add(new HeroANode(next, g + Heuristic(next, goal)));
                }
            }
        }
        return null;
    }

    // =========================================================================
    // A* UNIFIE marche + saut (J1) — un seul chemin qui mele pas de marche et aretes
    // de saut (par-dessus une bande fog/arbres). Les aretes de saut viennent de
    // HeroJumpNavigator.JumpNeighbours, bornees a MaxJumpDistance, cout _jumpStepCost
    // par case. Le chemin renvoye contient des pas NON adjacents la ou il y a saut ;
    // HeroMover.ExecuteMixedPath les execute via HeroJump.
    // =========================================================================
    public List<Vector2Int> RunAStarJumps(Vector2Int start, Vector2Int goal,
        IGridContext gm, Vector2Int heroPos, bool revealGoal = false)
    {
        _astarOpen.Clear();
        _astarClosed.Clear();
        _astarCameFrom.Clear();
        _astarGScore.Clear();
        _astarGScore[start] = 0f;
        _astarDirMap.Clear();
        _astarDirMap[start] = Vector2Int.zero;

        var open = _astarOpen;
        var closed = _astarClosed;
        var cameFrom = _astarCameFrom;
        var gScore = _astarGScore;
        var dirMap = _astarDirMap;

        open.Add(new HeroANode(start, Heuristic(start, goal)));
        int iter = 0;

        while (open.Count > 0 && iter++ < 2000)
        {
            int bi = 0;
            for (int i = 1; i < open.Count; i++)
                if (open[i].F < open[bi].F) bi = i;
            var cur = open[bi]; open.RemoveAt(bi);

            if (cur.Pos == goal) return Reconstruct(cameFrom, goal, start);
            closed.Add(cur.Pos);

            var prevDir = dirMap.GetValueOrDefault(cur.Pos, Vector2Int.zero);

            // Aretes de MARCHE (revele, adjacent).
            foreach (var (next, cost) in GetNeighbours(cur.Pos, gm, heroPos))
                Relax(cur.Pos, prevDir, next, cost, goal, open, closed, cameFrom, gScore, dirMap);

            // Aretes de SAUT (par-dessus une bande, <= MaxJumpDistance).
            if (_jumpNav != null)
                foreach (var (next, cost) in _jumpNav.JumpNeighbours(cur.Pos, gm, heroPos, _jumpStepCost, _jumpFlatCost))
                    Relax(cur.Pos, prevDir, next, cost, goal, open, closed, cameFrom, gScore, dirMap);

            // R-2 : saut-REVELATION final vers une cible NON revelee. Tous les noeuds atteints
            // sont reveles-marchables ; si la cible est a portee de saut depuis cur et que le
            // saut est faisable (CanJump), on relache l'arete cur->goal. L'A* peut donc atteindre
            // une cible NON revelee par marche + sauts enchaines + un dernier saut qui la revele.
            if (revealGoal && cur.Pos != goal)
            {
                int dg = Mathf.Max(Mathf.Abs(goal.x - cur.Pos.x), Mathf.Abs(goal.y - cur.Pos.y));
                var jmpR = HeroJump.Instance;
                int maxJ = jmpR != null ? jmpR.MaxJumpDistance : 3;
                if (dg >= 2 && dg <= maxJ && jmpR != null && jmpR.CanJump(cur.Pos, goal, gm))
                    Relax(cur.Pos, prevDir, goal, _jumpFlatCost + dg * _jumpStepCost,
                          goal, open, closed, cameFrom, gScore, dirMap);
            }
        }
        return null;
    }

    // Relachement d'une arete (marche OU saut) pour l'A* unifie.
    /// <summary>
    /// R-2 : chemin vers une cible NON revelee. Reutilise l'A* unifie (marche + sauts, avec ses
    /// penalites de virage → trajectoires droites) en autorisant un dernier saut-REVELATION sur
    /// la cible depuis n'importe quel launchpad revele a portee. La derniere case du chemin est
    /// la cible (atteinte par saut, revelee a l'atterrissage). null si inatteignable.
    /// </summary>
    public List<Vector2Int> RunAStarReveal(Vector2Int start, Vector2Int target,
        IGridContext gm, Vector2Int heroPos)
        => RunAStarJumps(start, target, gm, heroPos, revealGoal: true);

    private void Relax(Vector2Int curPos, Vector2Int prevDir, Vector2Int next, float cost,
        Vector2Int goal, List<HeroANode> open, HashSet<Vector2Int> closed,
        Dictionary<Vector2Int, Vector2Int> cameFrom, Dictionary<Vector2Int, float> gScore,
        Dictionary<Vector2Int, Vector2Int> dirMap)
    {
        if (closed.Contains(next)) return;
        var newDir = next - curPos;
        float penalty = CalcTurnPenalty(prevDir, newDir);
        float bonus = (prevDir != Vector2Int.zero && newDir == prevDir) ? _diagBonus : 0f;
        float g = gScore.GetValueOrDefault(curPos, float.MaxValue) + cost + penalty - bonus;
        if (g < gScore.GetValueOrDefault(next, float.MaxValue))
        {
            gScore[next] = g;
            cameFrom[next] = curPos;
            dirMap[next] = newDir;
            open.Add(new HeroANode(next, g + Heuristic(next, goal)));
        }
    }

    private float CalcTurnPenalty(Vector2Int prev, Vector2Int next)
    {
        if (prev == Vector2Int.zero || next == prev) return 0f;
        float dot = Vector2.Dot((Vector2)prev, (Vector2)next);
        float angle = Mathf.Acos(Mathf.Clamp(
            dot / (prev.magnitude * next.magnitude), -1f, 1f)) * Mathf.Rad2Deg;
        // F1 (correctif « grand tour ») : la penalite de virage est un DEPARTAGEUR,
        // jamais un detour. Avant, un virage a 90° coutait _turnPenalty * 3 = 1.5 au
        // reglage par defaut — soit PLUS qu'un pas entier (cout cardinal = 1.0). L'A*
        // preferait donc un long trajet tout droit a un chemin court avec un virage.
        // On ramene le virage sous le cout d'un pas : il privilegie toujours les
        // chemins droits a longueur EGALE, sans jamais justifier un detour.
        // Le garde-fou Mathf.Min protege meme si _turnPenalty est monte dans l'inspector.
        float raw;
        if (angle >= 80f) raw = _turnPenalty;          // etait _turnPenalty * 3f
        else if (angle >= 40f) raw = _turnPenalty * 0.5f;
        else return 0f;
        return Mathf.Min(raw, 0.9f);                    // toujours < 1 pas
    }

    private IEnumerable<(Vector2Int, float)> GetNeighbours(Vector2Int pos,
        IGridContext gm, Vector2Int heroPos)
    {
        var card = new[]
        {
            Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left
        };
        var diag = new[]
        {
            new Vector2Int(1,1), new Vector2Int(-1,1),
            new Vector2Int(1,-1), new Vector2Int(-1,-1)
        };

        bool startUnrevealed = !IsRevealed(pos, gm);

        foreach (var d in card)
        {
            var n = pos + d;
            if (!InBounds(n, gm)) continue;
            if (IsBlocked(n, gm, heroPos)) continue;
            if (!IsRevealed(n, gm) && !startUnrevealed) continue;
            yield return (n, 1f);
        }
        foreach (var d in diag)
        {
            var n = pos + d;
            var c1 = new Vector2Int(pos.x + d.x, pos.y);
            var c2 = new Vector2Int(pos.x, pos.y + d.y);
            if (!InBounds(n, gm)) continue;
            if (IsBlocked(n, gm, heroPos)) continue;
            if (!IsRevealed(n, gm)) continue;
            if (IsBlocked(c1, gm, heroPos) || IsBlocked(c2, gm, heroPos)) continue;
            yield return (n, 1.2f);
        }
    }

    // =========================================================================
    // Navigation avec sauts
    // =========================================================================

    // R2b/J3 : l'ancien systeme de navigation par sauts GLOUTON (NavigateWithJumps,
    // puis NavigateLoop + FindJumpLanding/launchpad) a ete entierement retire. La
    // navigation par sauts passe desormais par l'A* UNIFIE (RunAStarJumps +
    // HeroJumpNavigator.JumpNeighbours + HeroJump.CanJump).

    // =========================================================================
    // Helpers de navigation
    // =========================================================================

    public Vector2Int? FindBestLaunchPad(Vector2Int hero, Vector2Int target,
        IGridContext gm)
    {
        Vector2Int? best = null;
        float bestScore = float.MaxValue;

        for (int maxD = 1; maxD <= 3; maxD++)
            for (int dx2 = -maxD; dx2 <= maxD; dx2++)
                for (int dy2 = -maxD; dy2 <= maxD; dy2++)
                {
                    if (Mathf.Max(Mathf.Abs(dx2), Mathf.Abs(dy2)) != maxD) continue;
                    var c = new Vector2Int(target.x + dx2, target.y + dy2);
                    if (!InBounds(c, gm)) continue;
                    var cell = gm.GetCell(c.x, c.y);
                    if (cell == null || !cell.IsRevealed) continue;
                    if (IsBlocked(c, gm, hero) && c != hero) continue;

                    float dh = Mathf.Max(Mathf.Abs(c.x - hero.x), Mathf.Abs(c.y - hero.y));
                    float score = maxD * 100f + dh;
                    if (score < bestScore) { bestScore = score; best = c; }
                }
        return best;
    }

    /// <summary>
    /// R-1 (revelation) : launchpad ALIGNE. On part de la cible et on avance VERS le heros le
    /// long de la ligne droite heros->cible ; on renvoie la 1ere case revelee-marchable d'ou le
    /// saut vers la cible est faisable (HeroJump.CanJump), dans la portee de saut. Garantit une
    /// approche + un saut DROITS (meme axe que heros->cible) et evite les detours lateraux.
    /// Renvoie null si aucune case de la ligne ne convient (l'appelant retombe sur FindNearestFree).
    /// </summary>
    public Vector2Int? FindAlignedLaunchPad(Vector2Int hero, Vector2Int target, IGridContext gm)
    {
        var jmp = HeroJump.Instance;
        int maxJump = jmp != null ? jmp.MaxJumpDistance : 3;

        int dx = hero.x - target.x, dy = hero.y - target.y;
        int steps = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
        if (steps == 0) return null;

        // Parcours de la ligne droite, de la cible vers le heros.
        for (int i = 1; i <= steps; i++)
        {
            int x = target.x + Mathf.RoundToInt((float)dx * i / steps);
            int y = target.y + Mathf.RoundToInt((float)dy * i / steps);
            var c = new Vector2Int(x, y);
            if (!InBounds(c, gm)) break;

            int dTarget = Mathf.Max(Mathf.Abs(c.x - target.x), Mathf.Abs(c.y - target.y));
            if (dTarget > maxJump) break;                       // au-dela de la portee de saut : stop
            if (!IsRevealed(c, gm) || IsBlocked(c, gm, hero)) continue;
            if (jmp == null || jmp.CanJump(c, target, gm)) return c;  // 1er launchpad aligne faisable
        }
        return null;
    }

    public Vector2Int FindNearestFree(Vector2Int blocked, Vector2Int from,
        IGridContext gm)
    {
        var dir = new Vector2Int(
            (int)Mathf.Sign(from.x - blocked.x),
            (int)Mathf.Sign(from.y - blocked.y));
        for (int i = 1; i <= 4; i++)
        {
            var c = blocked + dir * i;
            if (InBounds(c, gm) && IsRevealed(c, gm)
                && !IsBlocked(c, gm, from)) return c;
        }
        return from;
    }

    public List<Vector2Int> Reconstruct(Dictionary<Vector2Int, Vector2Int> came,
        Vector2Int end, Vector2Int start)
    {
        _astarResult.Clear();
        var path = _astarResult;
        var cur = end;
        while (came.ContainsKey(cur) && cur != start)
        { path.Insert(0, cur); cur = came[cur]; }
        return path;
    }

    // =========================================================================
    // A* CAVE (R2a) — loge ici depuis HeroController.
    // A* simple 4 directions, bloque via gm.IsBlocked (murs + ennemis reveles),
    // cases non revelees traversables, SANS penalite de virage (contrairement a
    // RunAStar surface). Comportement distinct, donc methode distincte.
    // =========================================================================

    private static readonly Vector2Int[] _dirs4Cave =
    {
        Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right
    };

    /// <summary>A* cave — cases non revelees traversables, murs bloques via gm.IsBlocked.</summary>
    public List<Vector2Int> RunAStarCave(Vector2Int start, Vector2Int goal, IGridContext gm)
    {
        var open = new List<HeroANode>(64);
        var closed = new HashSet<Vector2Int>();
        var came = new Dictionary<Vector2Int, Vector2Int>();
        var gScore = new Dictionary<Vector2Int, float>();

        gScore[start] = 0f;
        open.Add(new HeroANode(start, Heuristic(start, goal)));
        int iter = 0;

        while (open.Count > 0 && iter++ < 1500)
        {
            int bi = 0;
            for (int i = 1; i < open.Count; i++)
                if (open[i].F < open[bi].F) bi = i;
            var cur = open[bi]; open.RemoveAt(bi);

            if (cur.Pos == goal) return Reconstruct(came, goal, start);
            closed.Add(cur.Pos);

            foreach (var d in _dirs4Cave)
            {
                var n = cur.Pos + d;
                if (!gm.IsInBounds(n.x, n.y)) continue;
                if (closed.Contains(n)) continue;
                if (gm.IsBlocked(n.x, n.y) && n != goal) continue; // mur ou ennemi

                float g = gScore[cur.Pos] + 1f;
                if (!gScore.TryGetValue(n, out float old) || g < old)
                {
                    gScore[n] = g;
                    came[n] = cur.Pos;
                    float f = g + Heuristic(n, goal);
                    open.Add(new HeroANode(n, f));
                }
            }
        }
        return null;
    }

    public Vector2Int? FindAdjacentFreeCave(Vector2Int target, IGridContext gm)
    {
        foreach (var d in _dirs4Cave)
        {
            var n = target + d;
            if (!gm.IsInBounds(n.x, n.y)) continue;
            if (!gm.IsBlocked(n.x, n.y)) return n;
        }
        return null;
    }

}

// R2a : HeroANode vit desormais ici (deplace depuis HeroController) — il n'est
// utilise que par l'A* de HeroPathfinder (surface RunAStar + cave RunAStarCave).
public struct HeroANode
{
    public Vector2Int Pos;
    public float F;
    public HeroANode(Vector2Int p, float f) { Pos = p; F = f; }
}
