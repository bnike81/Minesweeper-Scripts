using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// MainGrid — Contenu visuel et comportements spécifiques à Grid 0 (surface, altitude 0).
///
/// RÔLE : tout ce qui touche à l'affichage et au contenu propre à la surface.
///   • Spawn et gestion des vues (ForestCellView, MountainCellView) via _cellViews[,]
///   • Queue de spawn étalée sur plusieurs frames (SpawnJob)
///   • Colonnes d'arbres (RefreshTreeColumn, FlushDirtyTreeColumns)
///   • Nettoyage visuel (ClearVisuals)
///   • ForceRevealArcher — comportement surface uniquement
///
/// COMMUNICATION AVEC GridManager :
///   GridManager publie des callbacks statiques (OnCellViewRefreshRequested, etc.)
///   MainGrid s'y abonne et met à jour ses vues en réponse.
///
/// SETUP : GameObject "MainGrid" en scène avec ce script.
///          Assigner _cellPrefab et _biomeDatabase dans l'Inspector.
/// </summary>
public class MainGrid : MonoBehaviour
{
    public static MainGrid Instance { get; private set; }

    // ── Inspector ─────────────────────────────────────────────────────────────

    [Header("Préfabs")]
    [Tooltip("Préfab d'une cellule visuelle (fallback si biome inconnu)")]
    [SerializeField] private GameObject _cellPrefab;
    [SerializeField] private BiomeDatabase _biomeDatabase;

    // ── Vues ──────────────────────────────────────────────────────────────────

    private ICellView[,] _cellViews;

    public ICellView GetCellView(int x, int y)
    {
        var gm = GridManager.Instance;
        if (gm == null || _cellViews == null) return null;
        if (x < 0 || y < 0 || x >= gm.Width || y >= gm.Height) return null;
        return _cellViews[x, y];
    }
    public void SetCellView(int x, int y, ICellView view)
    {
        if (_cellViews == null) return;
        if (x < 0 || y < 0 || x >= _cellViews.GetLength(0) || y >= _cellViews.GetLength(1)) return;
        _cellViews[x, y] = view;
    }
    public void RefreshTreeColumnPublic(int x)
    {
        RefreshTreeColumn(x);
    }

    // ── Queue de spawn ────────────────────────────────────────────────────────

    private struct SpawnJob
    {
        public int yStart, yEnd, level;
        public bool isFull; // true = OnGridGenerated, false = OnGridExtended
    }

    private readonly Queue<SpawnJob> _spawnQueue = new Queue<SpawnJob>();
    private SpawnJob _currentJob;
    private bool _isSpawning;
    private int _spawnX, _spawnY;
    // Spawn immédiat : un job (grille initiale OU chunk d'extension) se termine en UNE
    // frame au lieu de ~40. L'architecture reste identique (boucle Update, file,
    // IsSpawning, publication d'OnGridGenerated/OnGridExtended depuis la boucle) :
    // seul le plafond par frame est levé. Timing des events et dévoilement XP inchangés.
    private const int _spawnPerUpdate = 100000;

    public bool IsSpawning => _isSpawning || _spawnQueue.Count > 0;

    // ── Colonnes d'arbres sales ───────────────────────────────────────────────

    private static readonly HashSet<int> _dirtyTreeColumns = new HashSet<int>();

    // ── Archer ───────────────────────────────────────────────────────────────

    private static readonly List<Cell> _archerRevealBuffer = new List<Cell>(1);

    // =========================================================================
    // INIT
    // =========================================================================

    /// <summary>Force l'assignation de l'Instance (utilisé par GridManager en fallback build).</summary>
    public void EnsureInstance()
    {
        if (Instance == null) Instance = this;
    }

    private void Awake()
    {
        Debug.Log("[MainGrid] Awake() appelé");
        if (Instance != null && Instance != this) { Debug.Log("[MainGrid] Duplicate détruit !"); Destroy(gameObject); return; }
        Instance = this;
        Debug.Log("[MainGrid] Instance assignée OK");
    }

    private void OnEnable()
    {
        GridManager.OnCellViewRefreshRequested += RefreshCellViewAt;
        GridManager.OnCellViewFlushRequested += FlushDirtyTreeColumns;
        GridManager.OnCellViewRefreshNeighboursRequested += RefreshCellAndNeighbours;
        EventBus.Subscribe<OnWorldReloaded>(OnWorldReloaded);
    }

    private void OnDisable()
    {
        GridManager.OnCellViewRefreshRequested -= RefreshCellViewAt;
        GridManager.OnCellViewFlushRequested -= FlushDirtyTreeColumns;
        GridManager.OnCellViewRefreshNeighboursRequested -= RefreshCellAndNeighbours;
        EventBus.Unsubscribe<OnWorldReloaded>(OnWorldReloaded);
    }

    // ── Monde recharge : recoller les vues au biome restaure ──────────────────
    //
    // Au chargement, GridManager restaure les biomes des cases (y compris la plage
    // peinte par BeachGenerator) puis fait un RefreshAllCellViews — qui ne fait que
    // .Refresh() sur la vue EXISTANTE, sans la reinstancier. Une case dont le biome a
    // change (p.ex. passee en Plage) garde donc son ANCIEN prefab : une case Foret
    // affichant une vue Plage montre le "hidden ground" plage au lieu de la canopee
    // foret, surtout aux frontieres palmier<->arbre, et ca s aggrave a chaque
    // Continuer. On re-instancie ici les vues dont le type ne colle pas au biome.
    private void OnWorldReloaded(OnWorldReloaded e)
    {
        if (_cellViews == null) return;
        var gm = GridManager.Instance;
        if (gm == null) return;

        int w = gm.Width, h = gm.Height;
        int vw = _cellViews.GetLength(0), vh = _cellViews.GetLength(1);

        var mismatched = new List<Vector2Int>();
        for (int x = 0; x < w && x < vw; x++)
            for (int y = 0; y < h && y < vh; y++)
            {
                var cell = gm.Grid[x, y];
                if (cell == null) continue;
                var view = _cellViews[x, y];
                if (view == null) continue;

                bool biomeBeach = cell.Biome == BiomeType.Beach;
                bool biomeForest = cell.Biome == BiomeType.Forest;
                bool viewBeach = view is BeachCellView;
                bool viewForest = view is ForestCellView;

                if ((biomeBeach && !viewBeach) || (biomeForest && !viewForest))
                    mismatched.Add(new Vector2Int(x, y));
            }

        if (mismatched.Count > 0)
        {
            RespawnCells(mismatched);
            Debug.Log($"[MainGrid] Monde recharge : {mismatched.Count} vue(s) " +
                      $"re-instanciee(s) (biome incoherent avec le prefab).");
        }

        // La canopee se calcule PAR COLONNE : la recomposer apres coup, sinon les
        // transitions foret<->plage gardent l etat d avant le chargement.
        RefreshAllTreeColumns();
    }

    // =========================================================================
    // SPAWN (déclenché par GridManager.InitializeGrid / ExtendGrid)
    // =========================================================================

    /// <summary>
    /// Démarre le spawn des vues pour une zone de la grille.
    /// Appelé par GridManager après avoir initialisé / étendu les données de Cell[,].
    /// </summary>
    public void StartSpawning(int yStart, int yEnd, bool isFull, int level)
    {
        var gm = GridManager.Instance;
        if (gm == null) return;

        // Vérifier que le prefab est disponible (dans MainGrid OU dans GridManager)
        var prefab = _cellPrefab ?? gm.CellPrefab;
        if (prefab == null)
        {
            Debug.LogError("[MainGrid] ❌ Cell Prefab non assigné !\n" +
                           "→ Assigner dans l'Inspector de GridManager (champ Cell Prefab)\n" +
                           "  OU dans l'Inspector de MainGrid.");
            return;
        }

        // ── Allocation _cellViews ──────────────────────────────────────────────
        // RÈGLE : allouer uniquement si null (après ClearVisuals ou premier lancement).
        //         NE JAMAIS recréer sur une extension : cela détruirait les vues
        //         des niveaux précédents (bug : level 2+ n'avait plus de visuels).
        if (_cellViews == null)
        {
            // Pré-allouer pour la hauteur max afin d'éviter tout resize futur
            int maxH = yEnd + 10 * (GameManager.Instance?.GridHeightExtensionPerLevel ?? 16);
            _cellViews = new ICellView[gm.Width, Mathf.Max(yEnd, maxH)];
            Debug.Log($"[MainGrid] _cellViews alloué [{gm.Width}×{maxH}]");
        }
        else if (yEnd > _cellViews.GetLength(1) || gm.Width > _cellViews.GetLength(0))
        {
            // La grille grandit indéfiniment vers le haut : si l'extension dépasse la
            // capacité pré-allouée, AGRANDIR le tableau en RECOPIANT les vues existantes
            // (sans les détruire). Évite l'IndexOutOfRange en boucle dans SpawnOneCellView.
            EnsureCellViewsCapacity(gm.Width, yEnd);
        }

        _spawnQueue.Enqueue(new SpawnJob
        {
            yStart = yStart,
            yEnd = yEnd,
            isFull = isFull,
            level = level
        });
    }

    // ── Loop de spawn (Update) ────────────────────────────────────────────────

    private void Update()
    {
        if (!_isSpawning)
        {
            if (_spawnQueue.Count == 0) return;
            _currentJob = _spawnQueue.Dequeue();
            _spawnX = 0;
            _spawnY = _currentJob.yStart;
            _isSpawning = true;
        }

        var gm = GridManager.Instance;
        if (gm == null) { _isSpawning = false; return; }

        int count = 0;
        while (count < _spawnPerUpdate)
        {
            if (_spawnX >= gm.Width)
            {
                // Job terminé
                _isSpawning = false;

                // Rafraîchir toutes les colonnes d'arbres
                for (int x2 = 0; x2 < gm.Width; x2++)
                    RefreshTreeColumn(x2);

                // Publier l'événement de fin de spawn
                if (_currentJob.isFull)
                {
                    Debug.Log("[MainGrid] OnGridGenerated publié");
                    EventBus.Publish(new OnGridGenerated
                    {
                        Width = gm.Width,
                        Height = gm.Height
                    });
                }
                else
                {
                    EventBus.Publish(new OnGridExtended
                    {
                        NewHeight = gm.Height,
                        Level = _currentJob.level
                    });
                }
                break;
            }

            SpawnOneCellView(gm, _spawnX, _spawnY, _currentJob.yStart);
            count++;

            _spawnY++;
            if (_spawnY >= _currentJob.yEnd)
            {
                _spawnY = _currentJob.yStart;
                _spawnX++;
            }
        }
    }

    // ── Spawn d'une case ─────────────────────────────────────────────────────

    // ── Agrandissement du tableau de vues (préserve les vues existantes) ──────
    // Appelé quand une extension dépasse la capacité pré-allouée. On alloue un
    // tableau plus grand, on recopie TOUTES les vues déjà créées, puis on remplace
    // la référence. Aucune vue n'est détruite => pas de "trou" visuel.
    private void EnsureCellViewsCapacity(int neededW, int neededH)
    {
        if (_cellViews != null
            && neededW <= _cellViews.GetLength(0)
            && neededH <= _cellViews.GetLength(1))
            return;

        int oldW = _cellViews?.GetLength(0) ?? 0;
        int oldH = _cellViews?.GetLength(1) ?? 0;

        int ext = GameManager.Instance?.GridHeightExtensionPerLevel ?? 16;
        int newW = Mathf.Max(oldW, neededW);
        // Marge de 10 niveaux pour ne pas réallouer à chaque montée.
        int newH = Mathf.Max(oldH, neededH + 10 * ext);

        var bigger = new ICellView[newW, newH];
        for (int x = 0; x < oldW; x++)
            for (int y = 0; y < oldH; y++)
                bigger[x, y] = _cellViews[x, y];

        _cellViews = bigger;
        Debug.Log($"[MainGrid] _cellViews agrandi [{oldW}×{oldH}] → [{newW}×{newH}]");
    }

    private void SpawnOneCellView(GridManager gm, int x, int y, int yStart)
    {
        // Préfab : priorité MainGrid._cellPrefab, fallback GridManager.CellPrefab
        var basePrefab = _cellPrefab ?? gm.CellPrefab;
        if (basePrefab == null) return;

        // Garde défensive : si (x,y) dépasse encore le tableau, l'agrandir plutôt
        // que de crasher en boucle (IndexOutOfRange à la ligne _cellViews[x, y] = …).
        if (_cellViews == null || x >= _cellViews.GetLength(0) || y >= _cellViews.GetLength(1))
            EnsureCellViewsCapacity(x + 1, y + 1);

        // Position monde : formule partagée (GridGeometry), identique à l arène.
        Vector3 world = GridGeometry.CellToWorld(x, y, gm.CellSize, gm.CellSpacing, 0f);

        var cell = gm.Grid[x, y];
        // BiomeDatabase : priorité MainGrid, fallback GridManager
        var biomeDb = _biomeDatabase ?? gm.BiomeDatabaseAsset;
        var prefab = biomeDb != null
            ? biomeDb.GetCellPrefab(cell.Biome) ?? basePrefab
            : basePrefab;

        var go = Instantiate(prefab, world, Quaternion.identity, transform);

        var baseView = go.GetComponent<CellViewBase>();
        if (baseView != null)
        {
            baseView.Initialize(cell);
            _cellViews[x, y] = baseView;
        }
        else
        {
            var view = go.GetComponent<CellView>();
            if (view != null)
            {
                view.Initialize(cell);
                var treeLayer = (y == yStart)
                    ? CellView.TreeLayerType.Trunk
                    : CellView.TreeLayerType.Canopy;
                view.SetTreeLayer(treeLayer);
                _cellViews[x, y] = view;
            }
        }

        // Enregistrer dans CellViewCuller + batching matériau
        var sr = go.GetComponent<SpriteRenderer>();
        if (sr != null)
        {
            CellViewCuller.Instance?.RegisterCell(x, y, sr);
            SpriteBatchingSetup.Instance?.ApplySharedMaterial(sr);
        }
    }

    // =========================================================================
    // REFRESH — abonnements callbacks GridManager
    // =========================================================================

    private void RefreshCellViewAt(int x, int y)
    {
        if (_cellViews == null) return;
        var gm = GridManager.Instance;
        if (gm == null || x < 0 || x >= gm.Width || y < 0 || y >= gm.Height) return;
        _cellViews[x, y]?.Refresh();
        _dirtyTreeColumns.Add(x);
    }

    /// <summary>
    /// Re-spawne les cell views dont le biome a changé (Forest → Beach).
    /// Appelé par BeachGenerator après avoir peint BiomeType.Beach.
    /// Détruit l'ancien view et crée un nouveau avec le bon prefab biome.
    /// </summary>
    public void RespawnCells(List<Vector2Int> positions)
    {
        var gm = GridManager.Instance;
        if (gm == null || _cellViews == null) return;

        var biomeDb = _biomeDatabase ?? gm.BiomeDatabaseAsset;
        var basePrefab = _cellPrefab ?? gm.CellPrefab;
        float cellStep = gm.CellStep;
        int stepPixels = Mathf.RoundToInt(cellStep * 16f);

        int respawned = 0;

        foreach (var pos in positions)
        {
            int x = pos.x, y = pos.y;
            if (x < 0 || x >= gm.Width || y < 0 || y >= gm.Height) continue;
            if (y >= _cellViews.GetLength(1)) continue;

            var cell = gm.Grid[x, y];
            if (cell == null) continue;

            // Détruire l'ancien cell view
            var oldView = _cellViews[x, y];
            if (oldView != null)
            {
                var oldMB = oldView as MonoBehaviour;
                if (oldMB != null)
                {
                    CellViewCuller.Instance?.UnregisterCell(x, y);
                    Destroy(oldMB.gameObject);
                }
                _cellViews[x, y] = null;
            }

            // Créer le nouveau avec le bon prefab biome
            var prefab = biomeDb != null
                ? biomeDb.GetCellPrefab(cell.Biome) ?? basePrefab
                : basePrefab;

            float wx = (x * stepPixels) / 16f;
            float wy = (y * stepPixels) / 16f;

            var go = Instantiate(prefab, new Vector3(wx, wy, 0f), Quaternion.identity, transform);

            var baseView = go.GetComponent<CellViewBase>();
            if (baseView != null)
            {
                baseView.Initialize(cell);
                _cellViews[x, y] = baseView;
            }
            else
            {
                var view = go.GetComponent<CellView>();
                if (view != null)
                {
                    view.Initialize(cell);
                    _cellViews[x, y] = view;
                }
            }

            var sr = go.GetComponent<SpriteRenderer>();
            if (sr != null)
            {
                CellViewCuller.Instance?.RegisterCell(x, y, sr);
                SpriteBatchingSetup.Instance?.ApplySharedMaterial(sr);
            }

            respawned++;
        }

        // Rafraîchir les tree columns affectées
        var dirtyColumns = new HashSet<int>();
        foreach (var pos in positions)
            dirtyColumns.Add(pos.x);
        foreach (int x in dirtyColumns)
            RefreshTreeColumn(x);

        Debug.Log($"[MainGrid] {respawned} cells re-spawnées (biome changé)");
    }
    private void RefreshCellAndNeighbours(int cx, int cy)
    {
        var gm = GridManager.Instance;
        if (gm == null) return;
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                RefreshCellViewAt(cx + dx, cy + dy);
        FlushDirtyTreeColumns();
    }

    // ── Colonnes d'arbres ─────────────────────────────────────────────────────

    private void FlushDirtyTreeColumns()
    {
        foreach (int x in _dirtyTreeColumns)
            RefreshTreeColumn(x);
        _dirtyTreeColumns.Clear();
    }

    private void RefreshTreeColumn(int x)
    {
        if (_cellViews == null) return;
        var gm = GridManager.Instance;
        if (gm == null) return;

        // Logique partagée avec l arène (StageVisuals) : tronc / canopée / cime /
        // buisson + transitions forêt↔plage. Même calcul qu avant, factorisé.
        int viewW = _cellViews.GetLength(0);
        int viewH = _cellViews.GetLength(1);
        TreeLayerResolver.RefreshColumn(gm, x, (xx, yy) =>
        {
            if (xx < 0 || yy < 0 || xx >= viewW || yy >= viewH) return null;
            return _cellViews[xx, yy] as ITreeLayer;
        });
    }

    // ── Refresh global ────────────────────────────────────────────────────────

    /// <summary>
    /// Recalcule la composition des arbres sur TOUTES les colonnes (chantier 6c).
    ///
    /// ─── LE BUG QUE CECI CORRIGE ───
    ///
    /// RefreshAllCellViews redessine chaque case independamment, mais la composition
    /// d un arbre — tronc, canopee, cime, buisson, transitions foret/plage — se
    /// calcule PAR COLONNE, dans TreeLayerResolver.RefreshColumn. Apres un
    /// chargement, les vues etaient donc justes case par case mais la canopee gardait
    /// les ouvertures de l etat d AVANT : les divisions ne se recomposaient pas.
    ///
    /// En jeu normal le probleme n existe pas : chaque revelation marque sa colonne
    /// comme sale (_dirtyTreeColumns) et FlushDirtyTreeColumns la recalcule. Une
    /// restauration, elle, ne passe par aucune revelation — c est tout l interet, pas
    /// de tempete d evenements — donc aucune colonne n est marquee.
    /// </summary>
    public void RefreshAllTreeColumns()
    {
        if (_cellViews == null) return;
        var gm = GridManager.Instance;
        if (gm == null) return;

        // Marquer propre d abord : les colonnes en attente seraient recalculees deux
        // fois, et une colonne sale d avant le chargement n a plus de sens.
        _dirtyTreeColumns.Clear();

        for (int x = 0; x < gm.Width; x++)
            RefreshTreeColumn(x);
    }

    public void RefreshAllCellViews()
    {
        if (_cellViews == null) return;
        var gm = GridManager.Instance;
        if (gm == null) return;
        for (int x = 0; x < gm.Width; x++)
            for (int y = 0; y < gm.Height; y++)
                _cellViews[x, y]?.Refresh();
    }

    /// <summary>
    /// 6m-2 : au CHARGEMENT d'une grille plus PETITE (ex. autosave de niveau 1 après
    /// être monté plus haut), détruit les vues de case des rangées AU-DESSUS de la
    /// hauteur restaurée. Sans ça, le sol/les arbres/les palmiers des chunks
    /// supérieurs restaient affichés (décor orphelin). On remet les slots à null : un
    /// futur ré-agrandissement les re-déploiera normalement (StartSpawning recrée les
    /// slots null, sans toucher aux rangées conservées en dessous).
    /// </summary>
    public void ClearViewsAtAndAbove(int height)
    {
        if (_cellViews == null) return;
        int w = _cellViews.GetLength(0);
        int h = _cellViews.GetLength(1);
        if (height < 0) height = 0;

        for (int x = 0; x < w; x++)
            for (int y = height; y < h; y++)
            {
                var old = _cellViews[x, y];
                if (old is MonoBehaviour mb && mb != null)
                {
                    CellViewCuller.Instance?.UnregisterCell(x, y);
                    Destroy(mb.gameObject);
                }
                _cellViews[x, y] = null;
            }

        // La canopée se calcule PAR COLONNE : rafraîchir celles touchées pour que les
        // ouvertures/raccords d'arbres restants soient recalculés sans les rangées
        // supprimées.
        for (int x = 0; x < w; x++) RefreshTreeColumn(x);
    }

    public IEnumerator RefreshAllCellViewsAsync(int perFrame = 50)
    {
        if (_cellViews == null) yield break;
        var gm = GridManager.Instance;
        if (gm == null) yield break;
        int count = 0;
        for (int x = 0; x < gm.Width; x++)
            for (int y = 0; y < gm.Height; y++)
            {
                _cellViews[x, y]?.Refresh();
                if (++count % perFrame == 0) yield return null;
            }
    }

    // =========================================================================
    // NETTOYAGE VISUEL
    // =========================================================================

    /// <summary>
    /// Détruit toutes les cell views et réinitialise l'état.
    /// Appelé par GridManager avant une nouvelle partie (GenerateGrid).
    /// Le null sur _cellViews force StartSpawning à réallouer proprement.
    /// </summary>
    public void ClearVisuals()
    {
        // Annuler les jobs de spawn en cours
        _spawnQueue.Clear();
        _isSpawning = false;

        // Détruire les cell views (enfants de MainGrid)
        CellViewCuller.Instance?.ResetCache();
        for (int i = transform.childCount - 1; i >= 0; i--)
            Destroy(transform.GetChild(i).gameObject);

        // Réinitialiser le tableau — StartSpawning le réallouera avec la bonne taille
        _cellViews = null;
    }

    // =========================================================================
    // ARCHER — révélation forcée depuis surface
    // =========================================================================

    /// <summary>
    /// Révèle de force la case d'un archer caché.
    /// Appelé par ArcherWatcher quand le héros entre dans la portée d'un archer.
    /// Flux : ForceRevealArcher → ForceReveal + RefreshCellViewAt
    ///        → ForestCellView.ShowRevealed → SpawnEnemyInstance → Initialize
    ///        → SubscribeArcherEvents → StartBehaviour → CheckArcherTrigger → attaque
    /// </summary>
    public void ForceRevealArcher(int x, int y)
    {
        var gm = GridManager.Instance;
        if (gm == null) return;

        var cell = gm.GetCell(x, y);
        if (cell == null || cell.IsRevealed) return;

        cell.ForceReveal();
        RefreshCellViewAt(x, y);
        FlushDirtyTreeColumns();

        _archerRevealBuffer.Clear();
        _archerRevealBuffer.Add(cell);
        EventBus.Publish(new OnCellsRevealed
        {
            Cells = _archerRevealBuffer,
            IsSummary = false
        });

        Debug.Log($"[MainGrid] Archer révélé de force en ({x},{y})");
    }
}
