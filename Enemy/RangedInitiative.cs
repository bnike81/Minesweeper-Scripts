using System;
using UnityEngine;

/// <summary>
/// RangedInitiative — condition d INITIATIVE a la revelation, partagee par ArcherWatcher
/// (ennemi ranged encore cache) et EnemyBehaviour (ennemi ranged qui vient d etre revele).
///
/// Un ennemi a distance (archer, goblin lance, etc.) prend l initiative de nous reperer et
/// de tirer, tel un eclaireur, UNIQUEMENT au moment de la revelation, si LES DEUX conditions
/// sont vraies :
///
///   Condition 1 — POSITION DE TIR (coherente avec le comportement de base) :
///     • heros DANS le losange de perception : Manhattan(heros, ennemi) ≤ perceptionRadius
///     • ET dans la FENETRE DE TIR Chebyshev : preferredMinDistance-1 ≤ Chebyshev ≤ attackRange
///       (= les cases r / F / A ; pas d initiative si colle a Chebyshev 1, il prefere reculer)
///
///   Condition 2 — CLAIRIERE :
///     • au moins revealedNeighborsRequired des 8 cases adjacentes de l ennemi sont revelees.
///       En foret dense (une seule case ouverte) il ne nous repere pas. Bords/coins ont moins
///       de voisins donc moins de chances — voulu.
///
/// Hors de cette initiative a la revelation, les ranged suivent leur comportement normal
/// (RangedTurn) sans jamais re-verifier ces conditions.
/// </summary>
public static class RangedInitiative
{
    /// <param name="data">Fiche de l ennemi (doit etre un ranged).</param>
    /// <param name="ex">Colonne de l ennemi.</param>
    /// <param name="ey">Ligne de l ennemi.</param>
    /// <param name="heroPos">Position grille du heros.</param>
    /// <param name="isRevealed">Teste si la case (x,y) est revelee (hors grille = false).</param>
    public static bool CanSpot(EnemyData data, int ex, int ey, Vector2Int heroPos,
                               Func<int, int, bool> isRevealed)
    {
        if (data == null || isRevealed == null) return false;
        if (data.behavior != EnemyBehaviorType.Ranged) return false;

        int dx = heroPos.x - ex;
        int dy = heroPos.y - ey;
        int manhattan = Mathf.Abs(dx) + Mathf.Abs(dy);
        int chebyshev = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));

        // Condition 1 : dans le losange de perception ET dans la fenetre de tir Chebyshev.
        if (manhattan > data.perceptionRadius) return false;
        if (chebyshev < data.preferredMinDistance - 1) return false;
        if (chebyshev > data.attackRange) return false;

        // Condition 2 : au moins N des 8 voisins reveles.
        int need = Mathf.Clamp(data.revealedNeighborsRequired, 1, 8);
        int revealed = 0;
        for (int ox = -1; ox <= 1; ox++)
            for (int oy = -1; oy <= 1; oy++)
            {
                if (ox == 0 && oy == 0) continue;
                if (isRevealed(ex + ox, ey + oy)) revealed++;
            }
        return revealed >= need;
    }
}