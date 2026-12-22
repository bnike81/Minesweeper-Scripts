using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// HeroJumpNavigator — Tier 2 / PF-a. Composant extrait de HeroPathfinder.
///
/// Fournit les ARETES DE SAUT de l'A* unifie (HeroPathfinder.RunAStarJumps) : pour une
/// position donnee, les cases d'atterrissage revelees atteignables par-dessus une bande
/// (fog / arbres), via JumpNeighbours. S'appuie sur HeroPathfinder (_pf) pour les predicats
/// (InBounds / IsBlocked) et sur HeroJump.CanJump pour la faisabilite physique du saut.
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
