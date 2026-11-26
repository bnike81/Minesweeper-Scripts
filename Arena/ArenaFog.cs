using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// ArenaFog — Brouillard de l arène, transposition arène-locale des deux fogs de
/// l aventure. NE TOUCHE PAS aux fichiers livrés FogOfWar / UndergroundFog :
/// c est une réécriture branchée sur <see cref="ArenaGrid"/> (IGridContext), donc
/// alignée pixel-perfect avec les vues du stage et la côte (même GridToWorld).
///
/// DEUX MODES, choisis automatiquement d après le biome du stage :
///   • Surface (Forest / Beach) — modèle de FogOfWar : un voile par case, dont
///     l opacité dépend de la distance à la case révélée la plus proche (dégradé
///     doux). Piloté par l événement OnCellsRevealed : le voile se lève quand le
///     héros révèle autour de lui.
///   • Grotte (Cave) — modèle d UndergroundFog : vision en rayon autour du héros
///     (distance de Manhattan), 3 niveaux — clair sous le héros / « déjà visité »
///     (atténué, mémoire) / noir plein. Piloté par la position du héros, lue
///     chaque frame (pas d événement « héros a bougé » dans l arène).
///
/// RÉGLAGES : tous dans <see cref="Settings"/>, exposé dans l Inspector de
/// CombatArena (le composant ArenaFog est ajouté au runtime, donc sans réglage
/// propre). Les champs Surface sont IDENTIQUES à FogOfWar (noms, plages, valeurs)
/// et les champs Underground à UndergroundFog : un réglage se transfère tel quel.
///
/// Cases hors grille : aucun overlay (le visuel s arrête au bord, comme la côte).
/// Cases Vide (trous découpés) : aucun overlay non plus.
/// </summary>
public class ArenaFog : MonoBehaviour
{
    public enum Mode { Off, Surface, Cave }

    // =========================================================================
    // Réglages — portés par CombatArena (Inspector), passés à Build().
    // =========================================================================

    [System.Serializable]
    public class Settings
    {
        [Header("Activation")]
        [Tooltip("Interrupteur maître. Décoché = aucun fog, quel que soit le biome.")]
        public bool enableFog = true;
        [Tooltip("Fog des stages Forêt / Plage.")]
        public bool enableSurfaceFog = true;
        [Tooltip("Fog des stages Grotte.")]
        public bool enableUndergroundFog = true;

        [Header("Visuel commun")]
        public string sortingLayer = "CellContent";
        public int sortingOrder = 8;

        [Header("Surface (forêt / plage) — identique à FogOfWar maingrid")]
        public Color surfaceColor = Color.black;
        [Tooltip("Distance max de visibilité autour d une case révélée (au-delà = noir).")]
        [Range(1, 8)] public int visibilityRange = 4;
        [Range(0f, 1f)] public float fogDist1 = 0.12f;
        [Range(0f, 1f)] public float fogDist2 = 0.35f;
        [Range(0f, 1f)] public float fogDist3 = 0.58f;
        [Range(0f, 1f)] public float fogDist4 = 0.78f;
        [Range(0f, 1f)] public float fogFull = 0.92f;
        [Tooltip("Interpoler les opacités entre distances pour un dégradé doux.")]
        public bool smoothFog = true;

        [Header("Underground (grotte) — identique à UndergroundFog")]
        public Color undergroundColor = Color.black;
        [Range(1, 5)] public int visionRadius = 3;
        [Range(0, 3)] public int partialRadius = 1;
        [Range(0.8f, 1f)] public float caveFogFull = 0.95f;
        [Range(0.3f, 0.8f)] public float caveFogVisited = 0.60f;
    }

    // =========================================================================
    // État
    // =========================================================================

    private Settings _s = new Settings();
    private ArenaGrid _grid;
    private Mode _mode = Mode.Off;
    private float _cellVisualSize = 1f;
    private Transform _parent;
    private bool _subscribed = false;

    private readonly Dictionary<(int, int), SpriteRenderer> _overlays = new();
    private readonly HashSet<(int, int)> _visited = new();
    private readonly HashSet<(int, int)> _caveCells = new();
    private Sprite _whiteSprite;
    private Vector2Int _lastHeroCell = new Vector2Int(int.MinValue, int.MinValue);

    public Mode CurrentMode => _mode;

    /// <summary>Couleur active selon le mode (surface vs grotte).</summary>
    private Color ModeColor => _mode == Mode.Cave ? _s.undergroundColor : _s.surfaceColor;

    // =========================================================================
    // Construction — appelée par CombatArena à la fin de BuildStage
    // =========================================================================

    /// <summary>
    /// (Re)construit le fog pour le stage courant. Le mode découle du biome, les
    /// réglages viennent de CombatArena. Fog désactivé (maître ou par biome) → Off.
    /// </summary>
    public void Build(ArenaGrid grid, BiomeType biome, float cellVisualSize,
                      Transform parent, Settings settings)
    {
        Clear();
        if (settings != null) _s = settings;

        if (grid == null || !grid.IsBuilt) { _mode = Mode.Off; return; }

        _grid = grid;
        _cellVisualSize = cellVisualSize > 0f ? cellVisualSize : 1f;
        _parent = parent;

        if (!_s.enableFog) { _mode = Mode.Off; return; }

        Mode wanted = (biome == BiomeType.Cave) ? Mode.Cave : Mode.Surface;
        if (wanted == Mode.Surface && !_s.enableSurfaceFog) { _mode = Mode.Off; return; }
        if (wanted == Mode.Cave && !_s.enableUndergroundFog) { _mode = Mode.Off; return; }

        _mode = wanted;
        EnsureSprite();
        BuildOverlays();

        if (_mode == Mode.Surface)
        {
            Subscribe();
            RefreshSurfaceAll();
        }
        else // Cave
        {
            CollectCaveCells();
            _lastHeroCell = new Vector2Int(int.MinValue, int.MinValue);
            TryUpdateCaveVision(force: true);
        }
    }

    /// <summary>Détruit tous les overlays et remet le fog à l état neutre.</summary>
    public void Clear()
    {
        Unsubscribe();
        foreach (var sr in _overlays.Values)
            if (sr != null) Destroy(sr.gameObject);
        _overlays.Clear();
        _visited.Clear();
        _caveCells.Clear();
        _grid = null;
        _mode = Mode.Off;
    }

    private void OnDestroy() => Unsubscribe();
    private void OnDisable() => Unsubscribe();

    // =========================================================================
    // Overlays
    // =========================================================================

    private void BuildOverlays()
    {
        Color start = new Color(ModeColor.r, ModeColor.g, ModeColor.b, _s.fogFull);
        for (int x = 0; x < _grid.Width; x++)
            for (int y = 0; y < _grid.Height; y++)
            {
                var cell = _grid.GetCell(x, y);
                if (cell == null) continue;
                // Pas de voile sur les trous découpés (Vide) : il n y a rien à cacher.
                if (cell.Terrain == TerrainType.Vide) continue;

                Vector3 pos = _grid.GridToWorld(x, y, -0.05f);
                var go = new GameObject("AF");
                go.transform.position = pos;
                go.transform.localScale = new Vector3(_cellVisualSize, _cellVisualSize, 1f);
                if (_parent != null) go.transform.SetParent(_parent, true);

                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = _whiteSprite;
                sr.sortingLayerName = _s.sortingLayer;
                sr.sortingOrder = _s.sortingOrder;
                sr.color = start;

                _overlays[(x, y)] = sr;
            }
    }

    // =========================================================================
    // MODE SURFACE — voile par distance à la révélation (événementiel)
    // =========================================================================

    private void Subscribe()
    {
        if (_subscribed) return;
        EventBus.Subscribe<OnCellsRevealed>(OnCellsRevealed);
        _subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        EventBus.Unsubscribe<OnCellsRevealed>(OnCellsRevealed);
        _subscribed = false;
    }

    private void OnCellsRevealed(OnCellsRevealed e)
    {
        if (_mode != Mode.Surface) return;
        // Grille d arène petite : un refresh complet reste négligeable et évite
        // toute logique de rayon incrémentale.
        RefreshSurfaceAll();
    }

    private void RefreshSurfaceAll()
    {
        if (_grid == null) return;
        foreach (var kv in _overlays)
            UpdateSurfaceCell(kv.Key.Item1, kv.Key.Item2, kv.Value);
    }

    private void UpdateSurfaceCell(int x, int y, SpriteRenderer sr)
    {
        if (sr == null) return;
        var cell = _grid.GetCell(x, y);

        // Case révélée (sol découvert, mur, eau…) → aucun voile.
        if (cell != null && cell.IsRevealed)
        {
            SetAlpha(sr, 0f);
            return;
        }

        float alpha;
        if (_s.smoothFog)
            alpha = SmoothAlpha(ExactDistToRevealed(x, y));
        else
        {
            int d = MinDistToRevealed(x, y);
            alpha = d switch
            {
                1 => _s.fogDist1,
                2 => _s.fogDist2,
                3 => _s.fogDist3,
                4 => _s.fogDist4,
                _ => _s.fogFull
            };
        }
        SetAlpha(sr, alpha);
    }

    private int MinDistToRevealed(int x, int y)
    {
        for (int d = 1; d <= _s.visibilityRange; d++)
            for (int dx = -d; dx <= d; dx++)
                for (int dy = -d; dy <= d; dy++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) != d) continue;
                    var c = _grid.GetCell(x + dx, y + dy);
                    if (c != null && c.IsRevealed) return d;
                }
        return _s.visibilityRange + 1;
    }

    private float ExactDistToRevealed(int x, int y)
    {
        float minDist = _s.visibilityRange + 1f;
        int r = _s.visibilityRange + 1;
        for (int dx = -r; dx <= r; dx++)
            for (int dy = -r; dy <= r; dy++)
            {
                var c = _grid.GetCell(x + dx, y + dy);
                if (c == null || !c.IsRevealed) continue;
                float d = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
                if (d < minDist) minDist = d;
            }
        return minDist;
    }

    private float SmoothAlpha(float dist)
    {
        float[] keys = { 0f, 1f, 2f, 3f, 4f, 5f };
        float[] values = { 0f, _s.fogDist1, _s.fogDist2, _s.fogDist3, _s.fogDist4, _s.fogFull };
        for (int i = 0; i < keys.Length - 1; i++)
        {
            if (dist >= keys[i] && dist <= keys[i + 1])
            {
                float t = (dist - keys[i]) / (keys[i + 1] - keys[i]);
                t = Mathf.SmoothStep(0f, 1f, t);
                return Mathf.Lerp(values[i], values[i + 1], t);
            }
        }
        return _s.fogFull;
    }

    // =========================================================================
    // MODE GROTTE — vision en rayon autour du héros (suivi par frame)
    // =========================================================================

    private void Update()
    {
        if (_mode != Mode.Cave) return;
        TryUpdateCaveVision(force: false);
    }

    private void TryUpdateCaveVision(bool force)
    {
        var hero = HeroController.Instance;
        if (hero == null || _grid == null) return;

        Vector2Int hc = _grid.WorldToGrid(hero.transform.position);
        if (!force && hc == _lastHeroCell) return;
        _lastHeroCell = hc;
        UpdateCaveVision(hc.x, hc.y);
    }

    /// <summary>Cases de grotte = toutes les cases non-Vide (sol, roche cachée, murs).</summary>
    private void CollectCaveCells()
    {
        _caveCells.Clear();
        for (int x = 0; x < _grid.Width; x++)
            for (int y = 0; y < _grid.Height; y++)
            {
                var cell = _grid.GetCell(x, y);
                if (cell == null || cell.Terrain == TerrainType.Vide) continue;
                _caveCells.Add((x, y));
            }
    }

    private void UpdateCaveVision(int heroX, int heroY)
    {
        int fullR = _s.visionRadius;
        int fadeR = _s.visionRadius + _s.partialRadius;
        Color c = _s.undergroundColor;

        // Mémoriser les cases vues (disque de Manhattan sous le héros).
        for (int dx = -fullR; dx <= fullR; dx++)
            for (int dy = -fullR; dy <= fullR; dy++)
                if (Mathf.Abs(dx) + Mathf.Abs(dy) <= fullR)
                    _visited.Add((heroX + dx, heroY + dy));

        Color full = new Color(c.r, c.g, c.b, _s.caveFogFull);
        Color visited = new Color(c.r, c.g, c.b, _s.caveFogVisited);

        foreach (var kv in _overlays)
        {
            int x = kv.Key.Item1, y = kv.Key.Item2;
            var sr = kv.Value;
            if (sr == null) continue;

            // Hors de la grotte (ne devrait pas arriver, les overlays suivent les
            // cases) : noir plein.
            if (!_caveCells.Contains((x, y)))
            {
                sr.gameObject.SetActive(true);
                sr.color = full;
                continue;
            }

            int dist = Mathf.Abs(x - heroX) + Mathf.Abs(y - heroY);

            if (dist <= fullR)
            {
                sr.gameObject.SetActive(false); // pleine vision
            }
            else if (dist <= fadeR)
            {
                sr.gameObject.SetActive(true);
                float t = (float)(dist - fullR) / Mathf.Max(1, _s.partialRadius);
                float a = Mathf.Lerp(0f, _s.caveFogVisited, t);
                sr.color = new Color(c.r, c.g, c.b, a);
            }
            else if (_visited.Contains((x, y)))
            {
                sr.gameObject.SetActive(true);
                sr.color = visited; // mémoire : atténué
            }
            else
            {
                sr.gameObject.SetActive(true);
                sr.color = full; // jamais vu : noir plein
            }
        }
    }

    // =========================================================================
    // Utilitaires
    // =========================================================================

    private void SetAlpha(SpriteRenderer sr, float a)
    {
        Color c = ModeColor;
        sr.color = new Color(c.r, c.g, c.b, a);
    }

    private void EnsureSprite()
    {
        if (_whiteSprite != null) return;
        var tex = new Texture2D(4, 4);
        var px = new Color[16];
        for (int i = 0; i < 16; i++) px[i] = Color.white;
        tex.SetPixels(px);
        tex.Apply();
        _whiteSprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
    }
}