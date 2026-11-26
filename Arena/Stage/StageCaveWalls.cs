using System;
using UnityEngine;

/// <summary>
/// StageCaveWalls — choix du sprite d un MUR de grotte peint, par bitmask du SOL
/// autour (étape 7). Reprend EXACTEMENT la convention de CaveAutoTiler de
/// l aventure, mais alimenté par une carte de sol peinte (prédicat isFloor) au
/// lieu d une CaveLayout procédurale. Pas de portails.
///
/// CONVENTION (CaveSpriteSet) : le sprite est nommé à l OPPOSÉ du sol.
///   sol au Sud du mur          → edgeN        (bord nord du sol)
///   sol sur 2 côtés adjacents   → inner (coin concave)   ex. sol S+E → innerNW
///   sol sur 1 diagonale seule   → corner (coin convexe)  ex. sol SE  → cornerNW
///   aucun sol autour            → wallFull (roche profonde)
///
/// isFloor(x,y) : vrai si la case (dans la grille) est du SOL de grotte
/// (marchable). Hors grille et cases Vide / murs comptent comme « pas de sol ».
/// </summary>
public static class StageCaveWalls
{
    private const int S = 1, E = 2, N = 4, W = 8;

    public static Sprite WallSprite(int x, int y, Func<int, int, bool> isFloor, CaveSpriteSet s)
    {
        if (s == null) return null;

        int c = CardinalMask(x, y, isFloor);
        int d = DiagonalMask(x, y, isFloor);
        if (c == 0 && d == 0) return s.wallFull;

        // ── Edges : sol sur 1 côté cardinal
        if (c == S) return s.edgeN ?? s.wallFull;
        if (c == N) return s.edgeS ?? s.wallFull;
        if (c == E) return s.edgeW ?? s.wallFull;
        if (c == W) return s.edgeE ?? s.wallFull;

        // ── Inners : sol sur 2 côtés cardinaux adjacents (coin concave)
        if (c == (S | E)) return s.innerNW ?? s.wallFull;
        if (c == (S | W)) return s.innerNE ?? s.wallFull;
        if (c == (N | E)) return s.innerSW ?? s.wallFull;
        if (c == (N | W)) return s.innerSE ?? s.wallFull;

        // ── Corners : aucun sol cardinal, sol sur 1 diagonale (coin convexe)
        if (c == 0)
        {
            if ((d & 1) != 0) return s.cornerNW ?? s.wallFull; // sol SE
            if ((d & 2) != 0) return s.cornerSW ?? s.wallFull; // sol NE
            if ((d & 4) != 0) return s.cornerSE ?? s.wallFull; // sol NW
            if ((d & 8) != 0) return s.cornerNE ?? s.wallFull; // sol SW
        }

        // Cas non couvert par le jeu de 13 tuiles (sol sur 2 côtés opposés, 3+
        // côtés…) → roche pleine.
        return s.wallFull;
    }

    private static int CardinalMask(int x, int y, Func<int, int, bool> isFloor)
    {
        int m = 0;
        if (isFloor(x, y - 1)) m |= S;
        if (isFloor(x + 1, y)) m |= E;
        if (isFloor(x, y + 1)) m |= N;
        if (isFloor(x - 1, y)) m |= W;
        return m;
    }

    private static int DiagonalMask(int x, int y, Func<int, int, bool> isFloor)
    {
        int m = 0;
        if (isFloor(x + 1, y - 1)) m |= 1; // SE
        if (isFloor(x + 1, y + 1)) m |= 2; // NE
        if (isFloor(x - 1, y + 1)) m |= 4; // NW
        if (isFloor(x - 1, y - 1)) m |= 8; // SW
        return m;
    }
}