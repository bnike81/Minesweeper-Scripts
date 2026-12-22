using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// HeroJumpNavigator — Tier 2 / PF-a. Composant extrait de HeroPathfinder.
///
/// Navigation par SAUTS au-dessus du brouillard : depuis la position courante (ou un
/// launchpad sur le bord de la zone revelee), trouve une case d'atterrissage revelee de
/// l'autre cote du fog, en direction de la cible. C'est le chemin emprunte par
/// HeroMover.NavigateLoop a chaque saut.
///
/// Il s'appuie sur HeroPathfinder (_pf) pour les predicats de grille (InBounds / IsBlocked /
/// Heuristic). HeroPathfinder garde les facades publiques (FindJumpLanding / PendingLaunchpad)
/// qui delguent ici — HeroMover / HeroController (via HeroPathfinder.Instance) ne changent pas.
///
/// A placer sur le MEME GameObject que HeroPathfinder.
/// </summary>
public class HeroJumpNavigator : MonoBehaviour
{
    [Header("=== Portee de saut ===")]
    [Tooltip("Nombre de cases scannees par direction pour trouver un atterrissage au-dela " +
             "d'une bande (fog / arbres). Monter pour franchir des bandes plus larges ; borne " +
             "en pratique par HeroJump.MaxJumpDistance (+ approche launchpad). Defaut 3.")]
    [SerializeField, Range(1, 8)] private int _scanRange = 3;

    private HeroPathfinder _pf;

    private void Awake()
    {
        _pf = GetComponent<HeroPathfinder>();
        if (_pf == null) Debug.LogError("[HeroJumpNavigator] HeroPathfinder manquant sur le GO!");
    }

    /// <summary>Launchpad intermediaire trouve lors du dernier FindJumpLanding (lu en facade
    /// par HeroPathfinder.PendingLaunchpad pour que NavigateLoop puisse y courir).</summary>
    public Vector2Int? PendingLaunchpad { get; private set; }
    private Vector2Int? _pendingLaunchpad { set => PendingLaunchpad = value; get => PendingLaunchpad; }

    /// <summary>
    /// Cherche une destination de saut valide depuis from vers target.
    /// Cherche d abord directement depuis from, puis cherche un launchpad
    /// sur le bord de la zone revelee depuis lequel sauter.
    /// </summary>
    public Vector2Int? FindJumpLanding(Vector2Int from, Vector2Int target,
        IGridContext gm, Vector2Int heroPos, HashSet<Vector2Int> visited = null)
    {
        // 1. Cherche direct depuis from (cas heros au bord)
        var direct = ScanJumpFromPos(from, target, gm, heroPos, visited);
        if (direct.HasValue) return direct;

        // 2. Heros loin du bord : chercher launchpad sur le bord dans
        //    toutes les directions, puis scanner depuis ces launchpads
        var dirs = new[]
        {
            Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right,
            new Vector2Int(1,1), new Vector2Int(-1,1),
            new Vector2Int(1,-1), new Vector2Int(-1,-1)
        };

        Vector2Int? bestLanding = null;
        Vector2Int? bestLaunchpad = null;
        float bestScore = float.MaxValue;

        foreach (var dir in dirs)
        {
            // Trouver la derniere case revelee libre dans cette direction
            // avant de tomber dans le fog ou hors grille = launchpad potentiel
            Vector2Int? launchpad = null;
            for (int d = 1; d <= 10; d++)
            {
                var c = from + dir * d;
                if (!_pf.InBounds(c, gm)) break;
                var cell = gm.GetCell(c.x, c.y);
                if (cell == null) break;

                if (cell.IsMountainReserved || cell.IsCoastWater) break; // mur dur
                bool landable = cell.IsRevealed && !_pf.IsBlocked(c, gm, heroPos);
                if (!landable) break;   // bord de la bande (fog OU arbre revele) : launchpad = derniere case marchable
                launchpad = c;
            }

            if (!launchpad.HasValue) continue;

            // Scanner depuis ce launchpad
            var landing = ScanJumpFromPos(launchpad.Value, target, gm, heroPos, visited);
            if (!landing.HasValue) continue;

            // Scorer par distance totale (launchpad + landing vers target)
            float score = _pf.Heuristic(launchpad.Value, from) * 0.3f
                        + _pf.Heuristic(landing.Value, target);
            if (score < bestScore)
            {
                bestScore = score;
                bestLanding = landing;
                bestLaunchpad = launchpad;
            }
        }

        // Stocker le launchpad pour que NavigateLoop puisse y courir
        _pendingLaunchpad = bestLaunchpad;
        return bestLanding;
    }

    /// <summary>Scanne depuis pos dans toutes les directions pour trouver
    /// une case revelee apres une zone fog.</summary>
    private Vector2Int? ScanJumpFromPos(Vector2Int pos, Vector2Int target,
        IGridContext gm, Vector2Int heroPos, HashSet<Vector2Int> visited = null)
    {
        var dirs = new[]
        {
            new Vector2Int(System.Math.Sign(target.x - pos.x),
                           System.Math.Sign(target.y - pos.y)),
            Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right,
            new Vector2Int(1,1), new Vector2Int(-1,1),
            new Vector2Int(1,-1), new Vector2Int(-1,-1)
        };

        Vector2Int? best = null;
        float bestScore = float.MaxValue;

        foreach (var dir in dirs)
        {
            bool passedBand = false;
            for (int d = 1; d <= _scanRange; d++)
            {
                var c = pos + dir * d;
                if (!_pf.InBounds(c, gm)) break;
                var cell = gm.GetCell(c.x, c.y);
                if (cell == null) break;

                // Mur DUR : on ne saute jamais par-dessus une montagne ou la mer.
                if (cell.IsMountainReserved || cell.IsCoastWater) break;

                bool landable = cell.IsRevealed && !_pf.IsBlocked(c, gm, heroPos);
                if (landable)
                {
                    // Atterrissage valide SEULEMENT apres avoir franchi une bande (fog OU
                    // arbres reveles bloques). Avant la bande, c'est une case d'approche
                    // marchable : on continue a scanner (le deplacement a pied s'en charge).
                    if (passedBand)
                    {
                        // F3 (option B) : ignorer un atterrissage deja visite -> meilleur NON visite.
                        if (visited == null || !visited.Contains(c))
                        {
                            float score = _pf.Heuristic(c, target);
                            if (score < bestScore) { bestScore = score; best = c; }
                        }
                        break;
                    }
                    continue;
                }

                // Non marchable et non mur dur = bande franchissable (fog OU arbre revele).
                passedBand = true;
            }
        }
        return best;
    }

    /// <summary>J1 — aretes de SAUT pour l'A* unifie (HeroPathfinder.RunAStarJumps). Pour
    /// chaque direction, scanne par-dessus une bande (fog OU arbres reveles ; montagne/mer =
    /// mur dur) jusqu'a la portee de saut (bornee par MaxJumpDistance), et renvoie la premiere
    /// case revelee marchable au-dela d'au moins une case de bande, cout = distance * jumpStepCost.</summary>
    public IEnumerable<(Vector2Int, float)> JumpNeighbours(Vector2Int pos, IGridContext gm,
        Vector2Int heroPos, float jumpStepCost, float jumpFlatCost)
    {
        var jmp = HeroJump.Instance;
        if (jmp == null) yield break;
        int maxJump = Mathf.Min(_scanRange, jmp.MaxJumpDistance);

        // #3 — plus de limite aux 8 rayons droits : TOUTE case a portee de saut
        // (Chebyshev 2..maxJump) qui est revelee-marchable, dont le saut est faisable
        // (HeroJump.CanJump : non obstacle, portee, trajectoire degagee — meme regle que
        // l'execution, donc jamais de « Saut refuse ») et dont la trajectoire franchit au
        // moins une case NON marchable (vrai saut, pas une marche), devient une arete de
        // saut. Ca permet d'enchainer un sentier de tremplins meme DESALIGNE.
        for (int dx = -maxJump; dx <= maxJump; dx++)
            for (int dy = -maxJump; dy <= maxJump; dy++)
            {
                int cheby = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
                if (cheby < 2) continue;                       // 0/1 = marche, pas un saut
                var c = new Vector2Int(pos.x + dx, pos.y + dy);
                if (!_pf.InBounds(c, gm)) continue;
                var cell = gm.GetCell(c.x, c.y);
                if (cell == null) continue;
                if (!cell.IsRevealed || _pf.IsBlocked(c, gm, heroPos)) continue; // atterrissage utilisable
                if (!jmp.CanJump(pos, c, gm)) continue;        // faisabilite physique (source de verite)
                if (!CrossesGap(pos, c, gm, heroPos)) continue; // doit franchir une bande
                yield return (c, jumpFlatCost + cheby * jumpStepCost);
            }
    }

    /// <summary>La trajectoire from->to franchit-elle au moins une case NON marchable (fog
    /// ou bloquee) ? Si tout est marchable, l'A* marcherait : ce n'est pas un saut.</summary>
    private bool CrossesGap(Vector2Int from, Vector2Int to, IGridContext gm, Vector2Int heroPos)
    {
        int dx = to.x - from.x, dy = to.y - from.y;
        int steps = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
        for (int i = 1; i < steps; i++)
        {
            int x = from.x + Mathf.RoundToInt((float)dx * i / steps);
            int y = from.y + Mathf.RoundToInt((float)dy * i / steps);
            var c = new Vector2Int(x, y);
            var cell = gm.GetCell(x, y);
            bool walkable = cell != null && cell.IsRevealed && !_pf.IsBlocked(c, gm, heroPos);
            if (!walkable) return true;
        }
        return false;
    }
}
