using UnityEngine;
using System.Collections.Generic;
using UnityEngine.InputSystem;

/// <summary>
/// HeroAimingOverlay — Overlay de visée des armes à distance (arc / javelot).
///
/// Affiche autour du héros les cases À PORTÉE (distance MANHATTAN = losange, pour garder le
/// point faible des tirs en diagonale) en BLANC semi-transparent, et la case SURVOLÉE plus
/// opaque (la cible). Purement visuel.
///
/// AUTO-DÉSACTIVATION : dès que le héros se DÉPLACE, l'overlay se désactive tout seul
/// (HeroCombat.AimOverlayEnabled = false) ; on RE-CLIQUE sur le héros pour le réactiver une
/// fois arrivé. L'overlay est verrouillé au centre de la case (il ne suit pas les anims).
///
/// Basculé par un CLIC SUR LE HÉROS (HeroController -> HeroCombat.ToggleAimOverlay), arc/javelot
/// UNIQUEMENT, état mémorisé. Terrain visable : pas de montagne, pas de mur de cave ; mer, arbres
/// et cases cachées incluses. Unifié aventure + arène via ActiveGrid.Current.
///
/// SETUP : attacher ce composant sur le GameObject du Héros (le même que HeroCombat).
/// </summary>
public class HeroAimingOverlay : MonoBehaviour
{
    [Header("Visuel")]
    [Tooltip("Couleur du radius de visée.")]
    [SerializeField] private Color _color = Color.white;
    [Tooltip("Opacité des cases à portée.")]
    [SerializeField, Range(0f, 1f)] private float _alpha = 0.22f;
    [Tooltip("Opacité de la case survolée (cible).")]
    [SerializeField, Range(0f, 1f)] private float _hoverAlpha = 0.55f;

    private Transform _container;
    private readonly List<GameObject> _quads = new List<GameObject>();
    private static Sprite _sharedSprite;

    private bool _shown;
    private Vector2Int _lastHero = new Vector2Int(int.MinValue, int.MinValue);
    private Vector2Int _lastHover = new Vector2Int(int.MinValue, int.MinValue);
    private int _lastRange = -1;

    private void Update()
    {
        var hc = HeroCombat.Instance;
        var hero = HeroController.Instance;

        // Dès que le héros se DÉPLACE, on désactive l'overlay (re-clic sur le héros pour réactiver).
        if (hc != null && hero != null && hc.AimOverlayEnabled && hero.IsMoving)
            hc.DisableAimOverlay();

        bool shouldShow = hc != null && hc.IsRangedEquipped && hc.AimOverlayEnabled
                          && hc.Category == HeroCombat.SelectionCategory.Weapons;
        if (!shouldShow) { if (_shown) Hide(); return; }

        var grid = ActiveGrid.Current;
        if (grid == null || hero == null) { if (_shown) Hide(); return; }

        Vector2Int heroCell = hero.GridPosition;
        int range = hc.CurrentWeaponRange;
        Vector2Int hover = HoveredCell(grid);

        // Ne RECONSTRUIRE le losange que si la case du héros, la portée ou le survol changent.
        // (Le suivi fluide du déplacement se fait dans LateUpdate, sans reconstruire.)
        if (!_shown || heroCell != _lastHero || hover != _lastHover || range != _lastRange)
        {
            Rebuild(grid, heroCell, range, hover);
            _lastHero = heroCell; _lastHover = hover; _lastRange = range; _shown = true;
        }
    }

    private void LateUpdate()
    {
        if (!_shown || _container == null) return;
        var grid = ActiveGrid.Current;
        var hero = HeroController.Instance;
        if (grid == null || hero == null) return;

        // Toujours verrouillé au centre de la case (l'overlay ne suit pas les anims ;
        // il se désactive au déplacement — géré dans Update).
        Vector3 center = grid.GridToWorld(hero.GridPosition.x, hero.GridPosition.y);
        center.z = -0.05f;
        _container.position = center;
    }

    private Vector2Int HoveredCell(IGridContext grid)
    {
        var mouse = Mouse.current;
        var cam = Camera.main;
        if (mouse == null || cam == null) return new Vector2Int(int.MinValue, int.MinValue);
        var sp = mouse.position.ReadValue();
        float camZ = Mathf.Abs(cam.transform.position.z);
        var wp = cam.ScreenToWorldPoint(new Vector3(sp.x, sp.y, camZ));
        return grid.WorldToGrid(wp);
    }

    private void Rebuild(IGridContext grid, Vector2Int hero, int range, Vector2Int hover)
    {
        EnsureContainer();
        ClearQuads();
        EnsureSprite();

        Color baseCol = _color; baseCol.a = _alpha;
        Color hoverCol = _color; hoverCol.a = _hoverAlpha;
        float cellSize = grid.CellStep;
        Vector3 heroWorld = grid.GridToWorld(hero.x, hero.y);

        // Losange MANHATTAN de rayon = portée, héros exclu.
        for (int dx = -range; dx <= range; dx++)
        {
            for (int dy = -range; dy <= range; dy++)
            {
                if (dx == 0 && dy == 0) continue;
                if (Mathf.Abs(dx) + Mathf.Abs(dy) > range) continue; // losange (diagonales plus faibles)

                int cx = hero.x + dx, cy = hero.y + dy;
                if (!grid.IsInBounds(cx, cy)) continue;
                if (!IsTargetable(grid, cx, cy)) continue;

                bool isHover = (cx == hover.x && cy == hover.y);

                // Offset LOCAL exact (robuste à l'espacement de la grille), relatif à la case du héros.
                Vector3 off = grid.GridToWorld(cx, cy) - heroWorld;
                off.z = 0f;

                var go = new GameObject("AimOverlay");
                go.transform.SetParent(_container, false);
                go.transform.localPosition = off;
                go.transform.localScale = new Vector3(cellSize, cellSize, 1f);

                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = _sharedSprite;
                sr.color = isHover ? hoverCol : baseCol;
                sr.sortingLayerName = "CellContent";
                sr.sortingOrder = 6;

                _quads.Add(go);
            }
        }

        // Placer le conteneur immédiatement au centre de la case (évite un flash).
        Vector3 c = heroWorld; c.z = -0.05f;
        _container.position = c;
    }

    /// <summary>Terrain visable = mêmes règles que le tir : pas de montagne, pas de mur de
    /// cave. Mer, arbres et cases cachées sont visables (donc affichés).</summary>
    private bool IsTargetable(IGridContext grid, int x, int y)
    {
        var cell = grid.GetCell(x, y);
        if (cell == null) return false;
        if (cell.IsMountainReserved) return false;
        if (grid is UndergroundGrid ug && !ug.IsFloor(x, y)) return false;
        return true;
    }

    private void EnsureContainer()
    {
        if (_container != null) return;
        var go = new GameObject("AimOverlayContainer");
        _container = go.transform;
    }

    private static void EnsureSprite()
    {
        if (_sharedSprite != null) return;
        var tex = new Texture2D(4, 4);
        var px = new Color[16];
        for (int i = 0; i < 16; i++) px[i] = Color.white;
        tex.SetPixels(px);
        tex.Apply();
        _sharedSprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
    }

    private void ClearQuads()
    {
        for (int i = _quads.Count - 1; i >= 0; i--)
            if (_quads[i] != null) Destroy(_quads[i]);
        _quads.Clear();
    }

    private void Hide()
    {
        ClearQuads();
        if (_container != null) { Destroy(_container.gameObject); _container = null; }
        _shown = false;
        _lastHero = new Vector2Int(int.MinValue, int.MinValue);
        _lastHover = new Vector2Int(int.MinValue, int.MinValue);
        _lastRange = -1;
    }

    private void OnDisable() { Hide(); }
}