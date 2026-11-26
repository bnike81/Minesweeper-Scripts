using UnityEngine;

/// <summary>
/// StageCaveView — vue légère d une case de biome Grotte (étape 7).
///
/// Même esprit que l habillage de côte : pas de réutilisation de
/// UndergroundCellView (trop couplée à UndergroundGrid / CaveLayout). On rend
/// directement :
///   - MUR (TerrainType.MurGrotte)  → sprite autotilé (StageCaveWalls), toujours
///     visible : c est le contour infranchissable de la grotte.
///   - SOL caché (Sol non révélé)   → hiddenRock (comme un arbre de surface :
///     révélable, et franchissable au saut — sous-étape suivante).
///   - SOL révélé                   → sol de grotte (GroundVariantSystem) + chiffre
///     du démineur si des ennemis sont adjacents.
///
/// Les cases Vide n ont PAS de vue (StageVisuals les ignore) : elles découpent la
/// grille. L apparition des ennemis passe par le « placer » de StageVisuals, comme
/// les pavés (un seul chemin d apparition, protégé contre les doublons).
/// </summary>
public class StageCaveView : MonoBehaviour
{
    private Cell _cell;
    private CaveSpriteSet _sprites;
    private ArenaGrid _grid;
    private bool _isWall;

    private SpriteRenderer _bg;
    private SpriteRenderer _num;

    public void Setup(Cell cell, CaveSpriteSet sprites, ArenaGrid grid)
    {
        _cell = cell;
        _sprites = sprites;
        _grid = grid;
        _isWall = cell != null && cell.Terrain == TerrainType.MurGrotte;

        _bg = CreateRenderer("Grid", 0);
        _num = CreateRenderer("CellContent", 8);

        Refresh();
    }

    private SpriteRenderer CreateRenderer(string layer, int order)
    {
        var go = new GameObject(name + "_" + layer);
        go.transform.SetParent(transform, false);
        go.transform.localPosition = Vector3.zero;
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sortingLayerName = layer;
        sr.sortingOrder = order;
        return sr;
    }

    public void Refresh()
    {
        if (_bg == null || _cell == null) return;

        // Mur : contour autotilé, toujours visible.
        if (_isWall)
        {
            _bg.sprite = StageCaveWalls.WallSprite(_cell.X, _cell.Y, IsFloor, _sprites);
            if (_num != null) _num.sprite = null;
            return;
        }

        // Sol caché → roche de couverture.
        if (!_cell.IsRevealed)
        {
            _bg.sprite = _sprites != null ? (_sprites.hiddenRock ?? _sprites.wallFull) : null;
            if (_num != null) _num.sprite = null;
            return;
        }

        // Sol révélé → sol de grotte (variantes) + chiffre éventuel.
        var gvs = GroundVariantSystem.Instance;
        Sprite ground = gvs != null
            ? gvs.GetCaveGroundSprite(_cell.X, _cell.Y, _grid.Width, _grid.Height)
            : null;
        _bg.sprite = ground ?? (_sprites != null ? _sprites.floor : null);

        if (_num != null)
        {
            if (_cell.IsNumber && _cell.AdjacentDangerCount > 0 && _sprites != null)
                _num.sprite = _sprites.GetNumberSprite(_cell.AdjacentDangerCount);
            else
                _num.sprite = null;
        }
    }

    /// <summary>Sol de grotte = case marchable (Sol). Hors grille, Mur et Vide = pas de sol.</summary>
    private bool IsFloor(int x, int y)
    {
        var c = _grid != null ? _grid.GetCell(x, y) : null;
        return c != null && !c.IsObstacle;
    }
}