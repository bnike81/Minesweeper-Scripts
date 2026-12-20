using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// UndergroundGrid — IGridContext pour la grotte souterraine.
///
/// ALIGNEMENT MONDE :
///   _worldOriginY = (entryPortalY - layout.EntryLocalY) * cellStep
///   → GridToWorld(EntryPos.x, EntryPos.y).y == entryPortalY * cellStep
///   → La case portail en cave = même position monde que la face cave en surface.
///   → Aucun scroll requis pour la transition.
/// </summary>
public class UndergroundGrid : MonoBehaviour, IGridContext, ISaveable
{
    public static UndergroundGrid Instance { get; private set; }

    [Header("Position monde")]
    [Tooltip("Calculé automatiquement — ne pas modifier dans l'Inspector.")]
    private float _worldOriginY = 0f; // calculé dans GenerateFromLayout

    private int _width, _height;
    private float _cellStep;
    private Cell[,] _grid;
    private bool[,] _isFloor;

    private Vector2Int _entryPos, _exitPos;
    public Vector2Int EntryPos => _entryPos;
    public Vector2Int ExitPos => _exitPos;

    public bool IsGenerated { get; private set; }

    public Cell[,] GetGrid() => _grid;

    public void OnEnemyDefeated(int x, int y)
    {
        var cell = GetCell(x, y);
        if (cell == null) return;
        cell.Content = CellContent.Empty;
        MinesweeperLogic.ComputeAllAdjacencies(_grid, _width, _height);
        // Rafraîchir uniquement les cases sol (chiffres adjacents) — pas les murs
        UndergroundCellView.RefreshFloorNumbers();
        Debug.Log($"[UndergroundGrid] Ennemi vaincu à ({x},{y})");
    }

    // =========================================================================
    // Réservation de zones (chantier ②, phase 2b)
    //
    // Miroir de GridManager : c est ce qui permet aux SECTEURS (ferme du berger,
    // campement, marchand) d exister en grotte. Les spawners réservent un disque
    // autour du secteur, et PlaceDangers n y place aucun ennemi — sans toucher au
    // visuel, donc le secteur reste indistinct jusqu à ce qu on le découvre.
    // =========================================================================

    private readonly HashSet<(int, int)> _reservedCells = new HashSet<(int, int)>();

    public void ReserveCircle(int centerX, int centerY, float radius)
    {
        int r = Mathf.CeilToInt(radius);
        for (int dx = -r; dx <= r; dx++)
            for (int dy = -r; dy <= r; dy++)
            {
                // Cercle : distance euclidienne, comme en surface
                if (dx * dx + dy * dy > radius * radius) continue;

                int nx = centerX + dx;
                int ny = centerY + dy;
                if (!MinesweeperLogic.IsInBounds(nx, ny, _width, _height)) continue;

                _reservedCells.Add((nx, ny));
                // On ne change PAS le type de case : un sol reste un sol,
                // seuls les dangers sont exclus.
            }
    }

    public void ClearReservedZones() => _reservedCells.Clear();
    public int ReservedCount => _reservedCells.Count;
    public bool IsCellReserved(int x, int y) => _reservedCells.Contains((x, y));

    // =========================================================================
    // Drapeaux et déplacement d ennemi (chantier ②, phase 2b)
    // =========================================================================

    /// <summary>
    /// Pose / retire un drapeau sur une case de grotte.
    /// Aucune vue de grotte ne déclenche encore le clic droit — UndergroundCellView
    /// gère son propre OnPointerClick sans branche drapeau — mais la logique est
    /// ici, correcte, et le jour où on câble le clic droit en grotte il n y aura
    /// rien à écrire côté grille.
    /// </summary>
    public void ToggleFlag(int x, int y)
    {
        var cell = GetCell(x, y);
        if (cell == null || cell.IsRevealed) return;

        cell.ToggleFlag();
        UndergroundCellView.RefreshAllViews();
        EventBus.Publish(new OnCellFlagged { X = x, Y = y, IsFlagged = cell.IsFlagged });
    }

    /// <summary>
    /// Déplace le contenu ennemi d une case vers une autre, pour les rondes.
    ///
    /// Avant la phase 2b, EnemyRoamingSystem appelait GridManager.Instance en dur :
    /// pendant que le héros était en grotte, les rondes déplaçaient des ennemis de
    /// la grille de SURFACE. Silencieux, mais ça remaniait la carte d aventure.
    /// </summary>
    public void MoveEnemyOnGrid(int fromX, int fromY, int toX, int toY)
    {
        var fromCell = GetCell(fromX, fromY);
        var toCell = GetCell(toX, toY);
        if (fromCell == null || toCell == null) return;

        // L identifiant voyage avec le contenu (chantier ④ 4d). Content AVANT
        // EnemyId : affecter Content efface EnemyId si ce n est pas un ennemi.
        string movedId = fromCell.EnemyId;
        toCell.Content = fromCell.Content;
        toCell.EnemyId = movedId;

        fromCell.Content = CellContent.Empty;   // efface aussi fromCell.EnemyId

        // 6g2 : l objet suit la donnee avant tout rafraichissement, sinon la vue de
        // la case d arrivee y fait naitre un clone. Voir GridManager.MoveEnemyOnGrid
        // pour le raisonnement complet.
        var stray = EnemyInstance.AliveAt(fromX, fromY, GridLayer.Underground);   // 6h1
        if (stray != null) stray.SetGridPosition(toX, toY);

        MinesweeperLogic.ComputeAllAdjacencies(_grid, _width, _height);
        UndergroundCellView.RefreshFloorNumbers();
    }

    // ── IGridContext ──────────────────────────────────────────────────────────

    public int Width => _width;
    public int Height => _height;
    // Métriques : lues dans GridGeometry (source de vérité du projet) et non
    // plus sur la grille de surface. Une grotte n a pas à dépendre de MainGrid
    // pour connaître la taille de ses propres cases. Voir chantier ②, phase 2a.
    public float CellStep => _cellStep;
    public float CellSpacing => GridGeometry.CellSpacing;
    public float CellSize => GridGeometry.CellSize;

    public Cell GetCell(int x, int y) => IsInBounds(x, y) ? _grid[x, y] : null;

    public bool IsInBounds(int x, int y) =>
        _grid != null && x >= 0 && x < _width && y >= 0 && y < _height;

    public bool IsFloor(int x, int y) =>
        IsInBounds(x, y) && _isFloor != null && _isFloor[x, y];

    public bool IsBlocked(int x, int y)
    {
        if (!IsInBounds(x, y)) return true;
        // Portails (entree/sortie) : OUVERTURES praticables pour le DEPLACEMENT du heros,
        // afin qu'il puisse s'y rendre pour transiter de grille — meme si ce sont des cases
        // de contour (mur visuel). IsFloor reste false, donc revelation / contour / sprites
        // sont inchanges : seul le pathfinding les voit comme franchissables.
        if (IsEntryPortal(x, y) || IsExitPortal(x, y)) return false;
        // Mur de contour ou roche = bloqué
        if (_isFloor != null && !_isFloor[x, y]) return true;
        var cell = _grid?[x, y];
        if (cell == null) return true;
        // Case sol non révélée = bloquée (même logique que surface — jump requis)
        if (!cell.IsRevealed) return true;
        // Ennemi révélé vivant = bloqué (héros s'arrête adjacent)
        if (cell.IsEnemy) return true;
        return false;
    }

    /// <summary>
    /// IGridContext — mur dur (infranchissable marche ET saut) en grotte :
    /// tout ce qui n'est PAS du sol (_isFloor == false) — murs de contour et roche
    /// pleine — plus le hors-bornes. Le SOL (révélé ou encore caché sous le
    /// brouillard) n'est jamais dur : c'est précisément le « hidden rock »
    /// survolable, équivalent des arbres/fog de surface. Les portails (ouvertures
    /// de contour praticables) sont exemptés comme pour IsBlocked, afin qu'une
    /// trajectoire de saut qui les frôle ne soit pas faussement bloquée.
    /// </summary>
    public bool IsHardWall(int x, int y)
    {
        if (!IsInBounds(x, y)) return true;
        if (IsEntryPortal(x, y) || IsExitPortal(x, y)) return false;
        return !IsFloor(x, y);
    }

    public RevealResult RevealCell(int x, int y)
    {
        if (!IsInBounds(x, y)) return RevealResult.AlreadyRevealed;
        if (_isFloor != null && !_isFloor[x, y]) return RevealResult.AlreadyRevealed;
        var cell = _grid[x, y];
        if (cell == null || cell.IsRevealed) return RevealResult.AlreadyRevealed;
        cell.ForceReveal();

        // ── Collecter les cells révélées pour l'event ────────────────────
        var revealed = new System.Collections.Generic.List<Cell> { cell };

        if (cell.IsEnemy)
        {
            UndergroundCellView.RefreshAllViews();
            EventBus.Publish(new OnCellsRevealed { Cells = revealed });
            return RevealResult.EnemyHit;
        }
        if (!cell.IsDangerous) FloodReveal(x, y, revealed);

        // Rafraîchir les sprites immédiatement
        UndergroundCellView.RefreshAllViews();

        // ── Publier l'event — déclenche LootSystem, FogOfWar, etc. ───────
        if (revealed.Count > 0)
            EventBus.Publish(new OnCellsRevealed { Cells = revealed });

        return RevealResult.Empty;
    }

    // ── Coordonnées ──────────────────────────────────────────────────────────

    public Vector3 GridToWorld(int gx, int gy, float z = 0f) =>
        new Vector3(gx * _cellStep, _worldOriginY + gy * _cellStep, z);

    public Vector2Int WorldToGrid(Vector3 worldPos)
    {
        float step = _cellStep > 0f ? _cellStep : GridGeometry.CellStep;
        return new Vector2Int(
            Mathf.RoundToInt(worldPos.x / step),
            Mathf.RoundToInt((worldPos.y - _worldOriginY) / step));
    }

    public Vector3 EntryWorldPos => GridToWorld(_entryPos.x, _entryPos.y);
    public Vector3 ExitWorldPos => GridToWorld(_exitPos.x, _exitPos.y);

    // =========================================================================
    // INIT
    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        _cellStep = GridGeometry.CellStep;
    }

    // Enregistrement au systeme de sauvegarde. Le test « Instance == this » evite
    // qu un doublon de scene, qu Awake vient de condamner, reclame le meme SaveId —
    // SaveSystem refuse deux morceaux de meme identifiant, et a juste titre.
    private void OnEnable() { if (Instance == this) SaveSystem.Register(this); }
    private void OnDisable() => SaveSystem.Unregister(this);

    // =========================================================================
    // GÉNÉRATION
    //
    // entryPortalY : Y de la face cave ENTRÉE en MainGrid (world coord).
    // Permet de calculer _worldOriginY pour aligner les deux grilles.
    // =========================================================================

    public void GenerateFromLayout(CaveLayout layout, int entryPortalY, int yOffset = 0)
    {
        _cellStep = GridGeometry.CellStep;
        _width = layout.Width;
        _height = layout.Height;
        _grid = new Cell[_width, _height];
        _isFloor = layout.GetFloorMap();

        // _worldOriginY = -cellStep → grid Y=N → world Y = (N-1)*cellStep
        // EntryLocalY ≈ entryPortalY → grid portal à Y=entryPortalY
        // Hero spawn à Y+1 → world = entryPortalY * cellStep ✓
        _worldOriginY = -_cellStep;

        for (int x = 0; x < _width; x++)
            for (int y = 0; y < _height; y++)
            {
                var cell = new Cell(x, y, BiomeType.Cave);
                _grid[x, y] = cell;
                if (!_isFloor[x, y]) cell.ForceReveal();
            }

        _entryPos = layout.EntryPos;
        _exitPos = layout.ExitPos;
        IsGenerated = true;

        Debug.Log($"[UndergroundGrid] ✅ {_width}×{_height} " +
                  $"Entry={_entryPos} Exit={_exitPos} worldOriginY={_worldOriginY:F2}");
    }

    public void GenerateFromLayout(CaveLayout layout)
        => GenerateFromLayout(layout, layout.EntryLocalY);

    /// <summary>
    /// Ajoute une cave sur la grille existante SANS effacer.
    /// La grille est étendue si nécessaire.
    /// </summary>
    public void MergeFromLayout(CaveLayout layout, int entryPortalY)
    {
        if (_grid == null)
        {
            GenerateFromLayout(layout, entryPortalY);
            return;
        }

        // Étendre la grille si la nouvelle cave est plus haute
        int neededH = layout.Height;
        if (neededH > _height)
        {
            var oldGrid = _grid;
            var oldFloor = _isFloor;
            int oldH = _height;
            _height = neededH;
            _grid = new Cell[_width, _height];
            _isFloor = new bool[_width, _height];

            for (int x = 0; x < _width; x++)
                for (int y = 0; y < oldH; y++)
                {
                    _grid[x, y] = oldGrid[x, y];
                    _isFloor[x, y] = oldFloor[x, y];
                }

            for (int x = 0; x < _width; x++)
                for (int y = oldH; y < _height; y++)
                {
                    _grid[x, y] = new Cell(x, y, BiomeType.Cave);
                    _grid[x, y].ForceReveal();
                }
        }

        // Merger les nouvelles cases
        var newFloor = layout.GetFloorMap();
        int w = Mathf.Min(layout.Width, _width);
        int h = Mathf.Min(layout.Height, _height);

        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
            {
                if (newFloor[x, y])
                {
                    bool wasFloor = _isFloor[x, y];
                    _isFloor[x, y] = true;

                    // Si cette case était mur (ForceRevealed) et devient sol,
                    // la remplacer par une cell fraîche non révélée.
                    // Sinon les ennemis placés dessus seraient déjà "révélés".
                    if (!wasFloor || _grid[x, y] == null)
                        _grid[x, y] = new Cell(x, y, BiomeType.Cave);
                }

                if (_grid[x, y] == null)
                {
                    var cell = new Cell(x, y, BiomeType.Cave);
                    _grid[x, y] = cell;
                    if (!_isFloor[x, y]) cell.ForceReveal();
                }
            }

        Debug.Log($"[UndergroundGrid] ✅ Merge {layout.Width}×{layout.Height} " +
                  $"Entry={layout.EntryPos} Exit={layout.ExitPos} gridH={_height}");
    }

    // =========================================================================
    // DANGERS
    // =========================================================================

    public void PlaceDangers(int safeX, int safeY, CaveConfig config,
                             int caveMinY = 0, int caveMaxY = -1)
    {
        if (_grid == null || config == null) return;

        // Limiter au Y de la cave active (-1 = toute la grille)
        int yLo = caveMinY;
        int yHi = caveMaxY > 0 ? caveMaxY : _height;

        var excluded = new HashSet<(int, int)>();
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                excluded.Add((safeX + dx, safeY + dy));
        excluded.Add((_entryPos.x, _entryPos.y));
        excluded.Add((_exitPos.x, _exitPos.y));

        var available = new List<Cell>();
        for (int x = 0; x < _width; x++)
            for (int y = yLo; y < yHi; y++)
            {
                if (y < 0 || y >= _height) continue;
                if (!_isFloor[x, y]) continue;
                if (excluded.Contains((x, y))) continue;
                // Zones réservées par les secteurs (ferme, campement, marchand) :
                // aucun danger n y est placé. Chantier ②, phase 2b.
                if (_reservedCells.Contains((x, y))) continue;
                var cell = _grid[x, y];
                if (cell != null && cell.Content == CellContent.Empty)
                    available.Add(cell);
            }

        for (int i = available.Count - 1; i > 0; i--)
        { int j = Random.Range(0, i + 1); (available[i], available[j]) = (available[j], available[i]); }

        int enemyCount = Mathf.RoundToInt(available.Count * config.dangerRatio);
        int placed = 0;
        for (int i = 0; i < available.Count && placed < enemyCount; i++)
        {
            if (available[i].Content != CellContent.Empty) continue;

            // Chantier ④ 4e : la table est maintenant reglable, et transporte
            // l identifiant texte des ennemis qui n ont pas de valeur d enum.
            var entry = RollCaveEnemy();
            available[i].Content = entry.content;       // AVANT EnemyId (cf. Cell.Content)
            available[i].EnemyId = entry.enemyId;
            placed++;
        }

        MinesweeperLogic.ComputeAllAdjacencies(_grid, _width, _height);
        Debug.Log($"[UndergroundGrid] {placed} ennemis (Y {yLo}-{yHi}, ratio {config.dangerRatio:P0})");
    }

    // Surcharge compatibilité
    public void PlaceDangers(int safeX, int safeY, CaveConfig config)
        => PlaceDangers(safeX, safeY, config, 0, -1);

    private readonly HashSet<int> _dangersPlacedCaves = new();
    public bool DangersPlaced => _dangersPlacedCaves.Count > 0;
    public bool DangersPlacedForCave(int caveIndex) => _dangersPlacedCaves.Contains(caveIndex);
    public void MarkDangersPlaced(int caveIndex) => _dangersPlacedCaves.Add(caveIndex);

    public void Clear()
    {
        _grid = null; _isFloor = null;
        _width = 0; _height = 0;
        IsGenerated = false; _dangersPlacedCaves.Clear();
        _worldOriginY = 0f;
    }

    // =========================================================================
    // FLOOD REVEAL
    // =========================================================================

    private void FloodReveal(int startX, int startY,
                              System.Collections.Generic.List<Cell> revealed = null)
    {
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(new Vector2Int(startX, startY));
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = p.x + dx, ny = p.y + dy;
                    if (!IsInBounds(nx, ny)) continue;
                    // Mur = stop (check direct, pas IsBlocked qui bloque les non-révélées)
                    if (_isFloor != null && !_isFloor[nx, ny]) continue;
                    var nb = _grid[nx, ny];
                    if (nb == null || nb.IsRevealed) continue;
                    if (nb.IsEnemy || nb.IsBoss || nb.IsTrap) continue;
                    nb.ForceReveal();
                    revealed?.Add(nb);
                    if (nb.AdjacentDangerCount == 0 && nb.Content == CellContent.Empty)
                        queue.Enqueue(new Vector2Int(nx, ny));
                }
        }
    }

    // =========================================================================
    // HELPERS PORTAILS
    // =========================================================================

    public bool IsExitPortal(int x, int y) => x == _exitPos.x && y == _exitPos.y;
    public bool IsEntryPortal(int x, int y) => x == _entryPos.x && y == _entryPos.y;

    // =========================================================================
    // Table des ennemis de grotte (chantier ④ 4e)
    // =========================================================================
    //
    // ─── CE QUE C ETAIT ───
    //
    // Un tableau CellContent[] declare DANS la methode de peuplement :
    //
    //     Spider x3, Bat x3, GoblinLance x2, GoblinMasse x2
    //
    // Les repetitions servaient de poids. N etant pas un champ, il n etait ni
    // reglable depuis l editeur ni capable de porter un identifiant texte — donc
    // aucun ennemi ajoute apres le chantier ④ ne pouvait apparaitre en grotte.
    //
    // ─── POURQUOI UN REPLI ET PAS UNE SIMPLE CONVERSION ───
    //
    // Un tableau serialise ajoute a un composant deja pose en scene se relit VIDE.
    // Convertir sans repli aurait donc vide les grottes de tous leurs ennemis, en
    // silence. Tant que le champ est vide, la liste historique sert, a l identique.
    //
    // Pour regler la table : remplir « Cave Enemies » sur le composant
    // UndergroundGrid. Repeter une entree pour l alourdir, comme avant.

    [Header("=== Ennemis de grotte (chantier ④ 4e) ===")]
    [Tooltip("Table des ennemis places en grotte. VIDE = la liste historique " +
             "(Araignee x3, Chauve-souris x3, Gobelin Lance x2, Gobelin Masse x2). " +
             "Repeter une entree pour augmenter son poids.\n\n" +
             "Pour un ennemi ajoute apres le chantier ④ : content = CellContent.Enemy " +
             "et enemyId = son identifiant texte.")]
    [SerializeField] private SpawnEntry[] _caveEnemies;

    /// <summary>Liste historique, servie tant que _caveEnemies est vide.</summary>
    private static readonly CellContent[] _caveEnemiesLegacy = {
        CellContent.Enemy_Spider, CellContent.Enemy_Spider, CellContent.Enemy_Spider,
        CellContent.Enemy_Bat,    CellContent.Enemy_Bat,    CellContent.Enemy_Bat,
        CellContent.Enemy_GoblinLance, CellContent.Enemy_GoblinLance,
        CellContent.Enemy_GoblinMasse, CellContent.Enemy_GoblinMasse,
    };

    /// <summary>
    /// Tire un ennemi de grotte : la table reglee si elle existe, la liste
    /// historique sinon. Ne renvoie jamais null.
    /// </summary>
    private SpawnEntry RollCaveEnemy()
    {
        if (_caveEnemies != null && _caveEnemies.Length > 0)
        {
            var e = _caveEnemies[Random.Range(0, _caveEnemies.Length)];
            if (e != null) return e;
        }

        return new SpawnEntry
        {
            content = _caveEnemiesLegacy[Random.Range(0, _caveEnemiesLegacy.Length)],
            enemyId = null
        };
    }

    // =========================================================================
    // Sauvegarde (chantier ⑥ 6h2)
    // =========================================================================
    //
    // ─── L ETAT REEL, PAS LA GRAINE ───
    //
    // Le trace d une grotte EST reproductible : toute sa generation passe par un
    // seul System.Random (CaveLayout), et il n y a aucun UnityEngine.Random dans
    // l ensemble des fichiers de grotte. On aurait donc pu n ecrire qu une graine.
    //
    // On ne le fait pas, parce que ca ne suffirait pas : les VUES de grotte sont
    // creees par CaveGenerator.Generate au moment de la generation, pas deduites de
    // la grille. Regenerer depuis une graine demanderait de rejouer toute la
    // generation, ce qui est le sujet du chantier ⑦ — le monde reconstruit depuis la
    // sauvegarde. Ici on ecrit l etat reel, comme pour la surface, et c est a la fois
    // plus simple et plus fidele.
    //
    // ─── PLUSIEURS GROTTES, UNE SEULE GRILLE ───
    //
    // MergeFromLayout AJOUTE chaque grotte visitee a la grille existante en la
    // faisant grandir : la grille souterraine porte donc toutes les grottes deja
    // ouvertes, empilees. Il n y a pas de « quelle grotte est-ce ? » a se poser —
    // c est toutes, et un seul morceau les couvre.
    //
    // ─── LA CARTE DU SOL SERT DE SIGNATURE ───
    //
    // _isFloor dit, case par case, ce qui est sol et ce qui est roche. C est le
    // produit direct des traces generes. On l ecrit, et a la restauration on le
    // COMPARE : s il differe, la grille en memoire n est pas celle qui a ete
    // sauvegardee — autre tirage, autre partie — et reecrire les cases dessus
    // poserait des ennemis dans la roche. On s abstient alors, en le disant.
    //
    // C est ce qui rend ce morceau sans danger apres un redemarrage d Unity : il ne
    // fait rien plutot que de faire n importe quoi.

    /// <summary>Etat de la grille souterraine, tel qu il est ecrit dans le fichier.</summary>
    [System.Serializable]
    public class UndergroundSave
    {
        public int width;
        public int height;

        /// <summary>Carte du sol, un caractere par case : '1' sol, '0' roche.</summary>
        public string floor;

        // Tableaux paralleles, index = x * height + y — meme convention que la surface.
        public int[] content;            // CellContent
        public string[] enemyId;         // identifiant texte, null pour les historiques
        public int[] state;              // CellState
        public int[] adjacent;           // AdjacentDangerCount
        public int[] terrain;            // TerrainType

        /// <summary>Index des grottes dont les dangers ont deja ete places.</summary>
        public int[] dangersPlaced;
    }

    public string SaveId => "world.underground";

    /// <summary>
    /// 11 : juste apres la surface (10), qui donne sa largeur a la grotte — une
    /// grotte se dimensionne sur la grille de surface pour que ses portails tombent
    /// au bon endroit. Et avant les ennemis (15), qui ont besoin des cases.
    /// </summary>
    public int RestoreOrder => 11;

    public object CaptureState()
    {
        if (_grid == null || _width <= 0 || _height <= 0) return null;   // jamais descendu

        int w = _width, h = _height, n = w * h;

        var floor = new char[n];
        var d = new UndergroundSave
        {
            width = w,
            height = h,
            content = new int[n],
            enemyId = new string[n],
            state = new int[n],
            adjacent = new int[n],
            terrain = new int[n]
        };

        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
            {
                int i = x * h + y;
                floor[i] = (_isFloor != null && _isFloor[x, y]) ? '1' : '0';

                // La carte du sol est deja ecrite ci-dessus : une case nulle ne
                // l invalide pas, elle n a juste rien d autre a dire.
                var c = _grid[x, y];
                if (c == null) continue;

                d.content[i] = (int)c.Content;
                d.enemyId[i] = c.EnemyId;
                d.state[i] = (int)c.State;
                d.adjacent[i] = c.AdjacentDangerCount;
                d.terrain[i] = (int)c.Terrain;
            }

        d.floor = new string(floor);

        var dp = new int[_dangersPlacedCaves.Count];
        _dangersPlacedCaves.CopyTo(dp);
        d.dangersPlaced = dp;

        return d;
    }

    public void RestoreState(SaveState state)
    {
        // Morceau absent : sauvegarde faite sans jamais descendre. Rien a faire.
        if (state.IsEmpty) return;

        var d = state.As<UndergroundSave>();
        if (d.content == null || d.width <= 0 || d.height <= 0)
        {
            Debug.LogWarning("[Save] world.underground : morceau vide ou illisible, " +
                             "grotte inchangee.");
            return;
        }

        // Pas de grotte en memoire : le joueur n est pas encore descendu dans cette
        // session. On ne peut pas en fabriquer une ici — il faudrait rejouer la
        // generation, ce qui est le chantier ⑦.
        if (_grid == null || _isFloor == null)
        {
            Debug.Log("[Save] world.underground : aucune grotte ouverte dans cette " +
                      "session, morceau ignore. Il s appliquera quand la meme grotte " +
                      "sera a nouveau en memoire (chantier ⑦ pour la reconstruire).");
            return;
        }

        if (_width != d.width || _height != d.height)
        {
            Debug.LogWarning($"[Save] world.underground : taille differente " +
                             $"(sauvegarde {d.width}x{d.height}, memoire {_width}x{_height}). " +
                             $"Ce n est pas la meme grotte — morceau ignore.");
            return;
        }

        // La signature : meme taille ne suffit pas, il faut le MEME trace.
        if (string.IsNullOrEmpty(d.floor) || d.floor.Length != d.width * d.height)
        {
            Debug.LogWarning("[Save] world.underground : carte du sol absente ou de " +
                             "mauvaise longueur, morceau ignore.");
            return;
        }

        for (int x = 0; x < d.width; x++)
            for (int y = 0; y < d.height; y++)
            {
                bool savedFloor = d.floor[x * d.height + y] == '1';
                if (_isFloor[x, y] != savedFloor)
                {
                    Debug.LogWarning(
                        $"[Save] world.underground : le trace en memoire ne correspond " +
                        $"pas a celui de la sauvegarde (premiere difference en " +
                        $"({x},{y})). Autre tirage de grotte — morceau ignore, pour ne " +
                        $"pas poser d ennemis dans la roche.");
                    return;
                }
            }

        // ─── Le trace concorde : on peut reecrire les cases ──────────────────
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
            }

        _dangersPlacedCaves.Clear();
        if (d.dangersPlaced != null)
            foreach (int ci in d.dangersPlaced) _dangersPlacedCaves.Add(ci);

        // ─── Remettre la scene d accord avec la donnee ───────────────────────
        //
        // L ordre compte, et c est le meme qu en surface :
        //
        //   1. les ennemis en trop partent — un ennemi tue avant la sauvegarde doit
        //      revenir, un ennemi tue apres doit disparaitre ;
        //   2. les vues oublient leur verrou, sinon celles qui ont deja cree un
        //      ennemi ne le recreeraient jamais ;
        //   3. et seulement la, on redessine.
        int removed = ReconcileCaveEnemies();
        int released = UndergroundCellView.ReleaseEnemyLatches();
        UndergroundCellView.RefreshAllViews();

        Debug.Log($"[Save] world.underground restaure : {d.width}x{d.height}, " +
                  $"{_dangersPlacedCaves.Count} grotte(s) deja peuplee(s), " +
                  $"{removed} ennemi(s) retire(s), {released} verrou(s) de vue liberes.");
    }

    /// <summary>
    /// Retire les ennemis de grotte que la donnee restauree ne reclame plus.
    /// Jumeau de GridManager.ReconcileEnemies, avec la couche Underground.
    /// </summary>
    private int ReconcileCaveEnemies()
    {
        var all = EnemyInstance.All;
        if (all == null || all.Count == 0) return 0;

        var snapshot = all.ToArray();
        int removed = 0;

        for (int i = 0; i < snapshot.Length; i++)
        {
            var ei = snapshot[i];
            if (ei == null) continue;
            if (ei.Layer != GridLayer.Underground) continue;   // pas notre couche

            int x = ei.GridX, y = ei.GridY;
            Cell c = IsInBounds(x, y) ? _grid[x, y] : null;

            bool stillWanted = c != null
                            && c.IsEnemy
                            && c.IsRevealed
                            && c.Content == ei.EnemyType
                            && SameEnemyId(c.EnemyId, ei.EnemyId);

            if (stillWanted) continue;

            ei.DespawnNow();      // et non Destroy : voir GridManager.ReconcileEnemies
            removed++;
        }

        return removed;
    }

    /// <summary>
    /// Deux identifiants designent-ils le meme ennemi ? « Aucun identifiant » s ecrit
    /// null depuis la 6f, mais la comparaison reste tolerante : les identifiants
    /// viennent aussi d assets, ou un champ texte vide vaut "" et non null.
    /// </summary>
    private static bool SameEnemyId(string a, string b)
        => string.IsNullOrWhiteSpace(a)
            ? string.IsNullOrWhiteSpace(b)
            : a == b;
}
