using System;
using UnityEngine;

/// <summary>
/// TreeLayerResolver — calcul partagé des couches d arbres (tronc / canopée / cime
/// / buisson) d une colonne, extrait de MainGrid.RefreshTreeColumn.
///
/// POURQUOI un helper : la même logique sert dans l aventure (MainGrid, sur la
/// grille de GridManager) et dans l arène (StageVisuals, sur l ArenaGrid). On ne
/// la duplique pas : les deux appellent cette classe, sur un IGridContext.
///
/// RÈGLE (inchangée depuis l aventure) : un arbre caché choisit sa couche selon
/// que les cases du dessus et du dessous sont révélées (l eau de côte compte comme
/// révélée pour que le tronc apparaisse au bord de mer) :
///   dessous ET dessus révélés → Buisson
///   dessous révélé            → Trunk (tronc)
///   dessus révélé             → Cime
///   sinon                     → Canopy (canopée)
/// Les palmiers (plage) suivent la même règle via la même interface ITreeLayer.
/// </summary>
public static class TreeLayerResolver
{
    /// <summary>Couche d arbre selon l état révélé des voisins verticaux.</summary>
    public static ForestCellView.TreeLayerType Resolve(bool belowRevealed, bool aboveRevealed)
    {
        if (belowRevealed && aboveRevealed) return ForestCellView.TreeLayerType.Buisson;
        if (belowRevealed) return ForestCellView.TreeLayerType.Trunk;
        if (aboveRevealed) return ForestCellView.TreeLayerType.Cime;
        return ForestCellView.TreeLayerType.Canopy;
    }

    /// <summary>
    /// Rafraîchit toutes les couches d arbres de la colonne x sur la grille donnée.
    /// getTree(x,y) fournit la vue ITreeLayer de la case (null si pas d arbre/vue).
    /// </summary>
    public static void RefreshColumn(IGridContext grid, int x, Func<int, int, ITreeLayer> getTree)
    {
        if (grid == null || getTree == null) return;

        int h = grid.Height;
        for (int y = 0; y < h; y++)
        {
            var cell = grid.GetCell(x, y);
            if (cell == null) continue;
            if (cell.IsRevealed) continue;      // révélée = plus d arbre
            if (cell.IsCoastWater) continue;     // eau = pas d arbre

            // Biomes à arbres : Forêt, Plage (palmiers) et Forêt de Sapin.
            if (!IsTreeBiome(cell.Biome)) continue;

            // Voisins verticaux. L eau de côte compte comme « révélée ».
            var below = (y > 0) ? grid.GetCell(x, y - 1) : null;
            var above = (y < h - 1) ? grid.GetCell(x, y + 1) : null;
            bool belowRevealed = (y == 0) || below == null || below.IsRevealed || below.IsCoastWater;
            bool aboveRevealed = (y >= h - 1) || above == null || above.IsRevealed || above.IsCoastWater;

            var type = Resolve(belowRevealed, aboveRevealed);

            var tree = getTree(x, y);
            if (tree == null) continue;
            tree.SetTreeLayer(type);

            // Transition de canopée entre forêt et plage (arbre ↔ palmier côte à côte).
            if (type == ForestCellView.TreeLayerType.Canopy)
            {
                // Transition de canopée quand le voisin vertical caché est un arbre d un
                // AUTRE biome (forêt↔plage, sapin↔forêt, sapin↔plage).
                bool otherAbove = above != null && !above.IsRevealed
                    && IsTreeBiome(above.Biome) && above.Biome != cell.Biome;
                bool otherBelow = below != null && !below.IsRevealed
                    && IsTreeBiome(below.Biome) && below.Biome != cell.Biome;

                if (otherAbove) tree.SetCanopyTransition(true, isAbove: true);
                else if (otherBelow) tree.SetCanopyTransition(true, isAbove: false);
                else tree.SetCanopyTransition(false, false);
            }
        }
    }

    /// <summary>Biomes dont les cases cachées portent un arbre / palmier / sapin.</summary>
    private static bool IsTreeBiome(BiomeType b) =>
        b == BiomeType.Forest || b == BiomeType.Beach || b == BiomeType.FirForest;
}
