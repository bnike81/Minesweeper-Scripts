using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// StageVisuals — vraies vues de biome pour un stage (étape 3).
///
/// Remplace StageCellView (pavés provisoires) par les prefabs de biome de
/// l aventure : ForestCellView / BeachCellView, avec leurs vrais sprites de sol,
/// d arbres (tronc / canopée / cime / buisson), de palmiers et de chiffres.
///
/// PRINCIPES (plan étape 3) :
///   - Réutiliser l aventure : on instancie le MÊME prefab que MainGrid, via
///     BiomeDatabase, et on appelle Initialize(cell). La vue se débrouille seule.
///   - Un seul chemin d apparition des ennemis : c est la vue (ForestCellView /
///     BeachCellView.ShowRevealed) qui fait apparaître l EnemyInstance à la
///     révélation, comme en aventure. On n utilise PAS ArenaEnemyPlacer pour ces
///     cases.
///   - Logique d arbres partagée : TreeLayerResolver, le même code que MainGrid.
///   - Positionnement unifié : grid.GridToWorld (→ GridGeometry), identique à
///     l aventure, origine (0,0).
///
/// BIOMES NON ENCORE TRAITÉS (grotte, montagne) : pas de vraie vue à cette étape.
/// Une case d un tel biome retombe sur un pavé provisoire (StageCellView) et son
/// ennemi éventuel est posé par ArenaEnemyPlacer. Les stages forêt/plage n en
/// contiennent pas : l eau et la montagne d un stage forêt sont du terrain sur une
/// case de biome Forêt, rendue en « vide » par la vue forêt.
///
/// Ajouté automatiquement par CombatArena. Rien à régler dans l Inspector.
/// </summary>
public class StageVisuals : MonoBehaviour
{
    /// <summary>Instance active du stage courant (une seule arene a la fois).
    /// Utilisee par EnemyRoamingSystem pour le shake d'arbre en arene.</summary>
    public static StageVisuals Instance { get; private set; }

    private ArenaGrid _grid;
    private BiomeDatabase _biomeDb;
    private ArenaEnemyPlacer _placer;
    private float _cellSize = 1f, _cellSpacing = 0f, _cellVisualSize = 1f;

    private CellViewBase[,] _views;      // vraies vues (forêt / plage)
    private StageCellView[,] _pads;      // pavés de secours (autres biomes)
    private StageCaveView[,] _caves;     // vues de grotte (murs autotilés + sol)
    private CaveSpriteSet _caveSprites;  // sprites de grotte (étape 7)
    private MountainSprites _mountainSprites;      // sprites de montagne de l aventure (étape 8)
    private List<StageConfig.StampedMountain> _mountains; // montagnes tamponnées à poser
    private string _mountainLayer = "Grid";
    private int _mountainOrder = 3;
    private readonly List<GameObject> _spawned = new List<GameObject>();
    private readonly HashSet<int> _dirtyColumns = new HashSet<int>();
    private bool _subscribed;

    // Côte (étape 6) — habillage animé des cases d eau peinte
    private CoastSpriteSet _coastSprites;
    private string _coastLayer = "Grid";
    private int _coastOrder = 1;
    private float _coastFrameDuration = 0.8f;
    private readonly List<GameObject> _coast = new List<GameObject>();

    /// <summary>Nombre d ennemis actuellement visibles sur le stage.</summary>
    public int SpawnedEnemyCount
    {
        get
        {
            int n = 0;
            foreach (var ei in EnemyInstance.All)
                if (ei != null && !ei.IsDead) n++;
            return n;
        }
    }

    // =========================================================================
    // Construction
    // =========================================================================

    public void Build(ArenaGrid grid, Transform parent, BiomeDatabase biomeDb,
                      ArenaEnemyPlacer placer, float cellSize, float cellSpacing, float cellVisualSize,
                      CoastSpriteSet coastSprites = null, string coastLayer = "Grid",
                      int coastOrder = 1, float coastFrameDuration = 0.8f,
                      CaveSpriteSet caveSprites = null,
                      MountainSprites mountainSprites = null,
                      List<StageConfig.StampedMountain> mountains = null,
                      string mountainLayer = "Grid", int mountainOrder = 3)
    {
        Clear();

        Instance = this;
        _grid = grid;
        _biomeDb = biomeDb;
        _placer = placer;
        _cellSize = cellSize;
        _cellSpacing = cellSpacing;
        _cellVisualSize = cellVisualSize;
        _coastSprites = coastSprites;
        _coastLayer = coastLayer;
        _coastOrder = coastOrder;
        _coastFrameDuration = coastFrameDuration;
        _caveSprites = caveSprites;
        _mountainSprites = mountainSprites;
        _mountains = mountains;
        _mountainLayer = mountainLayer;
        _mountainOrder = mountainOrder;

        int w = grid.Width, h = grid.Height;
        _views = new CellViewBase[w, h];
        _pads = new StageCellView[w, h];
        _caves = new StageCaveView[w, h];

        int real = 0, pads = 0, caves = 0;
        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
            {
                var cell = grid.GetCell(x, y);
                if (cell == null) continue;

                // Case vide : aucune vue — elle découpe la grille (trou / hors-cave).
                if (cell.Terrain == TerrainType.Vide) continue;

                // Montagne : aucune vue par case — ce sont les pièces tamponnées qui
                // couvrent ces cases (posées après la boucle). La case reste un
                // obstacle logique.
                if (cell.Terrain == TerrainType.Montagne) continue;

                // Biome Grotte : vue de grotte (murs autotilés + sol), si des sprites
                // de grotte sont fournis ; sinon pavé de secours.
                if (cell.Biome == BiomeType.Cave && _caveSprites != null)
                {
                    BuildCaveView(cell, x, y); caves++;
                }
                else if (TryBuildRealView(cell, x, y)) real++;
                else { BuildPad(cell, x, y); pads++; }
            }

        // Couches d arbres initiales (selon les cases déjà révélées au départ)
        for (int x = 0; x < w; x++)
            TreeLayerResolver.RefreshColumn(_grid, x, GetTree);

        // Habillage de côte sur les cases d eau (étape 6)
        BuildCoast();

        // Montagnes tamponnées (étape 8) : pose les vraies pièces à l ancre.
        int mtn = 0;
        if (_mountains != null && _mountainSprites != null)
        {
            foreach (var m in _mountains)
            {
                if (m.config == null) continue;
                StageMountainPlacer.Place(m.config, m.anchor, _mountainSprites, _grid,
                    transform, _cellVisualSize, _mountainLayer, _mountainOrder, _spawned);
                mtn++;
            }
        }

        _grid.GridChanged += RefreshAll;
        EventBus.Subscribe<OnCellsRevealed>(HandleCellsRevealed);
        _subscribed = true;

        Debug.Log($"<color=#00AAFF>[StageVisuals]</color> Vues construites — " +
                  $"{real} forêt/plage, {caves} grotte, {mtn} montagne(s) tamponnée(s), {pads} pavé(s) de secours");
    }

    /// <summary>
    /// Instancie la vraie vue du biome (forêt / plage) depuis BiomeDatabase.
    /// Renvoie false si le biome n a pas de vraie vue à cette étape (grotte,
    /// montagne) ou si aucune base de biomes n est disponible.
    /// </summary>
    private bool TryBuildRealView(Cell cell, int x, int y)
    {
        if (_biomeDb == null) return false;
        if (cell.Biome != BiomeType.Forest && cell.Biome != BiomeType.Beach
            && cell.Biome != BiomeType.FirForest) return false;

        var prefab = _biomeDb.GetCellPrefab(cell.Biome);
        if (prefab == null) return false;

        var go = Instantiate(prefab, _grid.GridToWorld(x, y, 0f), Quaternion.identity, transform);
        go.name = $"StageCell_{x}_{y}_{cell.Biome}";

        var view = go.GetComponent<CellViewBase>();
        if (view == null) { Destroy(go); return false; }

        view.SuppressDirectClick = true; // en arène, c est HeroController qui gère le clic
        view.Initialize(cell);           // Refresh interne : affiche l état, spawn l ennemi si case révélée

        _views[x, y] = view;
        _spawned.Add(go);
        return true;
    }

    /// <summary>Pavé provisoire pour les biomes sans vraie vue (grotte/montagne).</summary>
    private void BuildPad(Cell cell, int x, int y)
    {
        var go = new GameObject($"StagePad_{x}_{y}");
        go.transform.SetParent(transform, false);
        go.transform.position = _grid.GridToWorld(x, y, 0.1f);

        var pad = go.AddComponent<StageCellView>();
        pad.Setup(cell, _cellVisualSize);

        _pads[x, y] = pad;
        _spawned.Add(go);

        // Un pavé n a pas de logique d ennemi : s il démarre révélé avec un ennemi,
        // on le pose via le placer (comme l ancien StageRuntime).
        SpawnPlacerEnemyIfRevealed(cell);
    }

    /// <summary>Vue de grotte : murs autotilés + sol (variantes) + chiffres.</summary>
    private void BuildCaveView(Cell cell, int x, int y)
    {
        var go = new GameObject($"StageCave_{x}_{y}");
        go.transform.SetParent(transform, false);
        go.transform.position = _grid.GridToWorld(x, y, 0f);

        var view = go.AddComponent<StageCaveView>();
        view.Setup(cell, _caveSprites, _grid);

        _caves[x, y] = view;
        _spawned.Add(go);

        // L ennemi sur une case de grotte passe par le placer (un seul chemin).
        SpawnPlacerEnemyIfRevealed(cell);
    }

    // =========================================================================
    // Révélation
    // =========================================================================

    private void HandleCellsRevealed(OnCellsRevealed evt)
    {
        if (_grid == null || evt.Cells == null) return;

        _dirtyColumns.Clear();
        foreach (var cell in evt.Cells)
        {
            if (cell == null) continue;
            if (_grid.GetCell(cell.X, cell.Y) != cell) continue; // case d une autre grille

            RefreshAt(cell.X, cell.Y);
            SpawnPlacerEnemyIfRevealed(cell); // sans effet sur les vraies vues (elles spawn seules)
            _dirtyColumns.Add(cell.X);
        }

        foreach (int x in _dirtyColumns)
            TreeLayerResolver.RefreshColumn(_grid, x, GetTree);
    }

    /// <summary>
    /// Pose un ennemi via le placer pour les cases SANS vraie vue forêt/plage
    /// (pavés et grotte) : ces vues ne savent pas faire apparaître d ennemi. Les
    /// vraies vues forêt/plage, elles, spawn seules — on les exclut ici. Appelée
    /// uniquement à la révélation (+ au build), jamais sur un simple refresh, et
    /// protégée contre les doublons par HasLivingEnemyAt.
    /// </summary>
    private void SpawnPlacerEnemyIfRevealed(Cell cell)
    {
        if (cell == null || !cell.IsRevealed) return;
        if (!(cell.IsEnemy || cell.IsBoss)) return;
        if (_placer == null) return;
        if (_views != null && _views[cell.X, cell.Y] != null) return; // vraie vue = spawn autonome
        if (HasLivingEnemyAt(cell.X, cell.Y)) return;

        _placer.PlaceEnemy(cell.Content, cell.X, cell.Y, _grid);
    }

    private static bool HasLivingEnemyAt(int x, int y)
    {
        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead) continue;
            if (ei.GridX == x && ei.GridY == y) return true;
        }
        return false;
    }

    // =========================================================================
    // Rafraîchissement
    // =========================================================================

    private void RefreshAt(int x, int y)
    {
        if (_views != null && _views[x, y] != null) _views[x, y].Refresh();
        else if (_caves != null && _caves[x, y] != null) _caves[x, y].Refresh();
        else if (_pads != null && _pads[x, y] != null) _pads[x, y].Refresh();
    }

    private void RefreshAll()
    {
        if (_grid == null) return;
        for (int x = 0; x < _grid.Width; x++)
            for (int y = 0; y < _grid.Height; y++)
                RefreshAt(x, y);

        for (int x = 0; x < _grid.Width; x++)
            TreeLayerResolver.RefreshColumn(_grid, x, GetTree);
    }

    /// <summary>Vue ITreeLayer de la case (null si pavé ou pas d arbre).</summary>
    private ITreeLayer GetTree(int x, int y)
    {
        if (_views == null) return null;
        return _views[x, y] as ITreeLayer;
    }

    /// <summary>Couche-arbre (ITreeLayer) de la case (x,y) du stage, ou null si
    /// hors bornes / pave / pas d'arbre. Point d'acces public pour le shake unifie.</summary>
    public ITreeLayer GetTreeLayerAt(int x, int y)
    {
        if (_grid == null || _views == null) return null;
        if (!_grid.IsInBounds(x, y)) return null;
        return _views[x, y] as ITreeLayer;
    }

    // =========================================================================
    // Côte (étape 6) — habillage animé des cases d eau
    // =========================================================================

    /// <summary>
    /// Construit l habillage animé des cases d eau peinte (bords, coins, pleine
    /// mer) via CoastAutotiler + CoastSpriteSet. Sans jeu de sprites assigné, on ne
    /// fait rien : l eau reste une case vide.
    /// </summary>
    private void BuildCoast()
    {
        if (_coastSprites == null || _grid == null) return;

        int w = _grid.Width, h = _grid.Height;

        bool IsWaterCell(int x, int y)
        {
            var c = _grid.GetCell(x, y);
            return c != null && c.IsCoastWater;
        }

        bool anyWater = false;
        for (int x = 0; x < w && !anyWater; x++)
            for (int y = 0; y < h && !anyWater; y++)
                if (IsWaterCell(x, y)) anyWater = true;
        if (!anyWater) return;

        var problems = new List<Vector2Int>();
        var types = CoastAutotiler.Build(w, h, IsWaterCell, problems);

        CoastAnimator.SetFrameDuration(_coastFrameDuration);
        var missing = new HashSet<CoastCellType>();

        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
            {
                var type = types[x, y];
                if (type == CoastCellType.None) continue;

                var frames = _coastSprites.GetFrames(type);
                if (frames == null || frames.Length == 0 || frames[0] == null)
                {
                    missing.Add(type);
                    continue;
                }

                var go = new GameObject($"Coast_{type}_{x}_{y}");
                go.transform.SetParent(transform, false);
                go.transform.position = _grid.GridToWorld(x, y, 0f);

                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = frames[0];
                if (!string.IsNullOrEmpty(_coastLayer)) sr.sortingLayerName = _coastLayer;
                sr.sortingOrder = _coastOrder;

                var anim = go.AddComponent<CoastAnimator>();
                anim.Setup(frames, sr);

                _coast.Add(go);
            }

        if (missing.Count > 0)
            Debug.LogWarning("<color=#FFAA00>[StageVisuals]</color> Sprites de côte manquants pour : " +
                             string.Join(", ", missing) + " (vérifie le CoastSpriteSet).");

        if (problems.Count > 0)
            Debug.LogWarning($"<color=#FFAA00>[StageVisuals]</color> {problems.Count} case(s) d eau non " +
                             "tuilable(s) proprement (canal d 1 case, pointe, diagonale) — rendues en pleine mer. " +
                             "Épaissis l eau à 2 cases minimum pour un rivage net.");

        Debug.Log($"<color=#00AAFF>[StageVisuals]</color> Côte construite — {_coast.Count} tuile(s) d eau");
    }

    // =========================================================================
    // Nettoyage — relance propre (plan étape 3)
    // =========================================================================

    /// <summary>
    /// Détruit toutes les vues ET tous les ennemis du stage, et coupe les
    /// abonnements. On détruit TOUTES les EnemyInstance (pas seulement celles
    /// suivies) car les vues instancient leurs ennemis en objets indépendants.
    /// </summary>
    public void Clear()
    {
        if (_subscribed)
        {
            EventBus.Unsubscribe<OnCellsRevealed>(HandleCellsRevealed);
            _subscribed = false;
        }
        if (_grid != null) _grid.GridChanged -= RefreshAll;

        // Ennemis : snapshot (Destroy modifie EnemyInstance.All via OnDestroy)
        var enemies = new List<EnemyInstance>(EnemyInstance.All);
        foreach (var ei in enemies)
            if (ei != null) Destroy(ei.gameObject);

        foreach (var go in _spawned)
            if (go != null) Destroy(go);
        _spawned.Clear();

        foreach (var go in _coast)
            if (go != null) Destroy(go);
        _coast.Clear();

        _views = null;
        _pads = null;
        _caves = null;
        _mountains = null;
        _mountainSprites = null;
        _dirtyColumns.Clear();
        _grid = null;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        Clear();
    }
}
