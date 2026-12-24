using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// GridManager — Base de données et logique des grilles.
/// 
/// RÔLE (après séparation MainGrid) :
///   • Données : Cell[,], dimensions, génération Minesweeper, placement dangers
///   • Logique : RevealCell, ToggleFlag, TryChordClick, ExtendGrid
///   • Interface : IGridContext (GetCell, IsInBounds, IsBlocked, GridToWorld)
///   • Communication : publie des callbacks statiques (OnCellViewRefreshRequested)
///                     que MainGrid consomme pour gérer les vues
///
/// CE QUI A ÉTÉ DÉPLACÉ DANS MainGrid :
///   SpawnOneCellView, SpawnCellViews, UpdateCellView, RefreshTreeColumn,
///   RefreshAllCellViews, ClearVisuals, _cellViews[,], _cellPrefab, _biomeDatabase
///
public class GridManager : MonoBehaviour, IGridContext, ISaveable
{
    // ─── Singleton ────────────────────────────────────────────────────────────
    public static GridManager Instance { get; private set; }

    // ─── Inspector ────────────────────────────────────────────────────────────
    [Header("═══ Paramètres Grille ═══")]
    [Header("═══ Visuels (assignés ici, utilisés par MainGrid) ═══")]
    [Tooltip("Préfab d'une cellule — MainGrid l'utilise pour spawner les vues")]
    [SerializeField] private GameObject _cellPrefab;
    [SerializeField] private BiomeDatabase _biomeDatabase;

    /// <summary>Accessible par MainGrid comme fallback si ses propres champs sont vides.</summary>
    public GameObject CellPrefab => _cellPrefab;
    public BiomeDatabase BiomeDatabaseAsset => _biomeDatabase;

    // ─── Métriques de case ────────────────────────────────────────────────────
    // La surface est la grille « maîtresse » : elle garde ses champs réglables.
    // Les valeurs par défaut viennent de GridGeometry, qui est la source de
    // vérité du projet (les autres grilles la lisent directement et ne lisent
    // plus GridManager — voir chantier ②, phase 2a).
    // SI TU CHANGES CES VALEURS ICI, change aussi les constantes de GridGeometry.

    [Tooltip("Taille d'une cellule en unités Unity. Défaut = GridGeometry.CellSize.")]
    [SerializeField] private float _cellSize = GridGeometry.CellSize;

    [Tooltip("Espacement entre les cellules. Défaut = GridGeometry.CellSpacing " +
             "(0.0625 = 1 px sur 16, soit un pas de 17 px pile).")]
    [SerializeField] private float _cellSpacing = GridGeometry.CellSpacing;

    [Header("═══ Génération ═══")]
    [Tooltip("Pourcentage de dangers au niveau 1 (0.0 - 1.0)")]
    [Range(0.08f, 0.30f)]
    [SerializeField] private float _baseDangerRatio = 0.12f;

    [Tooltip("Augmentation du ratio de dangers par niveau")]
    [Range(0f, 0.03f)]
    [SerializeField] private float _dangerRatioIncreasePerLevel = 0.01f;

    [Tooltip("Graine aléatoire (0 = aléatoire)")]
    [SerializeField] private int _randomSeed = 0;

    [Header("═══ Contenu par défaut ═══")]
    [Tooltip("Pourcentage de trésors sur la grille")]
    [Range(0.01f, 0.08f)]
    [SerializeField] private float _treasureRatio = 0.03f;

    [Tooltip("Pourcentage de pièges sur la grille")]
    [Range(0f, 0.04f)]
    [SerializeField] private float _trapRatio = 0.01f;

    [Header("=== Enemy Database ===")]
    [Tooltip("Glisse l asset EnemyDatabase ici")]
    [SerializeField] private EnemyDatabase _enemyDatabase;
    [Tooltip("Table de spawn ennemis par niveau - Create->MinesweeperRPG->Enemy Spawn Table")]
    [SerializeField] private EnemySpawnTable _spawnTable;

    [Header("═══ État Courant (Lecture seule) ═══")]
    [SerializeField, ReadOnly] private int _currentWidth;
    [SerializeField, ReadOnly] private int _currentHeight;
    [SerializeField, ReadOnly] private int _currentLevel;
    [SerializeField, ReadOnly] private int _totalDangers;
    [SerializeField, ReadOnly] private int _revealedSafeCount;
    [SerializeField, ReadOnly] private bool _firstClickDone;

    // ─── Données internes ─────────────────────────────────────────────────────
    private Cell[,] _grid;
    private System.Random _rng;

    // ─── Propriétés publiques ─────────────────────────────────────────────────
    public int Width => _currentWidth;
    public int Height => _currentHeight;
    public int CurrentLevel => _currentLevel;
    public Cell[,] Grid => _grid;
    // Passe par GridGeometry (arrondi au pixel) et non par une addition brute :
    // GridToWorld utilise GridGeometry.CellToWorld, donc un CellStep calculé
    // autrement divergerait du positionnement réel dès que l espacement n est
    // pas un multiple exact de 1/16 (ex. 0.05 → addition 1.05, pixel 1.0625).
    public float CellStep => GridGeometry.Step(_cellSize, _cellSpacing);
    public float CellSize => _cellSize;
    public float CellSpacing => _cellSpacing;

    /// <summary>IGridContext — bounds check public.</summary>
    public bool IsInBounds(int x, int y) =>
        MinesweeperLogic.IsInBounds(x, y, _currentWidth, _currentHeight);

    /// <summary>IGridContext — case bloquée si ennemi révélé dessus.</summary>
    public bool IsBlocked(int x, int y)
    {
        if (!IsInBounds(x, y)) return true;
        var cell = GetCell(x, y);
        return cell != null && cell.IsDangerous && cell.IsRevealed;
    }

    /// <summary>
    /// IGridContext — mur dur (infranchissable marche ET saut) en surface :
    /// montagne réservée, mer côtière ou terrain non-sol (Cell.IsObstacle), plus
    /// le hors-bornes. Les arbres/palmiers restent Terrain == Sol : NON durs, donc
    /// survolables. Reproduit à l'identique l'ancien test de saut (cell == null ||
    /// cell.IsObstacle) — aucun changement de comportement en surface.
    /// </summary>
    public bool IsHardWall(int x, int y)
    {
        if (!IsInBounds(x, y)) return true;
        var cell = GetCell(x, y);
        return cell == null || cell.IsObstacle;
    }

    public ICellView GetCellView(int x, int y) =>
        MainGrid.Instance?.GetCellView(x, y);

    /// <summary>
    /// Convertit une position grille en position monde sans dérive flottante.
    /// Utilise le calcul entier en pixels pour un alignement parfait.
    /// </summary>
    public Vector3 GridToWorld(int gx, int gy, float z = 0f)
    {
        // Formule partagée (GridGeometry) : identique à l ancien calcul entier
        // pixel-perfect. L arène utilise la même, pour un positionnement unifié.
        return GridGeometry.CellToWorld(gx, gy, _cellSize, _cellSpacing, z);
    }

    /// <summary>IGridContext — convertit position monde en coordonnées grille surface.</summary>
    public Vector2Int WorldToGrid(Vector3 worldPos)
    {
        return GridGeometry.WorldToCell(worldPos, _cellSize, _cellSpacing);
    }

    // Cases reservees par des systemes exterieurs (ferme, PNJ...)
    // Ces cases sont exclues du placement des dangers ET gardent le biome Prairie
    private HashSet<(int, int)> _reservedCells = new HashSet<(int, int)>();

    /// <summary>
    /// Reserve une zone CIRCULAIRE autour d'un centre.
    /// Les cases reservees sont exclues du placement des dangers.
    /// Le biome reste Forest visuellement - seuls les dangers sont exclus.
    /// </summary>
    public void ReserveCircle(int centerX, int centerY, float radius)
    {
        int r = Mathf.CeilToInt(radius);
        for (int dx = -r; dx <= r; dx++)
        {
            for (int dy = -r; dy <= r; dy++)
            {
                // Cercle : distance euclidienne
                if (dx * dx + dy * dy > radius * radius) continue;

                int nx = centerX + dx;
                int ny = centerY + dy;
                if (!MinesweeperLogic.IsInBounds(nx, ny, _currentWidth, _currentHeight)) continue;

                _reservedCells.Add((nx, ny));
                // IMPORTANT : on ne change PAS le biome
                // La foret reste visuellement foret -> le secteur reste cache
            }
        }

    }

    // Garde l'ancienne API pour compatibilite
    public void ReserveZone(int originX, int originY, int sizeX, int sizeY, int buffer)
    {
        int cx = originX + sizeX / 2;
        int cy = originY + sizeY / 2;
        ReserveCircle(cx, cy, buffer + sizeX * 0.5f);
    }

    public void ClearReservedZones() => _reservedCells.Clear();
    public int ReservedCount => _reservedCells.Count;

    public bool IsCellReserved(int x, int y) => _reservedCells.Contains((x, y));
    public bool FirstClickDone => _firstClickDone;

    // ─── Callbacks visuels (abonnés par MainGrid) ─────────────────────────────
    /// <summary>MainGrid s'abonne pour rafraîchir la vue d'une case.</summary>
    public static event System.Action<int, int> OnCellViewRefreshRequested;
    /// <summary>MainGrid s'abonne pour vider les colonnes d'arbres sales.</summary>
    public static event System.Action OnCellViewFlushRequested;
    /// <summary>MainGrid s'abonne pour rafraîchir une case et ses voisines (premier clic).</summary>
    public static event System.Action<int, int> OnCellViewRefreshNeighboursRequested;

    private void RequestViewRefresh(int x, int y) =>
        OnCellViewRefreshRequested?.Invoke(x, y);
    private void RequestViewFlush() =>
        OnCellViewFlushRequested?.Invoke();
    private void RequestViewRefreshNeighbours(int cx, int cy) =>
        OnCellViewRefreshNeighboursRequested?.Invoke(cx, cy);

    // ─── Unity Lifecycle ──────────────────────────────────────────────────────
    private void Awake()
    {
        Debug.Log("[GridManager] Awake() appelé");
        // Charger EnemyDatabase pour que CellView puisse spawner les prefabs
        if (_enemyDatabase != null && EnemyDatabase.Instance == null)
        {
            // OnEnable du ScriptableObject l assigne automatiquement
            // mais on force si necessaire
            _ = _enemyDatabase;
        }

        if (Instance != null && Instance != this) { Debug.Log("[GridManager] Duplicate détruit !"); Destroy(gameObject); return; }
        Instance = this;
        Debug.Log("[GridManager] Instance assignée OK");
    }

    private void OnEnable()
    {
        Debug.Log("[GridManager] OnEnable() — abonnement EventBus");
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
        EventBus.Subscribe<OnLevelUp>(OnLevelUp);
        SaveSystem.Register(this);              // chantier 6b
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
        EventBus.Unsubscribe<OnLevelUp>(OnLevelUp);
        SaveSystem.Unregister(this);            // chantier 6b
    }

    // ─── Handlers EventBus ────────────────────────────────────────────────────
    private void OnRunStarted(OnRunStarted evt)
    {
        Debug.Log("[GridManager] OnRunStarted reçu — appel InitializeGrid()");
        InitializeGrid();
    }

    private bool _isExtending = false;

    private void OnLevelUp(OnLevelUp evt)
    {
        if (evt.NewLevel > _currentLevel)
            StartCoroutine(ExtendGridSequence(_currentLevel + 1, evt.NewLevel));
    }

    // Étale les extensions niveau par niveau — une par frame
    // Évite le freeze d'un OnLevelUp massif (ex: niveau 1→10 en un clic)
    private System.Collections.IEnumerator ExtendGridSequence(int fromLevel, int toLevel)
    {
        if (_isExtending) yield break;
        _isExtending = true;
        try
        {
            for (int lvl = fromLevel; lvl <= toLevel; lvl++)
            {
                yield return null;
                ExtendGrid(lvl);
                // Attentes BORNEES (~300 frames) : si un spawn/fog reste bloqué, on ne gèle
                // PAS le déploiement — on continue vers le niveau suivant pour toujours
                // atteindre le niveau max.
                int guard = 0;
                while (MainGrid.Instance?.IsSpawning == true && guard++ < 300)
                    yield return null;
                var fog = FogOfWar.Instance;
                if (fog != null)
                {
                    guard = 0;
                    while (fog.IsBuilding && guard++ < 300)
                        yield return null;
                }
            }
        }
        finally
        {
            // GARANTIE : _isExtending toujours relâché, même si ExtendGrid lève une
            // exception — sinon il restait true et tout OnLevelUp suivant était ignoré
            // (déploiement gelé). Au prochain gain d'XP, la séquence reprend proprement.
            _isExtending = false;
        }
        Debug.Log("[DBG] ExtendSequence DONE");
    }

    // ─── Publication étalée des cases révélées ────────────────────────────────
    private const int _revealBatchSize = 25;
    // Compteur au lieu de bool — évite la condition de course
    // entre deux batches successifs (yield return null entre chaque)
    private int _batchesInFlight = 0;
    public bool IsPublishingBatch => _batchesInFlight > 0;
    // Buffer réutilisable pour éviter new List à chaque batch
    private static readonly System.Collections.Generic.List<Cell> _batchBuffer
        = new System.Collections.Generic.List<Cell>(25);
    // Buffer de copie pour PublishRevealedBatches — évite new List(revealed)
    private static readonly System.Collections.Generic.List<Cell> _revealedCopy
        = new System.Collections.Generic.List<Cell>(512);

    private System.Collections.IEnumerator PublishRevealedBatches(
        System.Collections.Generic.List<Cell> cells)
    {
        _batchesInFlight++;
        int total = cells.Count;
        int i = 0;
        while (i < total)
        {
            int end = Mathf.Min(i + _revealBatchSize, total);
            // Réutiliser le buffer au lieu de GetRange (qui alloue une nouvelle liste)
            _batchBuffer.Clear();
            for (int j = i; j < end; j++)
                _batchBuffer.Add(cells[j]);
            EventBus.Publish(new OnCellsRevealed { Cells = _batchBuffer });
            i = end;
            if (i < total)
                yield return null;
        }
        _batchesInFlight--;
        // Vérification archers une seule fois après tout le batch
        EventBus.Publish(new OnCellsRevealed { Cells = cells });
    }

    // ─── Initialisation ───────────────────────────────────────────────────────
    public void InitializeGrid()
    {
        Debug.Log("[GridManager] InitializeGrid() démarré");
        var gm = GameManager.Instance;
        if (gm == null) { Debug.LogError("[GridManager] GameManager.Instance est NULL !"); return; }
        _currentWidth = gm.StartGridWidth;
        _currentHeight = gm.StartGridHeight;
        _currentLevel = 1;
        _firstClickDone = false;

        _rng = _randomSeed != 0
            ? new System.Random(_randomSeed)
            : new System.Random();

        // DOIT correspondre a PlayerStats._maxLevel (Inspector) : ce tableau de donnees
        // _grid est dimensionne une fois pour la hauteur MAX (tous niveaux). Si ce
        // nombre est plus petit que le niveau max reel, les rangees des niveaux
        // superieurs deborderaient _grid. (Les vues _cellViews, elles, s agrandissent
        // a la demande cote MainGrid.)
        int maxLevel = 15;
        int maxHeight = gm.StartGridHeight + gm.GridHeightExtensionPerLevel * maxLevel;
        _grid = new Cell[_currentWidth, maxHeight];
        // _cellViews géré par MainGrid

        // Génération directe — fiable, pas de coroutine
        Debug.Log("[GridManager] InitializeGrid terminé — appel GenerateGrid()");
        GenerateGrid();
    }

    // ─── Génération de la grille ──────────────────────────────────────────────
    private void GenerateGrid()
    {
        Debug.Log("[GridManager] GenerateGrid() démarré");
        // Mode Debug — appliquer les paramètres dev
        var gmc = GameModeConfig.Instance;
        if (gmc != null && gmc.IsDebug)
        {
            _baseDangerRatio = gmc.DebugDangerRatio;
            Debug.Log($"[GridManager] Debug: dangerRatio={_baseDangerRatio}");
        }

        MainGrid.Instance?.ClearVisuals();

        // Nettoyer les enfants de GridManager (EnemyInstances, TrapInstances spawnés ici)
        for (int i = transform.childCount - 1; i >= 0; i--)
            Destroy(transform.GetChild(i).gameObject);

        ClearReservedZones();

        // Tableaux pré-alloués dans InitializeGrid — ne pas recréer
        // Réinitialiser seulement la zone active
        for (int x = 0; x < _currentWidth; x++)
            for (int y = 0; y < _currentHeight; y++)
            {
                _grid[x, y] = new Cell(x, y, BiomeType.Forest);
                // _cellViews[x, y] = null; → géré par MainGrid
            }

        //Debug.Log($"<color=#00FF88>[GridManager]</color> Grille créée {_currentWidth}×{_currentHeight}");

        // Publie OnGridDataReady : ShepherdFarmSpawner peut maintenant
        // reserver des zones (biome Prairie + exclusion dangers)
        EventBus.Publish(new OnGridDataReady { Width = _currentWidth, Height = _currentHeight });

        // 2. Instancier les visuels (apres reservations de zones)
        // OnGridGenerated publié à la fin de SpawnInitialCellViewsAsync
        Debug.Log($"[GridManager] GenerateGrid terminé — MainGrid.Instance={(MainGrid.Instance != null ? "OK" : "NULL")} — appel StartSpawning(0,{_currentHeight})");
        if (MainGrid.Instance == null)
        {
            Debug.LogError("[GridManager] ❌ MainGrid.Instance est NULL ! La scène MainGrid n'est probablement pas encore chargée.");
            return;
        }
        MainGrid.Instance.StartSpawning(0, _currentHeight, true, _currentLevel);
    }

    // ─── Placement des dangers (après premier clic) ───────────────────────────
    // Buffer statique réutilisable pour les exclusions de PlaceDangers
    private static readonly HashSet<(int, int)> _excludedBuffer = new HashSet<(int, int)>();

    public void PlaceDangers(int safeX, int safeY)
    {
        // Cases exclues : la case cliquée et ses 8 voisines
        _excludedBuffer.Clear();
        _excludedBuffer.Add((safeX, safeY));
        var excludedPositions = _excludedBuffer;
        foreach (var (dx, dy) in GetAllDirections())
        {
            int nx = safeX + dx, ny = safeY + dy;
            if (MinesweeperLogic.IsInBounds(nx, ny, _currentWidth, _currentHeight))
                excludedPositions.Add((nx, ny));
        }

        // Ajouter les cases reservees (ferme, PNJ) aux exclusions des dangers
        foreach (var pos in _reservedCells)
            excludedPositions.Add(pos);

        float dangerRatio = _baseDangerRatio + (_currentLevel - 1) * _dangerRatioIncreasePerLevel;
        int totalCells = _currentWidth * _currentHeight;
        int dangerCount = Mathf.RoundToInt(totalCells * dangerRatio);

        // Placer les trésors d'abord
        int treasureCount = Mathf.RoundToInt(totalCells * _treasureRatio);
        int trapCount = Mathf.RoundToInt(totalCells * _trapRatio);

        // Construire la liste disponible UNE FOIS pour tous les placements
        var available = GetAvailableCells(excludedPositions);
        Shuffle(available);
        PlaceContentFromList(treasureCount, available, PlaceTreasure);
        PlaceContentFromList(trapCount, available, cell => cell.Content = CellContent.Trap);
        PlaceEnemiesRandom(dangerCount, excludedPositions);

        // Calcul des adjacences — obligatoire mais on évite CountTotal séparé
        MinesweeperLogic.ComputeAllAdjacencies(_grid, _currentWidth, _currentHeight);

        // Compter les dangers en même temps que l'adjacence — pas de double boucle
        _totalDangers = 0;
        for (int cx = 0; cx < _currentWidth; cx++)
            for (int cy = 0; cy < _currentHeight; cy++)
                if (_grid[cx, cy] != null && _grid[cx, cy].CountsAsAdjacentDanger)
                    _totalDangers++;
        _revealedSafeCount = 0;

        //Debug.Log($"<color=#00FF88>[GridManager]</color> Dangers placés: {_totalDangers} ({dangerRatio:P0})");
    }

    private void PlaceEnemiesRandom(int count, HashSet<(int, int)> excluded)
    {
        var availableCells = GetAvailableCells(excluded);
        Shuffle(availableCells);

        // SpawnTable forêt (par défaut)
        var spawnConfig = _spawnTable?.GetConfig(_currentLevel);

        // SpawnTable plage (depuis BiomeDatabase)
        LevelSpawnConfig beachConfig = null;
        if (_biomeDatabase != null)
        {
            var beachTable = _biomeDatabase.GetEnemyTable(BiomeType.Beach);
            if (beachTable != null)
                beachConfig = beachTable.GetConfig(_currentLevel);
        }

        // Fallback legacy si pas de SpawnTable assignée
        var legacyTypes = new[]
        {
            CellContent.Enemy_Wolf,
            CellContent.Enemy_Wolf,
            CellContent.Enemy_Wolf,
            CellContent.Enemy_Bear,
        };

        int placed = 0;
        foreach (var cell in availableCells)
        {
            if (placed >= count) break;
            if (cell.Content != CellContent.Empty) continue;

            // Choisir la SpawnTable selon le biome de la case
            var config = (cell.Biome == BiomeType.Beach && beachConfig != null)
                ? beachConfig : spawnConfig;

            CellContent type;
            // Chantier ④ 4e : on tire l ENTREE, pour recuperer aussi l identifiant
            // texte. Sans lui, un ennemi en CellContent.Enemy serait indistinguable
            // de tous les autres.
            string rolledId = null;

            if (config != null)
            {
                int attempts = 0;
                SpawnEntry entry;
                do
                {
                    entry = config.RollEntry();
                    type = entry != null ? entry.content : CellContent.Enemy_Wolf;
                    attempts++;
                } while (type == CellContent.Trap && attempts < 10);

                if (type == CellContent.Trap)
                {
                    type = CellContent.Enemy_Wolf;
                    entry = null;               // le repli n est pas l entree tiree
                }

                rolledId = entry != null ? entry.enemyId : null;
            }
            else
            {
                type = legacyTypes[_rng.Next(legacyTypes.Length)];
            }

            // Content AVANT EnemyId : affecter Content efface EnemyId (cf. Cell.Content).
            cell.Content = type;
            cell.EnemyId = rolledId;
            placed++;
        }

        if (spawnConfig == null)
            Debug.LogWarning("[GridManager] Aucune EnemySpawnTable assignée — fallback");
    }

    private void PlaceContentRandom(int count, HashSet<(int, int)> excluded, System.Action<Cell> placer)
    {
        var available = GetAvailableCells(excluded);
        Shuffle(available);
        PlaceContentFromList(count, available, placer);
    }

    private void PlaceContentFromList(int count, System.Collections.Generic.List<Cell> available,
        System.Action<Cell> placer)
    {
        int placed = 0;
        foreach (var cell in available)
        {
            if (placed >= count) break;
            if (cell.Content != CellContent.Empty) continue;
            placer(cell);
            placed++;
        }
    }

    private static readonly CellContent[] _treasureTypes =
    {
        CellContent.Treasure_Campfire,
        CellContent.Treasure_Campfire,
        CellContent.Treasure_Flower,
        CellContent.Treasure_Chest,
        CellContent.Treasure_Scroll
    };

    private void PlaceTreasure(Cell cell)
    {
        cell.Content = _treasureTypes[_rng.Next(_treasureTypes.Length)];
    }

    // ─── Révélation d'une case ────────────────────────────────────────────────
    public RevealResult RevealCell(int x, int y)
    {
        // 6m-2 : monde en cours de chargement — grille pas encore générée OU save
        // auto initiale pas encore écrite. Aucun clic n'agit tant que le monde n'est
        // pas prêt : le premier clic attend la fin du déploiement + de l'autosave.
        if (!AutoSave.WorldReady) return RevealResult.AlreadyRevealed;

        // Grille pas encore prête (InitializeAsync en cours)
        if (_grid == null) return RevealResult.AlreadyRevealed;
        if (!MinesweeperLogic.IsInBounds(x, y, _currentWidth, _currentHeight))
            return RevealResult.AlreadyRevealed;

        var cell = _grid[x, y];
        if (cell == null) return RevealResult.AlreadyRevealed;
        if (cell.IsRevealed) return RevealResult.AlreadyRevealed;
        if (cell.IsFlagged) return RevealResult.Flagged;
        if (cell.IsMountainReserved || cell.IsCoastWater) return RevealResult.AlreadyRevealed;

        // Premier clic : placement des dangers MAINTENANT
        if (!_firstClickDone)
        {
            _firstClickDone = true;
            PlaceDangers(x, y);
            // Rafraîchir seulement les voisins du clic — pas toute la grille
            // Les autres cases sont encore Hidden et ne changent pas
            RequestViewRefreshNeighbours(x, y);
            EventBus.Publish(new OnFirstClick { X = x, Y = y });
        }

        // Vérification du contenu
        if (cell.IsDangerous || cell.IsBoss)
        {
            cell.Reveal();
            RequestViewRefresh(x, y);
            EventBus.Publish(new OnCellsRevealed { Cells = new System.Collections.Generic.List<Cell> { cell } });

            if (cell.IsBoss)
            {
                EventBus.Publish(new OnBossRevealed { X = x, Y = y });
                return RevealResult.BossFound;
            }

            // Les degats sont geres par EnemyInstance via son animation d'attaque
            // GridManager ne publie plus OnPlayerDamaged pour les ennemis
            EventBus.Publish(new OnXPGained { Amount = cell.XPValue });
            return RevealResult.EnemyHit;
        }

        if (cell.IsTrap)
        {
            cell.Reveal();
            RequestViewRefresh(x, y);
            EventBus.Publish(new OnCellsRevealed { Cells = new System.Collections.Generic.List<Cell> { cell } });
            // Les degats sont geres par TrapInstance quand le heros marche dessus
            // Ne plus appliquer de degats ici

            // TrapInstance spawne automatiquement par CellView.ShowRevealed
            // Revele zone autour du piege
            var cascadeFromTrap = MinesweeperLogic.FloodFill(_grid, x, y, _currentWidth, _currentHeight);
            foreach (var c in cascadeFromTrap) RequestViewRefresh(c.X, c.Y);
            return RevealResult.TrapTriggered;
        }

        if (cell.IsTreasure)
        {
            cell.Reveal();
            RequestViewRefresh(x, y);
            EventBus.Publish(new OnCellsRevealed { Cells = new System.Collections.Generic.List<Cell> { cell } });
            EventBus.Publish(new OnItemCollected { ItemId = EnumNameCache.Get(cell.Content) });
            EventBus.Publish(new OnXPGained { Amount = cell.XPValue });
            return RevealResult.TreasureFound;
        }

        // Case vide ou chiffre : flood fill
        var revealed = MinesweeperLogic.FloodFill(_grid, x, y, _currentWidth, _currentHeight);
        int totalXP = 0;
        foreach (var c in revealed)
        {
            RequestViewRefresh(c.X, c.Y);
            _revealedSafeCount++;
            if (c.IsEmpty) totalXP += c.XPValue;
        }
        if (totalXP > 0)
            EventBus.Publish(new OnXPGained { Amount = totalXP });
        RequestViewFlush();
        // Étaler OnCellsRevealed sur plusieurs frames pour fog/PNJ/loot/archers
        if (revealed.Count > 0)
            _revealedCopy.Clear();
        _revealedCopy.AddRange(revealed);
        StartCoroutine(PublishRevealedBatches(_revealedCopy));

        return revealed.Count > 0 ? RevealResult.Empty : RevealResult.Number;
    }

    // ─── Pose / Enlève un flag ────────────────────────────────────────────────
    public void ToggleFlag(int x, int y)
    {
        if (!MinesweeperLogic.IsInBounds(x, y, _currentWidth, _currentHeight)) return;
        var cell = _grid[x, y];
        if (cell.IsRevealed) return;

        cell.ToggleFlag();
        RequestViewRefresh(x, y);
        EventBus.Publish(new OnCellFlagged { X = x, Y = y, IsFlagged = cell.IsFlagged });
    }

    // ─── Chord Click ──────────────────────────────────────────────────────────
    public void TryChordClick(int x, int y)
    {
        var chordRevealed = MinesweeperLogic.TryChordClick(_grid, x, y, _currentWidth, _currentHeight);
        if (chordRevealed == null) return;

        foreach (var cell in chordRevealed)
        {
            RequestViewRefresh(cell.X, cell.Y);
            if (cell.IsDangerous)
                EventBus.Publish(new OnPlayerDamaged { Damage = cell.DamageOnReveal, CurrentHP = 0, MaxHP = 0 });
        }
    }

    // ─── Extension de grille (Level Up) ───────────────────────────────────────
    // Agrandit _grid si la hauteur demandée dépasse sa capacité actuelle. Préserve
    // toutes les cellules existantes (dont leur état révélé). Permet au jeu de s'étendre
    // vers le haut sans limite de niveau, sans jamais écrire hors bornes. La marge
    // (×1,5) évite de réallouer à chaque niveau.
    private void EnsureGridCapacity(int requiredHeight)
    {
        int cap = _grid.GetLength(1);
        if (requiredHeight <= cap) return;

        int newCap = Mathf.Max(requiredHeight, cap + cap / 2);
        var bigger = new Cell[_currentWidth, newCap];
        for (int x = 0; x < _currentWidth; x++)
            for (int y = 0; y < cap; y++)
                bigger[x, y] = _grid[x, y];
        _grid = bigger;
    }

    public void ExtendGrid(int newLevel)
    {
        int oldHeight = _currentHeight;
        int newHeight = oldHeight + GameManager.Instance.GridHeightExtensionPerLevel;

        // FIX dépassement : le jeu s'étend indéfiniment vers le haut, mais _grid était
        // pré-alloué pour maxLevel=10 seulement (InitializeGrid). Passé ce cap, cette
        // boucle écrivait hors du tableau → IndexOutOfRangeException ; pire, _currentHeight
        // avait déjà été incrémenté, laissant la grille corrompue (hauteur annoncée >
        // taille réelle) → tout reveal / déplacement d'ennemi (ComputeAllAdjacencies)
        // replantait ensuite, bloquant le fog. On garantit la capacité AVANT d'écrire,
        // et on n'avance _currentHeight qu'une fois la place assurée.
        EnsureGridCapacity(newHeight);

        _currentHeight = newHeight;
        _currentLevel = newLevel;

        // Initialiser seulement les nouvelles cellules (le tableau a désormais la place)
        for (int x = 0; x < _currentWidth; x++)
            for (int y = oldHeight; y < _currentHeight; y++)
                _grid[x, y] = new Cell(x, y, BiomeType.Forest);

        // Publie avant placement dangers - permet aux spawners de reserver leurs zones
        EventBus.Publish(new OnGridExtending
        {
            OldHeight = oldHeight,
            NewHeight = _currentHeight,
            Level = newLevel,
            Width = _currentWidth
        });

        // Placer les dangers (les zones reservees sont deja dans _reservedCells)
        // Réutiliser le buffer statique au lieu de new HashSet
        _excludedBuffer.Clear();
        PlaceEnemiesInRange(oldHeight, _currentHeight, _excludedBuffer);
        int adjStart = Mathf.Max(0, oldHeight - 1);
        MinesweeperLogic.ComputeAdjacenciesInRange(_grid, _currentWidth, _currentHeight,
            adjStart, _currentHeight);
        MainGrid.Instance?.StartSpawning(oldHeight, _currentHeight, false, newLevel);
    }

    private void PlaceEnemiesInRange(int yStart, int yEnd, HashSet<(int, int)> excluded)
    {
        // Ajouter les cases reservees (ferme, PNJ) aux exclusions des dangers
        foreach (var pos in _reservedCells)
            excluded.Add(pos);

        float dangerRatio = _baseDangerRatio + (_currentLevel - 1) * _dangerRatioIncreasePerLevel;
        int cellCount = _currentWidth * (yEnd - yStart);
        int dangerCount = Mathf.RoundToInt(cellCount * dangerRatio);

        _availableCellsBuffer.Clear();
        var available = _availableCellsBuffer;
        for (int x = 0; x < _currentWidth; x++)
            for (int y = yStart; y < yEnd; y++)
                if (!excluded.Contains((x, y))) available.Add(_grid[x, y]);

        var spawnConfig = _spawnTable?.GetConfig(_currentLevel);
        var legacyTypes = new[] { CellContent.Enemy_Wolf };

        Shuffle(available);
        int placed = 0;
        foreach (var cell in available)
        {
            if (placed >= dangerCount) break;
            if (cell.Content != CellContent.Empty) continue;

            CellContent type;
            string rolledId = null;         // chantier ④ 4e, cf. l autre site de tirage

            if (spawnConfig != null)
            {
                int attempts = 0;
                SpawnEntry entry;
                do
                {
                    entry = spawnConfig.RollEntry();
                    type = entry != null ? entry.content : CellContent.Enemy_Wolf;
                    attempts++;
                }
                while (type == CellContent.Trap && attempts < 10);

                if (type == CellContent.Trap) { type = CellContent.Enemy_Wolf; entry = null; }
                rolledId = entry != null ? entry.enemyId : null;
            }
            else
                type = legacyTypes[_rng.Next(legacyTypes.Length)];

            cell.Content = type;            // AVANT EnemyId (cf. Cell.Content)
            cell.EnemyId = rolledId;
            placed++;
        }
    }

    // ─── Visuals ──────────────────────────────────────────────────────────────
    // ─── Spawn étalé via Update — Queue pour gérer les niveaux dans l'ordre ─


    // ─── Utilitaires ──────────────────────────────────────────────────────────
    /// <summary>
    /// Appele par EnemyInstance quand un ennemi est vaincu.
    /// Retire l'ennemi de la grille et recalcule les adjacences.
    /// </summary>
    public void OnEnemyDefeated(int x, int y)
    {
        var cell = GetCell(x, y);
        if (cell == null) return;

        // Vide la case - l'ennemi n'est plus la
        cell.Content = CellContent.Empty;

        // Recalcule toutes les adjacences
        MinesweeperLogic.ComputeAllAdjacencies(_grid, _currentWidth, _currentHeight);

        // Rafraichit les visuels des cases autour
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                RequestViewRefresh(x + dx, y + dy);

        //Debug.Log("<color=#00FF88>[GridManager]</color> Ennemi vaincu en (" + x + "," + y + ") - adjacences mises a jour");
    }

    /// <summary>
    /// Deplace le contenu ennemi d'une case a une autre.
    /// Utilise par EnemyRoamingSystem pour les rondes d'ennemis.
    /// Swap le CellContent, recalcule les adjacences, rafraichit les vues.
    /// Note : ne deplace PAS l'EnemyInstance (GO visuel) — c'est le role
    /// de EnemyRoamingSystem apres cet appel.
    /// </summary>
    public void MoveEnemyOnGrid(int fromX, int fromY, int toX, int toY)
    {
        var fromCell = GetCell(fromX, fromY);
        var toCell = GetCell(toX, toY);
        if (fromCell == null || toCell == null) return;

        // Swap du contenu — ORDRE IMPORTANT (chantier ④ 4d).
        //
        // L identifiant doit VOYAGER avec le contenu : sans ca, un ennemi designe par
        // identifiant texte perdrait son identite au premier decalage de grille, et
        // retomberait silencieusement sur sa valeur d enum.
        //
        // Content AVANT EnemyId, parce que l affectation de Content efface EnemyId
        // quand le nouveau contenu n est pas un ennemi (voir Cell.Content).
        CellContent content = fromCell.Content;
        string movedId = fromCell.EnemyId;

        toCell.Content = content;
        toCell.EnemyId = movedId;

        fromCell.Content = CellContent.Empty;   // efface aussi fromCell.EnemyId

        // ─── 6g2 : L OBJET SUIT LA DONNEE, QUOI QU IL ARRIVE ───
        //
        // Ce qui suit rafraichit les vues, et une vue dont la case porte un ennemi
        // en cree un si personne ne reclame cette case. Si l appelant a deplace la
        // donnee SANS deplacer l objet, la case d arrivee est donc, l espace d un
        // appel, un ennemi que personne ne reclame : la vue y fait naitre un CLONE.
        //
        // C est ce qui se passait a chaque deplacement de combat. EnemyInstance
        // .MoveOnGrid corrige l ordre a l appel, mais la regle ne doit pas dependre
        // de la discipline de l appelant : on la tient ICI, au seul endroit par
        // lequel passe tout deplacement de donnee.
        //
        // Un ennemi encore cache n a pas d objet : AliveAt renvoie null, et rien ne
        // se passe — c est le cas normal des rondes d ennemis non reveles.
        var stray = EnemyInstance.AliveAt(fromX, fromY, GridLayer.Surface);   // 6h1
        if (stray != null) stray.SetGridPosition(toX, toY);

        // Recalculer toutes les adjacences
        MinesweeperLogic.ComputeAllAdjacencies(_grid, _currentWidth, _currentHeight);

        // Rafraichir les vues des cases revelees autour des deux positions
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                RequestViewRefresh(fromX + dx, fromY + dy);
                RequestViewRefresh(toX + dx, toY + dy);
            }
    }

    public Cell GetCell(int x, int y)
    {
        if (!MinesweeperLogic.IsInBounds(x, y, _currentWidth, _currentHeight)) return null;
        return _grid[x, y];
    }

    private static readonly List<Cell> _availableCellsBuffer = new List<Cell>(512);

    private List<Cell> GetAvailableCells(HashSet<(int, int)> excluded)
    {
        _availableCellsBuffer.Clear();
        var list = _availableCellsBuffer;
        for (int x = 0; x < _currentWidth; x++)
            for (int y = 0; y < _currentHeight; y++)
            {
                if (excluded.Contains((x, y))) continue;
                var cell = _grid[x, y];
                if (cell.IsMountainReserved || cell.IsCoastWater) continue;
                list.Add(cell);
            }
        return list;
    }

    private void Shuffle<T>(List<T> list)
    {
        int n = list.Count;
        while (n > 1)
        {
            n--;
            int k = _rng.Next(n + 1);
            (list[k], list[n]) = (list[n], list[k]);
        }
    }

    private static (int dx, int dy)[] GetAllDirections() => new[]
    {
        (-1,-1),(0,-1),(1,-1),(-1,0),(1,0),(-1,1),(0,1),(1,1)
    };

    // ─── Debug Gizmos ─────────────────────────────────────────────────────────
    private void OnDrawGizmos()
    {
        if (_grid == null) return;
        float step = CellStep;
        Gizmos.color = new Color(0f, 1f, 0.5f, 0.1f);
        Gizmos.DrawWireCube(
            new Vector3(_currentWidth * step * 0.5f, _currentHeight * step * 0.5f, 0),
            new Vector3(_currentWidth * step, _currentHeight * step, 0)
        );
    }

    // =========================================================================
    // Sauvegarde du MONDE (chantier 6b)
    // =========================================================================
    //
    // ─── POURQUOI L ETAT ET PAS LA GRAINE ───
    //
    // Voir l en-tete de SaveSystem : 73 tirages aleatoires repartis sur 9 strategies
    // de graine, dont deux non reproductibles. On ecrit donc le contenu REEL des cases.
    //
    // ─── POURQUOI DES TABLEAUX PARALLELES ───
    //
    // Un objet JSON par case donnerait des milliers d accolades et de noms de champs
    // repetes. Sept tableaux a plat, un par propriete, disent la meme chose en
    // beaucoup moins de place. L ordre est toujours x d abord puis y : index = x * height + y.
    //
    // ─── PAS DE TEMPETE D EVENEMENTS, ET POURQUOI ───
    //
    // Cell.Reveal, ForceReveal et ToggleFlag ne publient RIEN : ils posent l etat.
    // Ce sont GridManager.RevealCell et le FloodFill qui publient OnCellsRevealed.
    // Restaurer en ecrivant l etat des cases directement ne declenche donc aucun
    // evenement, et le gel redoute n a pas lieu d etre. On redessine ensuite en UNE
    // fois, par MainGrid.RefreshAllCellViews et FogOfWar.RefreshAll.
    //
    // ─── CE QUE 6b NE FAIT PAS ENCORE ───
    //
    // Seule la grille de SURFACE. Grottes, interieur et arene ont leur propre grille.
    // Les ennemis sont recrees par les vues depuis le contenu des cases, donc a
    // PLEINE VIE : leurs points de vie en cours sont du ressort de la 6c, comme
    // l inventaire et les objets au sol.

    /// <summary>Etat de la grille de surface, tel qu il est ecrit dans le fichier.</summary>
    [System.Serializable]
    public class GridSave
    {
        public int width;
        public int height;
        public int level;

        // Tableaux paralleles, index = x * height + y.
        public int[] content;            // CellContent
        public string[] enemyId;         // identifiant texte, null pour les 11 historiques
        public int[] state;              // CellState
        public int[] adjacent;           // AdjacentDangerCount
        public int[] terrain;            // TerrainType
        public int[] biome;              // BiomeType
        public int[] flags;              // bits : 1 montagne reservee, 2 plateau, 4 eau

        // 6m-2 : le premier clic a-t-il DÉJÀ été fait (dangers placés) ? Indispensable
        // pour la save auto initiale, prise AVANT le premier clic : sans ce champ,
        // _firstClickDone restait à true (hérité de la partie précédente) après un
        // « Continuer », et le clic suivant ne plaçait jamais les dangers → grille
        // corrompue (aucun danger) et héros jamais repositionné.
        public bool firstClickDone;
    }

    public string SaveId => "world.grid";

    /// <summary>10 : le monde, apres le joueur et avant les entites qui vivent dessus.</summary>
    public int RestoreOrder => 10;

    public object CaptureState()
    {
        if (_grid == null) return null;      // rien a dire : grille pas encore generee

        int w = _currentWidth, h = _currentHeight;
        int n = w * h;

        var d = new GridSave
        {
            width = w,
            height = h,
            level = _currentLevel,
            content = new int[n],
            enemyId = new string[n],
            state = new int[n],
            adjacent = new int[n],
            terrain = new int[n],
            biome = new int[n],
            flags = new int[n],
            firstClickDone = _firstClickDone
        };

        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
            {
                var c = _grid[x, y];
                int i = x * h + y;
                if (c == null) continue;

                d.content[i] = (int)c.Content;
                d.enemyId[i] = c.EnemyId;
                d.state[i] = (int)c.State;
                d.adjacent[i] = c.AdjacentDangerCount;
                d.terrain[i] = (int)c.Terrain;
                d.biome[i] = (int)c.Biome;
                d.flags[i] = (c.IsMountainReserved ? 1 : 0)
                           | (c.IsMountainPlateau ? 2 : 0)
                           | (c.IsCoastWater ? 4 : 0);
            }

        return d;
    }

    public void RestoreState(SaveState state)
    {
        if (state.IsEmpty) return;          // pas de grille dans ce fichier : ne rien casser

        var d = state.As<GridSave>();
        if (d.content == null || d.width <= 0 || d.height <= 0)
        {
            Debug.LogWarning("[Save] world.grid : morceau vide ou illisible, grille inchangee.");
            return;
        }

        // La grille doit exister ET avoir la bonne largeur. Le tableau est alloue a la
        // hauteur MAXIMALE, tous niveaux confondus, donc une hauteur sauvegardee plus
        // petite se restaure sans probleme ; une largeur differente, non — ce serait
        // une sauvegarde faite avec une autre configuration de depart.
        if (_grid == null)
        {
            Debug.LogError("[Save] world.grid : la grille n existe pas encore. Charger " +
                           "une partie avant que le monde soit genere n est pas encore " +
                           "gere : il faudra enchainer generation puis restauration.");
            return;
        }
        if (_grid.GetLength(0) != d.width || _grid.GetLength(1) < d.height)
        {
            Debug.LogError($"[Save] world.grid : taille incompatible. Sauvegarde " +
                           $"{d.width}x{d.height}, grille {_grid.GetLength(0)}x" +
                           $"{_grid.GetLength(1)}. Chargement du monde abandonne.");
            return;
        }

        for (int x = 0; x < d.width; x++)
            for (int y = 0; y < d.height; y++)
            {
                var c = _grid[x, y];
                if (c == null) continue;
                int i = x * d.height + y;

                c.Content = (CellContent)d.content[i];      // AVANT EnemyId (cf. Cell.Content)
                c.EnemyId = d.enemyId != null && i < d.enemyId.Length ? d.enemyId[i] : null;
                c.RestoreSavedState((CellState)d.state[i]);
                c.AdjacentDangerCount = d.adjacent != null ? d.adjacent[i] : 0;
                if (d.terrain != null) c.Terrain = (TerrainType)d.terrain[i];
                if (d.biome != null) c.Biome = (BiomeType)d.biome[i];

                int f = d.flags != null ? d.flags[i] : 0;
                c.IsMountainReserved = (f & 1) != 0;
                c.IsMountainPlateau = (f & 2) != 0;
                c.IsCoastWater = (f & 4) != 0;
            }

        _currentWidth = d.width;
        _currentHeight = d.height;
        _currentLevel = d.level > 0 ? d.level : 1;

        // 6m-2 : restaurer l'état du premier clic. Pour la save auto initiale il vaut
        // false → le prochain clic sera bien traité comme le PREMIER (placement des
        // dangers + publication d'OnFirstClick → le héros apparaît à la case cliquée).
        _firstClickDone = d.firstClickDone;

        // ─── Reconcilier les ennemis AVANT de redessiner ─────────────────────
        //
        // Voir ReconcileEnemies : on garde ceux que leur case reclame encore, on ne
        // detruit que les autres. Fait apres l ecriture des cases, puisque c est
        // elle qui dit qui doit rester.
        ReconcileEnemies();

        // ─── Redessiner, en UNE fois et dans cet ordre ───────────────────────
        //
        // Aucun evenement par case n a ete publie — c est tout l interet d ecrire
        // l etat directement — mais ca veut dire que RIEN ne s est mis a jour tout
        // seul. Il faut donc redessiner explicitement les quatre choses qui, en jeu
        // normal, reagissent a une revelation :

        // 0. 6m-2 : si la grille restaurée est plus courte que ce qui est affiché
        //    (autosave niveau 1 après être monté plus haut), détruire les vues des
        //    rangées au-dessus — sinon leur décor (sol/arbres/palmiers) reste orphelin.
        MainGrid.Instance?.ClearViewsAtAndAbove(d.height);

        // 1. les vues de case : contenu, chiffre, icone, ennemi
        MainGrid.Instance?.RefreshAllCellViews();

        // 2. la composition des arbres, qui se calcule PAR COLONNE et non par case.
        //    Sans ca, la canopee garde les ouvertures de l etat d avant le chargement.
        MainGrid.Instance?.RefreshAllTreeColumns();

        // 3. le brouillard
        // 6m-2 : reconstruction COMPLÈTE (pas un simple RefreshAll). Après un
        // « Continuer », les overlays de brouillard d'avant la mort sont périmés —
        // sans quoi des cases redevenues cachées restaient sans brouillard et leur
        // fond « hidden ground » transparaissait (contour de la zone découverte,
        // s'accumulant à chaque mort). RebuildFor repart de zéro pour la taille restaurée.
        FogOfWar.Instance?.RebuildFor(d.width, d.height);

        // 4. les objets de monde — maisons, campements, marchands, fermes. Leur verrou
        //    de revelation est a sens unique en jeu ; ResyncAll le relit dans les deux
        //    sens, sinon un objet decouvert entre la sauvegarde et le chargement
        //    restait visible sur une case redevenue cachee.
        int resynced = WorldObject.ResyncAll();

        Debug.Log($"[Save] world.grid restaure : {d.width}x{d.height}, niveau " +
                  $"{_currentLevel}. Vues, arbres et brouillard redessines, " +
                  $"{resynced} objet(s) de monde realigne(s).");
    }

    /// <summary>
    /// Aligne les ennemis en scene sur les cases restaurees : on GARDE celui que sa
    /// case reclame encore, on detruit les autres.
    ///
    /// ─── LE BUG QUE CECI CORRIGE ───
    ///
    /// La version precedente detruisait TOUS les ennemis et comptait sur les vues
    /// pour les recreer. Ca ne marchait que pour les ennemis deja morts, et voici
    /// pourquoi : **Destroy est DIFFERE par Unity**. L objet n est detruit qu en fin
    /// d image, donc pendant RefreshAllCellViews, juste apres, la vue voit encore son
    /// « _enemyInstance != null », se garde de respawner — et l ennemi disparait pour
    /// de bon en fin d image.
    ///
    /// D ou l asymetrie observee : un ennemi TUE avant le chargement avait une
    /// reference reellement nulle, donc il revenait ; un ennemi VIVANT disparaissait.
    ///
    /// ─── POURQUOI RECONCILIER PLUTOT QUE RECREER ───
    ///
    /// Un ennemi que sa case reclame encore n a aucune raison d etre detruit puis
    /// recree : le garder evite le probleme de la destruction differee, epargne un
    /// cycle de destruction/instanciation par ennemi, et conserve naturellement tout
    /// ce qu Initialize ne saurait pas remettre.
    ///
    /// On ne detruit donc que ceux dont la case ne veut plus : case redevenue cachee,
    /// videe, ou qui porte maintenant un autre ennemi.
    ///
    /// ─── CE QUE LA 6e AVAIT MANQUE, ET QUE LA 6f CORRIGE ───
    ///
    /// Reconcilier ne suffisait pas : les ennemis vivants disparaissaient encore, et
    /// leur case restait infranchissable. Deux causes, toutes deux hors d ici.
    ///
    /// 1. L identite ne se comparait pas. « Pas d identifiant » s ecrivait de deux
    ///    facons — null cote ennemi (la conversion implicite depuis CellContent), ""
    ///    cote case (SpawnEntry.enemyId, un champ texte d inspecteur n est jamais
    ///    null). Or "" == null est faux : AUCUN ennemi issu d une table de spawn
    ///    n etait reconnu, donc tous etaient retires. Corrige a la source, dans le
    ///    setter de Cell.EnemyId et le constructeur d EnemyRef.
    ///
    /// 2. Un ennemi retire bloquait sa propre case. Les vues refusent de creer un
    ///    doublon en balayant EnemyInstance.All — ou l ennemi detruit figurait
    ///    encore, Destroy etant differe. D ou EnemyInstance.DespawnNow, qui quitte
    ///    la liste immediatement, et la garde auto-reparante des vues.
    ///
    /// Du coup la limite que cette methode s accordait en 6e — une case qui change
    /// de type d ennemi n aurait son nouvel occupant qu au rafraichissement suivant
    /// — n existe plus : la vue peut recreer dans la meme image.
    /// </summary>
    private void ReconcileEnemies()
    {
        var all = EnemyInstance.All;
        if (all == null || all.Count == 0) return;

        // Copie : OnDestroy retire de la liste statique pendant qu on la parcourt.
        var snapshot = all.ToArray();
        int kept = 0, removed = 0;

        for (int i = 0; i < snapshot.Length; i++)
        {
            var ei = snapshot[i];
            if (ei == null) continue;

            int x = ei.GridX, y = ei.GridY;
            Cell c = IsInBounds(x, y) ? _grid[x, y] : null;

            // La case le reclame-t-elle toujours ? Il faut qu elle porte un ennemi,
            // qu elle soit revelee — un ennemi sur une case cachee n a rien a faire
            // la — et que ce soit LE MEME ennemi, type et identifiant compris.
            bool stillWanted = c != null
                            && c.IsEnemy
                            && c.IsRevealed
                            && c.Content == ei.EnemyType
                            && SameEnemyId(c.EnemyId, ei.EnemyId);

            if (stillWanted) { kept++; continue; }

            // 6f : DespawnNow et non Destroy. Destroy est differe a la fin de
            // l image, donc l ennemi retire restait dans EnemyInstance.All pendant
            // le rafraichissement des vues qui suit — et la garde anti-doublon des
            // vues refusait de recreer quoi que ce soit sur sa case.
            ei.DespawnNow();
            removed++;
        }

        if (removed > 0 || kept > 0)
            Debug.Log($"[Save] Ennemis reconcilies : {kept} conserve(s), {removed} retire(s).");
    }

    /// <summary>
    /// Deux identifiants d ennemi designent-ils le meme ? « Aucun identifiant »
    /// s ecrit null, et c est garanti par le setter de Cell.EnemyId et par le
    /// constructeur d EnemyRef depuis la 6f.
    ///
    /// Cette comparaison reste tolerante quand meme, parce que les identifiants
    /// viennent aussi d assets : un champ texte d inspecteur Unity vaut "" et non
    /// null, et c est precisement cette difference qui a fait disparaitre tous les
    /// ennemis vivants au chargement. Une comparaison « == » nue ici serait un
    /// piege a reposer.
    /// </summary>
    private static bool SameEnemyId(string a, string b)
        => string.IsNullOrWhiteSpace(a)
            ? string.IsNullOrWhiteSpace(b)
            : a == b;

}

// ReadOnlyAttribute défini dans Core/ReadOnlyAttribute.cs
