using UnityEngine;

/// <summary>
/// GridGeometry — formule UNIQUE de positionnement des cases, partagée par toutes
/// les grilles du jeu (surface, sous-sol, arène) et par les vues.
///
/// POURQUOI : avant, chaque grille calculait la position monde d une case à sa
/// façon. L aventure (GridManager / MainGrid) utilisait un calcul entier en pixels
/// (pixel-perfect), l arène multipliait par un pas continu (1.05) et recentrait la
/// grille avec un offset. Résultat : une même case (gx,gy) ne tombait pas au même
/// endroit selon le mode, et des systèmes qui posent au sol sans offset (butin,
/// pièges, objets) se retrouvaient décalés par rapport au centre de la case.
///
/// Cette classe porte la formule de l aventure — la référence — pour que tout le
/// monde calcule exactement pareil. Une case (gx,gy) est au même endroit du monde
/// en aventure et en arène, donc un segment d arène déposé dans l aventure tombe
/// juste, et il n y a plus de décalage possible.
///
/// FORMULE (identique à l ancienne GridManager.GridToWorld) :
///   stepPixels = round((cellSize + cellSpacing) × 16)   // pas arrondi au pixel
///   monde      = (gx × stepPixels) / 16                  // origine (0,0)
/// Avec cellSize=1, cellSpacing=0 → pas de 16 px → la case (gx,gy) est sur (gx,gy).
///
/// Il n y a PAS d offset de centrage ici : l origine est toujours (0,0), comme
/// l aventure. En arène, c est la CAMÉRA qu on centre sur la grille, pas la grille
/// qu on décale — ce qui évite toute la famille de bugs de décalage.
/// </summary>
public static class GridGeometry
{
    /// <summary>Pas de la grille en pixels entiers (16 px = 1 unité monde).</summary>
    public static int StepPixels(float cellSize, float cellSpacing)
    {
        return Mathf.RoundToInt((cellSize + cellSpacing) * 16f);
    }

    /// <summary>Distance monde entre deux cases voisines, arrondie au pixel.</summary>
    public static float Step(float cellSize, float cellSpacing)
    {
        return StepPixels(cellSize, cellSpacing) / 16f;
    }

    /// <summary>Position monde du centre de la case (gx,gy). Origine (0,0).</summary>
    public static Vector3 CellToWorld(int gx, int gy, float cellSize, float cellSpacing, float z = 0f)
    {
        int stepPixels = StepPixels(cellSize, cellSpacing);
        return new Vector3((gx * stepPixels) / 16f, (gy * stepPixels) / 16f, z);
    }

    /// <summary>Coordonnées grille de la position monde. Origine (0,0).</summary>
    public static Vector2Int WorldToCell(Vector3 worldPos, float cellSize, float cellSpacing)
    {
        float step = Step(cellSize, cellSpacing);
        if (step <= 0f) step = 1f;
        return new Vector2Int(
            Mathf.RoundToInt(worldPos.x / step),
            Mathf.RoundToInt(worldPos.y / step));
    }
}