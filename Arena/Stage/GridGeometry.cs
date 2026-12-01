using UnityEngine;

/// <summary>
/// GridGeometry — formule UNIQUE de positionnement des cases, partagée par toutes
/// les grilles du jeu (surface, sous-sol, intérieur, plateau, arène) et par les vues.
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
/// FORMULE :
///   stepPixels = round((cellSize + cellSpacing) × 16)   // pas arrondi au pixel
///   monde      = (gx × stepPixels) / 16                  // origine (0,0)
///
/// Il n y a PAS d offset de centrage ici : l origine est toujours (0,0), comme
/// l aventure. En arène, c est la CAMÉRA qu on centre sur la grille, pas la grille
/// qu on décale — ce qui évite toute la famille de bugs de décalage.
///
/// ═══ MÉTRIQUES CANONIQUES (chantier ②, phase 2a) ═══
///
/// Les constantes CellSize / CellSpacing ci-dessous sont la SOURCE DE VÉRITÉ
/// UNIQUE des dimensions de case du projet. Toutes les grilles AUTRES que la
/// surface (UndergroundGrid, IndoorTilemapGrid, HighGrid) les lisent ici.
///
/// AVANT ce chantier, ces grilles lisaient GridManager.Instance — la grille de
/// SURFACE — pour connaître leur propre espacement, avec un repli codé en dur :
///
///     _cellStep   = GridManager.Instance?.CellStep   ?? 1.063f;   // ← 8 fois
///     CellSpacing => GridManager.Instance?.CellSpacing ?? 0.05f;
///
/// Deux problèmes :
///   1. Une grotte n a pas à dépendre de la grille d aventure pour savoir quelle
///      taille font ses propres cases. Si la surface est absente (arène, scène de
///      test, build sans MainGrid), le repli s applique silencieusement.
///   2. Le repli 1.063f était FAUX. Le vrai pas est 1 + 0.0625 = 1.0625, soit
///      17 px pile. Or 1.063 × 16 = 17.008 px → non alignable au pixel, donc ce
///      repli cassait exactement le pixel-perfect que cette classe garantit.
///      Le repli 0.05f pour l espacement ne correspondait à aucune valeur réelle
///      du projet (la vraie est 0.0625).
///
/// SI TU CHANGES L ESPACEMENT : change-le ICI, puis aligne le champ _cellSpacing
/// de GridManager dans l Inspector de la scène Core sur la même valeur.
/// GridManager garde ses champs réglables (la surface reste la grille « maîtresse »
/// et peut être ajustée en jeu), mais plus aucune autre grille ne va les lire.
/// </summary>
public static class GridGeometry
{
    // =========================================================================
    // MÉTRIQUES CANONIQUES DU PROJET
    // =========================================================================

    /// <summary>Côté d une case, en unités monde (1 unité = 16 px).</summary>
    public const float CellSize = 1f;

    /// <summary>
    /// Espacement entre deux cases, en unités monde. 0.0625 = 1 px sur 16.
    /// Avec CellSize = 1, le pas vaut donc 17 px pile.
    /// </summary>
    public const float CellSpacing = 0.0625f;

    /// <summary>Pas canonique entre deux cases voisines, arrondi au pixel (1.0625).</summary>
    public static float CellStep => Step(CellSize, CellSpacing);

    /// <summary>Pas canonique en pixels entiers (17).</summary>
    public static int CellStepPixels => StepPixels(CellSize, CellSpacing);

    /// <summary>
    /// Position monde du centre de la case (gx,gy) avec les métriques canoniques.
    /// Raccourci pour les grilles qui ne portent pas leurs propres champs réglables.
    /// </summary>
    public static Vector3 CellToWorld(int gx, int gy, float z = 0f)
    {
        return CellToWorld(gx, gy, CellSize, CellSpacing, z);
    }

    /// <summary>
    /// Coordonnées grille d une position monde avec les métriques canoniques.
    /// </summary>
    public static Vector2Int WorldToCell(Vector3 worldPos)
    {
        return WorldToCell(worldPos, CellSize, CellSpacing);
    }

    // =========================================================================
    // FORMULE PARAMÉTRABLE (utilisée par GridManager et ArenaGrid, qui portent
    // leurs propres champs réglables dans l Inspector)
    // =========================================================================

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
