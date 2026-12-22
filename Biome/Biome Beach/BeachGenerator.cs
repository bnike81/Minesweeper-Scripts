using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// BeachGenerator — Génère les îlots plage et re-spawne les cell views.
///
/// Déclenchement :
///   - OnGridGenerated (chunk initial, spawnAtLevel 0) : pose le TERRAIN + les
///     vues AVANT le premier clic (comme la côte). Pas d'ennemis à ce stade :
///     PlaceDangers n'a pas encore tourné (minesweeper premier-clic-sûr).
///   - OnFirstClick : pose les ennemis plage sur les cases déjà peintes du chunk
///     initial (PlaceDangers a maintenant placé les ennemis forêt → remplacés).
///   - OnGridExtended (chunks supérieurs) : terrain + ennemis + vues ensemble,
///     les ennemis étant déjà placés par ExtendGrid/PlaceEnemiesInRange.
///   - OnWorldRestored (« Continuer ») : repart propre et restaure les vues plage.
///
/// AUCUNE MODIFICATION de GridManager ou MainGrid nécessaire.
/// </summary>
public class BeachGenerator : MonoBehaviour
{
    public static BeachGenerator Instance { get; private set; }

    [Header("Configuration")]
    [SerializeField] private BeachRecipe _recipe;

    [Header("Références")]
    [SerializeField] private BiomeDatabase _biomeDatabase;

    private System.Random _rng;
    private Vector2 _perlinOffset;
    private bool _initialized;

    // Cases plage peintes au chunk initial (spawnAtLevel 0), mémorisées pour poser
    // les ennemis plage au premier clic (PlaceDangers tourne à ce moment-là).
    private readonly List<Vector2Int> _initialBeachCells = new();
    private bool _initialTerrainDone;   // terrain du chunk initial posé (avant clic)
    private bool _initialEnemiesDone;   // ennemis du chunk initial posés (au clic)

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
        EventBus.Subscribe<OnGridExtended>(OnGridExtended);
        EventBus.Subscribe<OnGridGenerated>(OnGridGenerated);
        EventBus.Subscribe<OnFirstClick>(OnFirstClick);
        EventBus.Subscribe<OnWorldRestored>(OnWorldRestored);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
        EventBus.Unsubscribe<OnGridExtended>(OnGridExtended);
        EventBus.Unsubscribe<OnGridGenerated>(OnGridGenerated);
        EventBus.Unsubscribe<OnFirstClick>(OnFirstClick);
        EventBus.Unsubscribe<OnWorldRestored>(OnWorldRestored);
    }

    private void OnRunStarted(OnRunStarted _)
    {
        _initialized = false;   // force une nouvelle graine pour la nouvelle partie
        EnsureInitialized();
        ResetBeachState();
    }

    /// <summary>
    /// Init paresseuse du RNG/perlin. Appelée aussi hors OnRunStarted — au continue
    /// (OnRunStarted ne se déclenche PAS) et en cas de course de dispatch où
    /// OnGridGenerated précéderait OnRunStarted. Évite que la génération initiale soit
    /// sautée faute de _initialized (la côte, elle, ne dépend pas d'OnRunStarted).
    /// </summary>
    private void EnsureInitialized()
    {
        if (_initialized) return;
        int seed = (_recipe != null && _recipe.Seed != 0)
            ? _recipe.Seed : Random.Range(1, 99999);
        _rng = new System.Random(seed);
        _perlinOffset = new Vector2(
            (float)_rng.NextDouble() * 1000f,
            (float)_rng.NextDouble() * 1000f);
        _initialized = true;
    }

    private void ResetBeachState()
    {
        _initialBeachCells.Clear();
        _initialTerrainDone = false;
        _initialEnemiesDone = false;
    }

    /// <summary>
    /// Restauration de monde (« Continuer »). OnRunStarted ne se déclenche PAS. On
    /// repart propre (comme CoastGenerator) ; le terrain plage se régénère par le
    /// chemin NORMAL (OnGridGenerated pour le chunk initial, OnGridExtended au
    /// rattrapage), et on restaure les vues des cases déjà Beach venant de la save.
    /// </summary>
    private void OnWorldRestored(OnWorldRestored _)
    {
        ResetBeachState();
        StartCoroutine(RestoreBeachViews());
    }

    // =========================================================================
    // DÉCLENCHEMENT
    // =========================================================================

    /// <summary>Grille initiale générée — poser le terrain des îlots level 0 AVANT le clic.</summary>
    private void OnGridGenerated(OnGridGenerated e)
    {
        if (_recipe == null || _recipe.Islands == null) return;
        EnsureInitialized();

        bool hasIsland = false;
        foreach (var island in _recipe.Islands)
            if (island.spawnAtLevel == 0) { hasIsland = true; break; }

        if (hasIsland)
            StartCoroutine(GenerateInitialBeachTerrain());
    }

    /// <summary>Chunk étendu — vérifier si un îlot couvre ce level (terrain + ennemis).</summary>
    private void OnGridExtended(OnGridExtended e)
    {
        if (_recipe == null || _recipe.Islands == null) return;
        EnsureInitialized();

        int chunkH = GameManager.Instance?.GridHeightExtensionPerLevel ?? 16;

        bool hasIsland = false;
        foreach (var island in _recipe.Islands)
        {
            // L'îlot peut couvrir plusieurs chunks — vérifier si ce level est dans la zone
            int spawnLevel = island.spawnAtLevel;
            int chunksSpan = Mathf.CeilToInt(island.radiusY / (float)chunkH) + 1;

            if (e.Level >= spawnLevel && e.Level <= spawnLevel + chunksSpan)
            { hasIsland = true; break; }
        }

        if (hasIsland)
            StartCoroutine(ApplyBeachDelayed(e.Level));
    }

    /// <summary>
    /// Premier clic : PlaceDangers vient de placer les ennemis forêt sur le chunk
    /// initial. On remplace maintenant ceux tombés sur les cases plage par des
    /// ennemis plage (invisible pour le joueur : cachés sous le fog).
    /// </summary>
    private void OnFirstClick(OnFirstClick e)
    {
        if (_initialEnemiesDone) return;
        StartCoroutine(PlaceInitialBeachEnemiesWhenReady());
    }

    private IEnumerator PlaceInitialBeachEnemiesWhenReady()
    {
        // Le terrain initial est peint quelques frames après OnGridGenerated ; attendre
        // qu'il soit prêt (garde-fou temporel au cas où).
        float t = 0f;
        while (!_initialTerrainDone && t < 2f) { t += Time.deltaTime; yield return null; }

        var gm = GridManager.Instance;
        if (gm == null || gm.Grid == null) yield break;

        if (!_initialEnemiesDone && _initialBeachCells.Count > 0)
        {
            ReplaceEnemiesOnBeachCells(gm, _initialBeachCells);
            _initialEnemiesDone = true;
        }
    }

    // =========================================================================
    // GÉNÉRATION
    // =========================================================================

    /// <summary>Chunk initial : terrain + vues uniquement (pas d'ennemis — pas encore placés).</summary>
    private IEnumerator GenerateInitialBeachTerrain()
    {
        // Attendre fin du spawn MainGrid (synchrone → instantané).
        while (MainGrid.Instance != null && MainGrid.Instance.IsSpawning)
            yield return null;

        // Laisser la côte poser son eau (IsCoastWater) d'abord : attendre le fog comme
        // le CoastGenerator, puis les frames pour les montagnes. GenerateIsland voit
        // alors IsCoastWater déjà marqué et ne peint pas par-dessus (case non cliquable).
        var fog0 = FogOfWar.Instance;
        if (fog0 != null) while (fog0.IsBuilding) yield return null;

        for (int i = 0; i < 5; i++)
            yield return null;

        var gm = GridManager.Instance;
        if (gm == null || gm.Grid == null) { _initialTerrainDone = true; yield break; }

        EnsureInitialized();
        int chunkH = GameManager.Instance?.GridHeightExtensionPerLevel ?? 16;

        var cells = new List<Vector2Int>();
        ApplyBeachBiomes(gm.Grid, gm.Width, gm.Height, 0, chunkH, cells);

        if (cells.Count > 0)
        {
            RespawnBeachCells(gm, cells);        // terrain + vues, PAS d'ennemis
            _initialBeachCells.Clear();
            _initialBeachCells.AddRange(cells);
        }

        _initialTerrainDone = true;
    }

    /// <summary>Chunk étendu : terrain + ennemis + vues (ennemis déjà placés par ExtendGrid).</summary>
    private IEnumerator ApplyBeachDelayed(int level)
    {
        // Attendre fin du spawn MainGrid
        while (MainGrid.Instance != null && MainGrid.Instance.IsSpawning)
            yield return null;

        // Laisser la côte poser son eau (IsCoastWater) d'abord (cf. GenerateIsland).
        var fog1 = FogOfWar.Instance;
        if (fog1 != null) while (fog1.IsBuilding) yield return null;

        // Attendre que les montagnes soient COMPLÈTEMENT placées
        // MountainSpawner attend aussi IsSpawning puis place les montagnes
        // → 5 frames suffisent pour que Reserve + ReservePlateau aient tourné
        for (int i = 0; i < 5; i++)
            yield return null;

        var gm = GridManager.Instance;
        if (gm == null || gm.Grid == null) yield break;

        EnsureInitialized();
        int chunkH = GameManager.Instance?.GridHeightExtensionPerLevel ?? 16;

        var cells = new List<Vector2Int>();
        ApplyBeachBiomes(gm.Grid, gm.Width, gm.Height, level, chunkH, cells);

        if (cells.Count > 0)
        {
            // Remplacer les ennemis forêt par ennemis plage AVANT re-spawn
            ReplaceEnemiesOnBeachCells(gm, cells);
            RespawnBeachCells(gm, cells);
        }
    }

    /// <summary>
    /// Continue : re-spawn des vues pour toutes les cases déjà Beach restaurées depuis
    /// la save (save manuelle : Biome Beach présent → vues à restaurer ; autosave
    /// initiale : cases encore Forest → OnGridGenerated les repeint normalement).
    /// </summary>
    private IEnumerator RestoreBeachViews()
    {
        while (MainGrid.Instance != null && MainGrid.Instance.IsSpawning)
            yield return null;
        for (int i = 0; i < 5; i++)
            yield return null;

        var gm = GridManager.Instance;
        if (gm == null || gm.Grid == null) yield break;

        var cells = new List<Vector2Int>();
        for (int x = 0; x < gm.Width; x++)
            for (int y = 0; y < gm.Height; y++)
            {
                var c = gm.Grid[x, y];
                if (c != null && c.Biome == BiomeType.Beach)
                    cells.Add(new Vector2Int(x, y));
            }

        if (cells.Count > 0)
            RespawnBeachCells(gm, cells);
    }

    /// <summary>
    /// Remplace les ennemis forêt par des ennemis plage sur les cases fournies.
    /// PlaceEnemiesRandom/InRange a déjà placé des loups/ours — remplacés par des crabes.
    /// </summary>
    private void ReplaceEnemiesOnBeachCells(GridManager gm, IList<Vector2Int> cells)
    {
        var biomeDb = _biomeDatabase ?? gm.BiomeDatabaseAsset;
        var beachTable = biomeDb?.GetEnemyTable(BiomeType.Beach);
        int currentLevel = gm.CurrentLevel;
        var beachConfig = beachTable?.GetConfig(currentLevel);

        if (beachConfig == null)
        {
            Debug.LogWarning("[BeachGenerator] ⚠ Pas de BeachSpawnTable pour ce level");
            return;
        }

        int replaced = 0;
        foreach (var pos in cells)
        {
            if (!gm.IsInBounds(pos.x, pos.y)) continue;
            var cell = gm.Grid[pos.x, pos.y];
            if (cell == null) continue;

            bool isEnemy = cell.Content != CellContent.Empty
                        && cell.Content != CellContent.Number
                        && cell.Content != CellContent.Trap;

            if (isEnemy)
            {
                // Chantier ④ 4e : l entree complete, pour transporter l identifiant.
                var entry = beachConfig.RollEntry();
                if (entry != null)
                {
                    cell.Content = entry.content;   // AVANT EnemyId (cf. Cell.Content)
                    cell.EnemyId = entry.enemyId;
                    replaced++;
                }
            }
        }

        if (replaced > 0)
            MinesweeperLogic.ComputeAllAdjacencies(gm.Grid, gm.Width, gm.Height);

        Debug.Log($"[BeachGenerator] {replaced} ennemis → beach enemies");
    }

    // =========================================================================
    // RE-SPAWN — remplace ForestCellView par BeachCellView
    // =========================================================================

    private void RespawnBeachCells(GridManager gm, IList<Vector2Int> cells)
    {
        var biomeDb = _biomeDatabase ?? gm.BiomeDatabaseAsset;
        if (biomeDb == null)
        {
            Debug.LogError("[BeachGenerator] ❌ BiomeDatabase non trouvée !");
            return;
        }

        var beachPrefab = biomeDb.GetCellPrefab(BiomeType.Beach);
        if (beachPrefab == null)
        {
            Debug.LogError("[BeachGenerator] ❌ Beach prefab non trouvé dans BiomeDatabase !");
            return;
        }

        var mainGrid = MainGrid.Instance;
        float cellStep = gm.CellStep;
        int stepPixels = Mathf.RoundToInt(cellStep * 16f);
        int respawned = 0;
        var dirtyColumns = new HashSet<int>();

        foreach (var pos in cells)
        {
            int x = pos.x, y = pos.y;
            if (!gm.IsInBounds(x, y)) continue;

            var cell = gm.Grid[x, y];
            if (cell == null || cell.Biome != BiomeType.Beach) continue;

            // Détruire l'ancien cell view
            ICellView oldView = mainGrid?.GetCellView(x, y);
            if (oldView != null)
            {
                var oldMB = oldView as MonoBehaviour;
                if (oldMB != null) Destroy(oldMB.gameObject);
            }

            // Créer le BeachCellView
            float wx = (x * stepPixels) / 16f;
            float wy = (y * stepPixels) / 16f;
            Transform parent = mainGrid != null ? mainGrid.transform : transform;
            var go = Instantiate(beachPrefab, new Vector3(wx, wy, 0f),
                                Quaternion.identity, parent);

            // Initialiser
            var beachView = go.GetComponent<BeachCellView>();
            if (beachView != null)
            {
                beachView.Initialize(cell);
                mainGrid?.SetCellView(x, y, beachView);

                // ── Assigner TreeLayer directement ────────────────────────
                bool belowRevealed = (y == 0) || gm.Grid[x, y - 1].IsRevealed;
                bool aboveRevealed = (y >= gm.Height - 1) || gm.Grid[x, y + 1].IsRevealed;

                ForestCellView.TreeLayerType treeType;
                if (belowRevealed && aboveRevealed)
                    treeType = ForestCellView.TreeLayerType.Buisson;
                else if (belowRevealed)
                    treeType = ForestCellView.TreeLayerType.Trunk;
                else if (aboveRevealed)
                    treeType = ForestCellView.TreeLayerType.Cime;
                else
                    treeType = ForestCellView.TreeLayerType.Canopy;

                beachView.SetTreeLayer(treeType);

                // ── Transition canopée plage→forêt ────────────────────────
                if (treeType == ForestCellView.TreeLayerType.Canopy)
                {
                    bool treeAbove = (y + 1 < gm.Height
                        && !gm.Grid[x, y + 1].IsRevealed
                        && gm.Grid[x, y + 1].Biome == BiomeType.Forest);
                    bool treeBelow = (y - 1 >= 0
                        && !gm.Grid[x, y - 1].IsRevealed
                        && gm.Grid[x, y - 1].Biome == BiomeType.Forest);

                    if (treeAbove)
                        beachView.SetCanopyTransition(true, isAbove: true);
                    else if (treeBelow)
                        beachView.SetCanopyTransition(true, isAbove: false);
                }
            }
            else
            {
                // Fallback CellViewBase
                var baseView = go.GetComponent<CellViewBase>();
                if (baseView != null)
                {
                    baseView.Initialize(cell);
                    mainGrid?.SetCellView(x, y, baseView);
                }
            }

            var sr = go.GetComponent<SpriteRenderer>();
            if (sr != null)
            {
                CellViewCuller.Instance?.RegisterCell(x, y, sr);
                SpriteBatchingSetup.Instance?.ApplySharedMaterial(sr);
            }

            dirtyColumns.Add(x);
            respawned++;
        }

        // Rafraîchir les ForestCellView voisines (transition canopée côté forêt)
        foreach (int x in dirtyColumns)
            mainGrid?.RefreshTreeColumnPublic(x);

        Debug.Log($"[BeachGenerator] ✅ {respawned} cells re-spawnées en Beach");
    }

    // =========================================================================
    // PEINTURE DES BIOMES
    // =========================================================================

    private void ApplyBeachBiomes(Cell[,] grid, int width, int height,
                                  int level, int chunkHeight, List<Vector2Int> outCells)
    {
        foreach (var island in _recipe.Islands)
        {
            // L'îlot couvre spawnAtLevel + N chunks selon radiusY
            int spawnLevel = island.spawnAtLevel;
            int chunksSpan = Mathf.CeilToInt(island.radiusY / (float)chunkHeight) + 1;

            if (level >= spawnLevel && level <= spawnLevel + chunksSpan)
                GenerateIsland(grid, width, height, island, island.spawnAtLevel, chunkHeight, outCells);
        }
    }

    private void GenerateIsland(Cell[,] grid, int gridW, int gridH,
                                BeachRecipe.BeachIsland island,
                                int level, int chunkHeight, List<Vector2Int> outCells)
    {
        int centerX;
        switch (island.anchor)
        {
            case BeachRecipe.IslandAnchor.Left:
                centerX = island.radiusX + island.marginFromEdge;
                break;
            case BeachRecipe.IslandAnchor.Right:
                centerX = gridW - island.radiusX - island.marginFromEdge - 1;
                break;
            case BeachRecipe.IslandAnchor.Center:
                centerX = gridW / 2;
                break;
            default:
                centerX = _rng.Next(island.radiusX + 2, gridW - island.radiusX - 2);
                break;
        }

        if (island.centerXVariation > 0)
            centerX += _rng.Next(-island.centerXVariation, island.centerXVariation + 1);
        centerX = Mathf.Clamp(centerX, island.marginFromEdge + 1,
                              gridW - island.marginFromEdge - 2);

        int chunkBaseY = level * chunkHeight;
        int centerY = chunkBaseY + Mathf.RoundToInt(island.yPositionInChunk * chunkHeight);

        if (island.centerYVariation > 0)
            centerY += _rng.Next(-island.centerYVariation, island.centerYVariation + 1);
        centerY = Mathf.Clamp(centerY, 1, gridH - 2);

        float islandOffX = _perlinOffset.x + level * 137.5f;
        float islandOffY = _perlinOffset.y + level * 89.3f;

        int painted = 0;
        int rx = island.radiusX;
        int ry = island.radiusY;

        for (int dx = -rx; dx <= rx; dx++)
            for (int dy = -ry; dy <= ry; dy++)
            {
                int x = centerX + dx;
                int y = centerY + dy;

                if (x < 0 || x >= gridW || y < 0 || y >= gridH) continue;

                float distNorm = Mathf.Sqrt(
                    (dx * dx) / (float)(rx * rx) +
                    (dy * dy) / (float)(ry * ry));

                if (distNorm > 1f) continue;

                float perlin = Mathf.PerlinNoise(
                    islandOffX + x * island.perlinScale,
                    islandOffY + y * island.perlinScale);

                float threshold = island.perlinThreshold + distNorm * 0.25f;
                if (perlin < threshold) continue;

                if (x < island.marginFromEdge || x >= gridW - island.marginFromEdge)
                    continue;

                var cell = grid[x, y];
                if (cell == null) continue;
                if (cell.IsMountainReserved) continue;
                if (cell.IsCoastWater) continue;   // ne jamais peindre par-dessus l'eau de côte (sinon case Beach non cliquable)
                if (cell.Biome == BiomeType.Beach) continue;

                if (IsNearMountain(grid, gridW, gridH, x, y, island.marginFromMountain))
                    continue;

                cell.Biome = BiomeType.Beach;
                outCells.Add(new Vector2Int(x, y));
                painted++;
            }

        Debug.Log($"[BeachGenerator] Îlot level={level} centre=({centerX},{centerY}) " +
                  $"rayon=({rx},{ry}) peint={painted}");
    }

    private bool IsNearMountain(Cell[,] grid, int w, int h, int x, int y, int margin)
    {
        for (int dx = -margin; dx <= margin; dx++)
            for (int dy = -margin; dy <= margin; dy++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || nx >= w || ny < 0 || ny >= h) continue;
                var c = grid[nx, ny];
                if (c != null && (c.IsMountainReserved || c.IsMountainPlateau))
                    return true;
            }
        return false;
    }
}
