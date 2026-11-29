using UnityEngine;
using System.Collections.Generic;
using UnityEngine.InputSystem;

/// <summary>
/// HeroDeployOverlay - Overlay de POSE des objets deposables (piege a loup, fumigene).
///
/// Affiche autour du heros les cases ou l'on peut poser/lancer l'objet SELECTIONNE, dans une
/// COULEUR PROPRE a l'objet (distincte de l'overlay de tir blanc). La case survolee est plus
/// opaque (la cible de pose). Purement visuel.
///
///   - Mode Adjacent (piege) : les 8 cases adjacentes praticables.
///   - Mode Thrown (fumigene) : losange Manhattan de rayon = portee.
///
/// Auto-affiche tant que la categorie OBJETS est active et qu'on n'a pas encore pose ce tour
/// (HeroCombat.DeployOverlayActive). Masque pendant le deplacement. Unifie aventure + arene.
///
/// SETUP : attacher ce composant sur le GameObject du Heros (le meme que HeroCombat).
/// </summary>
public class HeroDeployOverlay : MonoBehaviour
{
    [Header("Visuel")]
    [Tooltip("Opacite des cases de pose.")]
    [SerializeField, Range(0f, 1f)] private float _alpha = 0.22f;
    [Tooltip("Opacite de la case survolee (cible de pose).")]
    [SerializeField, Range(0f, 1f)] private float _hoverAlpha = 0.55f;

    private Transform _container;
    private readonly List<GameObject> _quads = new List<GameObject>();
    private static Sprite _sharedSprite;

    private bool _shown;
    private bool _announced;

    private void Awake()
    {
        Debug.Log("<color=#FFAA33>[DeployOverlay]</color> composant actif sur " + gameObject.name);
    }

    private Vector2Int _lastHero = new Vector2Int(int.MinValue, int.MinValue);
    private Vector2Int _lastHover = new Vector2Int(int.MinValue, int.MinValue);
    private int _lastRange = -1;
    private int _lastMode = -1;
    private Color _lastColor = Color.clear;

    private void Update()
    {
        var hc = HeroCombat.Instance;
        var hero = HeroController.Instance;

        // Dès que le héros se DÉPLACE, on désactive l'overlay (re-clic sur le héros pour réactiver).
        if (hc != null && hero != null && hc.DeployOverlayEnabled && hero.IsMoving)
            hc.DisableDeployOverlay();

        bool shouldShow = hc != null && hero != null && hc.DeployOverlayActive && !hero.IsMoving;
        if (!shouldShow) { if (_shown) Hide(); _announced = false; return; }

        var grid = ActiveGrid.Current;
        if (grid == null) { if (_shown) Hide(); return; }

        Vector2Int heroCell = hero.GridPosition;
        int range = hc.CurrentDeployMode == HeroCombat.DeployPlaceMode.Adjacent ? 1 : hc.CurrentDeployRange;
        int mode = (int)hc.CurrentDeployMode;
        Color col = hc.DeployOverlayColor;
        Vector2Int hover = HoveredCell(grid);

        if (!_shown || heroCell != _lastHero || hover != _lastHover
            || range != _lastRange || mode != _lastMode || col != _lastColor)
        {
            Rebuild(grid, heroCell, range, mode, col, hover);
            _lastHero = heroCell; _lastHover = hover; _lastRange = range;
            _lastMode = mode; _lastColor = col; _shown = true;
            if (!_announced)
            {
                Debug.Log("<color=#FFAA33>[DeployOverlay]</color> actif en categorie Objets - "
                          + _quads.Count + " case(s) de pose valides autour du heros"
                          + (_quads.Count == 0 ? " (aucun sol revele adjacent ?)" : ""));
                _announced = true;
            }
        }
    }

    private void LateUpdate()
    {
        if (!_shown || _container == null) return;
        var grid = ActiveGrid.Current;
        var hero = HeroController.Instance;
        if (grid == null || hero == null) return;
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

    private void Rebuild(IGridContext grid, Vector2Int hero, int range, int mode, Color col, Vector2Int hover)
    {
        EnsureContainer();
        ClearQuads();
        EnsureSprite();

        Color baseCol = col; baseCol.a = _alpha;
        Color hoverCol = col; hoverCol.a = _hoverAlpha;
        float cellSize = grid.CellStep;
        Vector3 heroWorld = grid.GridToWorld(hero.x, hero.y);

        bool adjacent = mode == (int)HeroCombat.DeployPlaceMode.Adjacent;

        for (int dx = -range; dx <= range; dx++)
        {
            for (int dy = -range; dy <= range; dy++)
            {
                if (dx == 0 && dy == 0) continue;
                if (adjacent)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) > 1) continue; // 8 voisines
                }
                else
                {
                    if (Mathf.Abs(dx) + Mathf.Abs(dy) > range) continue; // losange Manhattan
                }

                int cx = hero.x + dx, cy = hero.y + dy;
                if (!grid.IsInBounds(cx, cy)) continue;
                if (!IsDeployableCell(grid, cx, cy)) continue;

                bool isHover = (cx == hover.x && cy == hover.y);

                Vector3 off = grid.GridToWorld(cx, cy) - heroWorld;
                off.z = 0f;

                var go = new GameObject("DeployOverlay");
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

        Vector3 c = heroWorld; c.z = -0.05f;
        _container.position = c;
    }

    /// <summary>Case deposable = revelee, praticable (pas montagne, pas mer, pas mur de cave).</summary>
    private bool IsDeployableCell(IGridContext grid, int x, int y)
    {
        var cell = grid.GetCell(x, y);
        if (cell == null) return false;
        if (!cell.IsRevealed) return false;
        if (cell.IsMountainReserved) return false;
        if (grid is UndergroundGrid ug && !ug.IsFloor(x, y)) return false;
        // Mode Thrown (fumigene) : mer + ennemi autorises ; mode Adjacent (piege) : exclus.
        var hc = HeroCombat.Instance;
        bool thrown = hc != null && hc.CurrentDeployMode == HeroCombat.DeployPlaceMode.Thrown;
        if (!thrown)
        {
            if (cell.IsCoastWater) return false;
            if (HeroCombat.CellHasEnemy(grid, x, y)) return false;
        }
        return true;
    }

    private void EnsureContainer()
    {
        if (_container != null) return;
        var go = new GameObject("DeployOverlayContainer");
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
        _lastRange = -1; _lastMode = -1; _lastColor = Color.clear;
    }

    private void OnDisable() { Hide(); }
}