using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// CoastAutotiler — habillage de côte pour de l EAU PEINTE en forme libre
/// (étape 6). Pour chaque case d eau, déduit le type de tuile côtière
/// (pleine mer, bord, coin convexe, coin concave) à partir de ses 8 voisines.
///
/// DIFFÉRENCE avec CoastLayout : CoastLayout trace une côte le long d UN bord de
/// grille avec un profil de profondeur. Ici l eau peut avoir n importe quelle
/// forme, donc on classe par voisinage (vrai autotiler 13 tuiles).
///
/// HORS GRILLE = PLEINE MER : une case d eau au bord de la grille n a pas de
/// rivage vers l extérieur ; le visuel s arrête simplement au bord. Le rivage
/// n apparaît que là où l eau touche de la TERRE peinte.
///
/// LIMITES (jeu de 13 tuiles) : impossible de tuiler proprement un canal d eau
/// d UNE case de large (terre sur deux côtés opposés), une pointe de terre
/// entourée d eau sur 3 côtés, ou une case entourée de terre en diagonale des
/// deux côtés. Ces cases retombent sur « pleine mer » et sont signalées
/// (problems) pour que l auteur corrige la forme.
///
/// CONVENTION (déduite de CoastLayout) :
///   terre au Nord            → EdgeS      terre à l Est  → EdgeW
///   terre au Sud             → EdgeN      terre à l Ouest→ EdgeE
///   terre à l Est + au Sud   → CornerSW   Est + Nord     → CornerNW
///   terre à l Ouest + au Sud → CornerSE   Ouest + Nord   → CornerNE
///   coins concaves (terre sur une seule diagonale, cardinaux en eau), miroir E/O :
///   terre NE → InnerNW   NO → InnerNE   SE → InnerSW   SO → InnerSE
/// </summary>
public static class CoastAutotiler
{
    /// <summary>
    /// Classe toutes les cases d eau. isWaterInGrid(x,y) : vrai si la case (dans la
    /// grille) est de l eau. problems reçoit les cases non tuilables proprement.
    /// </summary>
    public static CoastCellType[,] Build(int width, int height,
        Func<int, int, bool> isWaterInGrid, List<Vector2Int> problems)
    {
        var types = new CoastCellType[width, height];

        // Hors grille = pleine mer → pas de rivage artificiel au bord.
        bool Water(int x, int y)
            => (x < 0 || x >= width || y < 0 || y >= height) || isWaterInGrid(x, y);

        for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
            {
                if (!isWaterInGrid(x, y)) { types[x, y] = CoastCellType.None; continue; }

                // true = TERRE (voisin non-eau). y+1 = Nord, y-1 = Sud.
                bool lN = !Water(x, y + 1), lS = !Water(x, y - 1);
                bool lE = !Water(x + 1, y), lW = !Water(x - 1, y);
                bool lNE = !Water(x + 1, y + 1), lNW = !Water(x - 1, y + 1);
                bool lSE = !Water(x + 1, y - 1), lSW = !Water(x - 1, y - 1);

                types[x, y] = Classify(lN, lS, lE, lW, lNE, lNW, lSE, lSW,
                    out bool tileable);

                if (!tileable) problems?.Add(new Vector2Int(x, y));
            }

        return types;
    }

    private static CoastCellType Classify(
        bool lN, bool lS, bool lE, bool lW,
        bool lNE, bool lNW, bool lSE, bool lSW, out bool tileable)
    {
        tileable = true;
        int card = (lN ? 1 : 0) + (lS ? 1 : 0) + (lE ? 1 : 0) + (lW ? 1 : 0);

        // --- Aucun bord cardinal : pleine mer, ou coin concave si une diagonale est terre
        if (card == 0)
        {
            int diag = (lNE ? 1 : 0) + (lNW ? 1 : 0) + (lSE ? 1 : 0) + (lSW ? 1 : 0);
            if (diag == 0) return CoastCellType.Water;
            if (diag == 1)
            {
                // Coin concave : terre sur une seule diagonale. Orientation du
                // sprite = miroir Est/Ouest de la diagonale terre (confirmé à
                // l écran + indice de CoastLayout : terre au SE → InnerSW).
                if (lNE) return CoastCellType.InnerNW;
                if (lNW) return CoastCellType.InnerNE;
                if (lSE) return CoastCellType.InnerSW;
                return CoastCellType.InnerSE; // lSW
            }
            // Plusieurs diagonales terre : non représentable proprement.
            tileable = false;
            return CoastCellType.Water;
        }

        // --- Un seul bord : Edge
        if (card == 1)
        {
            if (lN) return CoastCellType.EdgeS;
            if (lS) return CoastCellType.EdgeN;
            if (lE) return CoastCellType.EdgeW;
            return CoastCellType.EdgeE; // lW
        }

        // --- Deux bords : coin convexe si adjacents, sinon canal (non tuilable)
        if (card == 2)
        {
            if (lE && lS) return CoastCellType.CornerSW;
            if (lE && lN) return CoastCellType.CornerNW;
            if (lW && lS) return CoastCellType.CornerSE;
            if (lW && lN) return CoastCellType.CornerNE;
            // lN&&lS ou lE&&lW : canal d une case de large → impossible à tuiler
            tileable = false;
            return CoastCellType.Water;
        }

        // --- Trois bords ou plus : pointe de terre → non tuilable
        tileable = false;
        return CoastCellType.Water;
    }
}