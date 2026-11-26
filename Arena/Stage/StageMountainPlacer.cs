using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// StageMountainPlacer — pose les vraies pièces d un MountainConfig sur la grille
/// d arène, à l emplacement du tampon (étape 8).
///
/// Chaque pièce est un sprite haut (1 case de large, h cases de haut) : on le
/// DÉCOUPE en tranches de 1 case (comme MountainBuilder de l aventure) et on pose
/// chaque tranche sur sa case, via GridToWorld. Les pièces/tranches qui dépassent
/// de la grille stage sont DÉCOUPÉES (elles disparaissent) : on ne garde que le
/// segment à l intérieur. Aucune dépendance au code montagne de l aventure.
/// </summary>
public static class StageMountainPlacer
{
    private static readonly Dictionary<(Texture2D, int, int), Sprite> _sliceCache
        = new Dictionary<(Texture2D, int, int), Sprite>();

    public static void ClearCache() => _sliceCache.Clear();

    /// <summary>
    /// Instancie les pièces d un MountainConfig tamponné en (anchor) sur la grille.
    /// Les GameObjects créés sont ajoutés à <paramref name="spawned"/> pour le Clear.
    /// </summary>
    public static void Place(MountainConfig cfg, Vector2Int anchor, MountainSprites sprites,
                             ArenaGrid grid, Transform parent, float visualSize,
                             string sortingLayer, int sortingOrder, List<GameObject> spawned)
    {
        if (cfg == null || sprites == null || grid == null || cfg.pieces == null) return;

        foreach (var p in cfg.pieces)
        {
            var full = sprites.Get(p.type);
            if (full == null) continue;

            int h = Mathf.Max(1, MountainPieceData.GetHeight(p.type));
            for (int dy = 0; dy < h; dy++)
            {
                int gx = anchor.x + p.x;
                int gy = anchor.y + p.y + dy;

                // Découpe à la grille : ce qui dépasse du stage disparaît (on ne garde
                // que le segment à l intérieur, comme l empreinte qui bloque).
                if (gx < 0 || gy < 0 || gx >= grid.Width || gy >= grid.Height) continue;

                var slice = (h <= 1) ? full : Slice(full, dy, h);
                if (slice == null) continue;

                var go = new GameObject($"Mtn_{p.type}_{gx}_{gy}");
                if (parent != null) go.transform.SetParent(parent, false);
                go.transform.position = grid.GridToWorld(gx, gy, 0f);

                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = slice;
                sr.sortingLayerName = sortingLayer;
                // Les cases basses (proches caméra) passent devant les hautes.
                sr.sortingOrder = sortingOrder + (grid.Height - gy);

                if (slice.bounds.size.x > 0f && slice.bounds.size.y > 0f)
                    go.transform.localScale = new Vector3(
                        visualSize / slice.bounds.size.x,
                        visualSize / slice.bounds.size.y, 1f);
                else
                    go.transform.localScale = new Vector3(visualSize, visualSize, 1f);

                spawned?.Add(go);
            }
        }
    }

    /// <summary>Tranche dy (0 = bas) d un sprite haut de h cases.</summary>
    private static Sprite Slice(Sprite src, int dy, int h)
    {
        if (src == null) return null;
        if (h <= 1) return src;

        int pixH = Mathf.Max(1, Mathf.RoundToInt(src.pixelsPerUnit));
        int ry = (int)src.rect.y + dy * pixH;
        var key = (src.texture, ry, pixH);
        if (!_sliceCache.TryGetValue(key, out var slice))
        {
            var rect = new Rect(src.rect.x, ry, src.rect.width, pixH);
            slice = Sprite.Create(src.texture, rect, new Vector2(0.5f, 0.5f), src.pixelsPerUnit);
            _sliceCache[key] = slice;
        }
        return slice;
    }
}