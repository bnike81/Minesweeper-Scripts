using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// ArenaGrid — IGridContext pour le mode arène (test et futur mode Colisée).
///
/// DEUX MODES DE CONSTRUCTION :
///   Build(...)          → arène plate : toutes les cases révélées, aucun terrain
///                         (comportement d origine, inchangé).
///   BuildFromStage(...) → stage peint : cases cachées, terrain (eau, mur,
///                         montagne), ennemis cachés, chiffres du démineur.
///                         Chantier Stage Arena, étape 2.
///
/// EN MODE STAGE, la logique est celle de l aventure :
///   - chiffres calculés par MinesweeperLogic.ComputeAllAdjacencies
///   - révélation en cascade par MinesweeperLogic.FloodFill
///   - RevealCell suit le déroulé de GridManager.RevealCell (sans le placement
///     des dangers au premier clic : le stage est déjà peint)
///
/// PRIORITÉ ActiveGrid.Current :
///   Arena → Indoor → Underground → Surface
/// </summary>
public class ArenaGrid : MonoBehaviour, IGridContext
{
    public static ArenaGrid Instance { get; private set; }

    [Header("Debug — lecture seule")]
    [SerializeField] private int _width;
    [SerializeField] private int _height;
    // Taille et espacement des cases, repris de la grille d aventure (GridManager)
    // pour que le positionnement soit IDENTIQUE entre arène et aventure.
    [SerializeField] private float _cellSize = 1f;
    [SerializeField] private float _cellSpacing = 0f;
    // Décalage monde pour centrer la petite grille d arène à l écran. C est une
    // translation ENTIÈRE en pixels sur le même lattice que l aventure : le
    // positionnement reste pixel-perfect et aligné sur la grille d aventure (une
    // transition arène↔aventure se fait sans changement). Zéro en aventure.
    [SerializeField] private Vector2 _worldOffset;
    [SerializeField] private bool _isStage;

    private Cell[,] _grid;

    /// <summary>True quand la grille a été construite. Utilisé par ActiveGrid.</summary>
    public bool IsBuilt { get; private set; }

    /// <summary>True si la grille vient d un StageConfig (cases cachées, terrain, chiffres).</summary>
    public bool IsStage => _isStage;

    /// <summary>
    /// Levé quand des chiffres ou des contenus ont changé hors révélation
    /// (ennemi vaincu, ennemi déplacé). Les vues se rafraîchissent dessus.
    /// </summary>
    public event System.Action GridChanged;

    public Cell[,] GetGrid() => _grid;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // =========================================================================
    // Construction — arène plate (comportement d origine)
    // =========================================================================

    /// <summary>
    /// Construit la grille de l arène avec les dimensions voulues.
    /// Toutes les cases sont créées en état Revealed, Content = Empty.
    /// Les ennemis sont ajoutés ensuite via MarkEnemyAt().
    ///
    /// cellSize/cellSpacing : repris de la grille d aventure pour un positionnement
    /// identique (origine (0,0), pas arrondi au pixel — voir GridGeometry).
    /// </summary>
    public void Build(int width, int height, float cellSize, float cellSpacing, Vector2 worldOffset = default)
    {
        _width = width;
        _height = height;
        _cellSize = cellSize;
        _cellSpacing = cellSpacing;
        _worldOffset = worldOffset;
        _isStage = false;
        _grid = new Cell[width, height];

        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                var cell = new Cell(x, y);
                cell.Content = CellContent.Empty;
                cell.ForceReveal(); // toutes les cases visibles dès le départ
                _grid[x, y] = cell;
            }
        }

        IsBuilt = true;
        Debug.Log($"<color=#00AAFF>[ArenaGrid]</color> Built {width}×{height} " +
                  $"cellSize={cellSize} spacing={cellSpacing} pas={CellStep}");
    }

    // =========================================================================
    // Construction — stage peint
    // =========================================================================

    /// <summary>
    /// Construit la grille depuis un StageConfig.
    /// L appelant doit avoir vérifié le stage avec StageConfig.Validate.
    /// </summary>
    public void BuildFromStage(StageConfig stage, float cellSize, float cellSpacing, Vector2 worldOffset = default)
    {
        stage.EnsureCells();

        _width = stage.width;
        _height = stage.height;
        _cellSize = cellSize;
        _cellSpacing = cellSpacing;
        _worldOffset = worldOffset;
        _isStage = true;
        _grid = new Cell[_width, _height];

        int hiddenCount = 0, obstacleCount = 0;

        // Un stage ne contient QUE du terrain (sol, arbres, eau, murs, montagnes).
        // Le heros et les ennemis sont poses ensuite par CombatArena a partir de
        // l ArenaConfig : le contenu des cases demarre donc toujours a Empty.
        for (int x = 0; x < _width; x++)
        {
            for (int y = 0; y < _height; y++)
            {
                var sc = stage.Get(x, y);
                var biome = sc.biome == BiomeType.None ? stage.defaultBiome : sc.biome;
                var cell = new Cell(x, y, biome);
                TerrainRules.Apply(cell, sc.terrain);
                cell.Content = CellContent.Empty;

                if (sc.locked)
                {
                    // Verrouillage : la case garde son biome/visuel (arbre forêt,
                    // roche cachée de grotte, palmier…) mais reste CACHÉE (jamais
                    // révélée par la cascade, car réservée) et INFRANCHISSABLE —
                    // déplacement comme saut (IsObstacle).
                    cell.IsMountainReserved = true;
                    cell.IsMountainPlateau = true;
                    obstacleCount++;
                }
                else if (cell.IsObstacle)
                {
                    // Obstacle : marque révélé pour que HeroController.MoveToAndAttack
                    // l écarte de ses cases d approche (il n écarte que les cases
                    // bloquées ET révélées).
                    cell.ForceReveal();
                    obstacleCount++;
                }
                else if (sc.hidden) hiddenCount++;
                else cell.ForceReveal();

                _grid[x, y] = cell;
            }
        }

        // Montagnes tamponnées : l empreinte des pièces marque les cases en obstacle
        // Montagne (révélées, infranchissables). Hors grille = ignoré (visuel seul).
        if (stage.mountains != null)
        {
            foreach (var m in stage.mountains)
            {
                if (m.config == null) continue;
                foreach (var fp in m.config.Footprint())
                {
                    int gx = m.anchor.x + fp.Item1, gy = m.anchor.y + fp.Item2;
                    if (gx < 0 || gy < 0 || gx >= _width || gy >= _height) continue;
                    var cell = _grid[gx, gy];
                    TerrainRules.Apply(cell, TerrainType.Montagne);
                    cell.Content = CellContent.Empty;
                    cell.ForceReveal();
                    obstacleCount++;
                }
            }
        }

        MinesweeperLogic.ComputeAllAdjacencies(_grid, _width, _height);

        IsBuilt = true;
        Debug.Log($"<color=#00AAFF>[ArenaGrid]</color> Stage '{stage.displayName}' {_width}×{_height} " +
                  $"pas={CellStep} — cachées={hiddenCount} obstacles={obstacleCount}");
    }

    // =========================================================================
    // Ennemis — marquage et synchronisation
    // =========================================================================

    /// <summary>
    /// Marque une case comme contenant un type d ennemi donné.
    /// Refuse les obstacles. En mode stage, appeler RecomputeNumbers() ensuite.
    /// </summary>
    public bool MarkEnemyAt(int x, int y, CellContent enemyType)
    {
        if (!IsInBounds(x, y)) return false;
        var cell = _grid[x, y];
        if (cell.IsObstacle) return false;
        cell.Content = enemyType;
        return true;
    }

    /// <summary>Retire tous les ennemis de la grille (avant d appliquer une config d ennemis).</summary>
    public void ClearEnemies()
    {
        if (_grid == null) return;
        for (int x = 0; x < _width; x++)
            for (int y = 0; y < _height; y++)
                if (_grid[x, y].IsEnemy || _grid[x, y].IsBoss)
                    _grid[x, y].Content = CellContent.Empty;
    }

    /// <summary>Recalcule les chiffres du démineur (mode stage uniquement) et prévient les vues.</summary>
    public void RecomputeNumbers()
    {
        if (!_isStage || _grid == null) return;
        MinesweeperLogic.ComputeAllAdjacencies(_grid, _width, _height);
        GridChanged?.Invoke();
    }

    /// <summary>
    /// Notifie que l ennemi a cette case est vaincu.
    /// Miroir de GridManager.OnEnemyDefeated et UndergroundGrid.OnEnemyDefeated.
    /// Appele par EnemyInstance.Die via ActiveGrid.Current.
    /// </summary>
    public void OnEnemyDefeated(int x, int y)
    {
        var cell = GetCell(x, y);
        if (cell == null) return;
        cell.Content = CellContent.Empty;
        Debug.Log($"<color=#00AAFF>[ArenaGrid]</color> Ennemi vaincu à ({x},{y})");
        RecomputeNumbers(); // sans effet en arène plate
    }

    // =========================================================================
    // IGridContext — drapeaux, réservation, déplacement (chantier ②, phase 2b)
    // =========================================================================

    /// <summary>
    /// Pose / retire un drapeau sur une case d arène.
    ///
    /// RevealCell teste déjà cell.IsFlagged (il renvoie RevealResult.Flagged),
    /// mais rien ne pouvait POSER un drapeau en arène : CellViewBase sortait de
    /// OnPointerClick sur SuppressDirectClick avant même d atteindre la branche du
    /// clic droit. Ce test était donc du code mort. Depuis la phase 2b, le garde
    /// ne bloque plus que le clic gauche, et le clic droit arrive ici.
    ///
    /// Le rafraîchissement passe par GridChanged, le canal déjà écouté par
    /// StageVisuals et StageRuntime. Il redessine toute la grille et non la seule
    /// case — c est ce que fait déjà l arène pour tous ses changements, et sa
    /// taille le permet sans qu on le sente.
    /// </summary>
    public void ToggleFlag(int x, int y)
    {
        var cell = GetCell(x, y);
        if (cell == null || cell.IsRevealed) return;

        cell.ToggleFlag();
        GridChanged?.Invoke();
        EventBus.Publish(new OnCellFlagged { X = x, Y = y, IsFlagged = cell.IsFlagged });
    }

    /// <summary>
    /// Sans objet en arène, volontairement.
    ///
    /// La réservation sert à exclure des cases d un placement ALÉATOIRE de
    /// dangers. L arène ne tire rien au sort : ses ennemis viennent du StageConfig,
    /// posés case par case par ArenaEnemyPlacer. Il n y a donc rien à exclure.
    /// Si un jour l arène génère des vagues aléatoires, c est ici qu il faudra
    /// reprendre le modèle de GridManager / UndergroundGrid.
    /// </summary>
    public void ReserveCircle(int centerX, int centerY, float radius) { }

    /// <summary>
    /// Sans objet en arène, volontairement.
    ///
    /// Le seul appelant est EnemyRoamingSystem, qui exclut déjà explicitement
    /// l arène de ses rondes (test ActiveGrid.Layer == GridLayer.Arena). En arène,
    /// les ennemis se déplacent par EnemyBehaviour.MoveTowardHero, qui passe par
    /// SetGridPosition puis par la resynchronisation de contenu de cette grille.
    /// </summary>
    public void MoveEnemyOnGrid(int fromX, int fromY, int toX, int toY) { }

    /// <summary>
    /// Réaligne le contenu des cases sur la position réelle des ennemis vivants.
    ///
    /// Pourquoi : EnemyBehaviour.MoveTowardHero déplace l EnemyInstance
    /// (SetGridPosition) sans déplacer le contenu de la case, et selon la version
    /// de EnemyInstance.Die la grille d arène n est pas toujours prévenue d une mort.
    /// Sans cette resynchronisation, une case garderait « ennemi » après le départ
    /// ou la mort de celui-ci (case incliquable, chiffres faux).
    ///
    /// Appelé automatiquement par Update dès que la liste des ennemis vivants change.
    /// Les ennemis encore cachés (pas d EnemyInstance) ne sont pas touchés.
    /// </summary>
    public void SyncEnemyContents()
    {
        if (_grid == null) return;

        // Chantier ④ 4d : on retient la DESIGNATION complete (EnemyRef), pas la seule
        // valeur d enum. Cette methode reconstruit le contenu des cases depuis les
        // ennemis vivants : si elle ne reportait que le type, un ennemi designe par
        // identifiant texte perdrait son identite a chaque resynchronisation.
        var alive = new Dictionary<Vector2Int, EnemyRef>();
        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead) continue;
            if (!IsInBounds(ei.GridX, ei.GridY)) continue;
            alive[new Vector2Int(ei.GridX, ei.GridY)] = ei.Enemy;
        }

        bool changed = false;

        // 1. Case révélée marquée « ennemi » sans ennemi vivant dessus → vider
        for (int x = 0; x < _width; x++)
            for (int y = 0; y < _height; y++)
            {
                var cell = _grid[x, y];
                if (!cell.IsRevealed) continue;
                if (!(cell.IsEnemy || cell.IsBoss)) continue;
                if (alive.ContainsKey(new Vector2Int(x, y))) continue;
                cell.Content = CellContent.Empty;
                changed = true;
            }

        // 2. Ennemi vivant sur une case non marquée → marquer
        foreach (var kv in alive)
        {
            var cell = _grid[kv.Key.x, kv.Key.y];
            if (cell.IsObstacle) continue;

            // Deja a jour ? Il faut comparer le TYPE **et** l identifiant : deux
            // ennemis peuvent partager CellContent.Enemy et ne differer que par leur
            // identifiant texte.
            if (cell.Content == kv.Value.Type && cell.EnemyId == kv.Value.Id) continue;

            // Content AVANT EnemyId : affecter Content efface EnemyId quand le
            // contenu n est pas un ennemi (voir Cell.Content).
            cell.Content = kv.Value.Type;
            cell.EnemyId = kv.Value.Id;
            changed = true;
        }

        if (changed) RecomputeNumbers(); // chiffres : mode stage uniquement
    }

    /// <summary>
    /// True s il reste au moins un ennemi (ou boss) posé sur une case encore
    /// cachée. Utilisé par l auto-combat : tant que c est vrai, le héros continue
    /// de révéler la forêt pour débusquer les ennemis qu il ne voit pas encore.
    /// </summary>
    public bool HasHiddenEnemies()
    {
        if (_grid == null) return false;
        for (int x = 0; x < _width; x++)
            for (int y = 0; y < _height; y++)
            {
                var c = _grid[x, y];
                if (c == null || c.IsRevealed) continue;
                if (c.IsEnemy || c.IsBoss) return true;
            }
        return false;
    }

    // Signature des ennemis vivants (positions + types) vue au dernier Update.
    private int _enemySignature;

    private void Update()
    {
        if (!IsBuilt) return;

        int signature = 0;
        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead) continue;
            // Somme (indépendante de l ordre de la liste) d un code par ennemi
            signature += unchecked(((ei.GridX * 73856093) ^ (ei.GridY * 19349663)
                                   ^ ((int)ei.EnemyType * 83492791)) + 1);
        }

        if (signature == _enemySignature) return;
        _enemySignature = signature;
        SyncEnemyContents();
    }

    /// <summary>Détruit la grille (reset arène).</summary>
    public void Clear()
    {
        _grid = null;
        _width = 0;
        _height = 0;
        _isStage = false;
        IsBuilt = false;
    }

    // =========================================================================
    // IGridContext
    // =========================================================================

    public int Width => _width;
    public int Height => _height;
    public float CellStep => GridGeometry.Step(_cellSize, _cellSpacing);
    public float CellSpacing => _cellSpacing;
    public float CellSize => _cellSize;

    public Cell GetCell(int x, int y) => IsInBounds(x, y) ? _grid[x, y] : null;

    public bool IsInBounds(int x, int y) =>
        _grid != null && x >= 0 && x < _width && y >= 0 && y < _height;

    /// <summary>
    /// Bloqué = hors grille, obstacle de terrain, ou danger révélé
    /// (même règle que GridManager.IsBlocked, plus le terrain).
    /// Les cases cachées ne sont pas « bloquées » ici : comme dans l aventure,
    /// c est HeroPathfinder qui refuse de marcher sur une case non révélée.
    /// </summary>
    public bool IsBlocked(int x, int y)
    {
        if (!IsInBounds(x, y)) return true;
        var cell = _grid[x, y];
        if (cell == null) return true;
        if (cell.IsObstacle) return true;
        return cell.IsDangerous && cell.IsRevealed;
    }

    /// <summary>
    /// IGridContext — mur dur (infranchissable marche ET saut) en arène :
    /// terrain non-sol / obstacle (Cell.IsObstacle) et hors-bornes. Les cases
    /// cachées non-obstacle restent survolables (survol d'arbres déjà en place en
    /// arène). Même sémantique que la surface — aucun changement de saut en arène.
    /// </summary>
    public bool IsHardWall(int x, int y)
    {
        if (!IsInBounds(x, y)) return true;
        var cell = _grid[x, y];
        return cell == null || cell.IsObstacle;
    }

    /// <summary>
    /// Révèle une case. Même déroulé que GridManager.RevealCell :
    ///   danger (ennemi, piège, boss) → révélation simple, pas de cascade
    ///   case vide ou chiffre         → cascade (FloodFill)
    /// </summary>
    public RevealResult RevealCell(int x, int y)
    {
        if (!IsInBounds(x, y)) return RevealResult.AlreadyRevealed;
        var cell = _grid[x, y];
        if (cell == null) return RevealResult.AlreadyRevealed;

        // Déjà révélée : comportement d origine de l arène (EnemyHit si ennemi dessus)
        if (cell.IsRevealed)
            return cell.IsEnemy ? RevealResult.EnemyHit : RevealResult.AlreadyRevealed;

        if (cell.IsFlagged) return RevealResult.Flagged;
        if (cell.IsObstacle) return RevealResult.AlreadyRevealed;

        if (cell.IsDangerous || cell.IsBoss)
        {
            cell.Reveal();
            Debug.Log($"<color=#00AAFF>[ArenaGrid]</color> Révélation ({x},{y}) → {cell.Content}");
            EventBus.Publish(new OnCellsRevealed { Cells = new List<Cell> { cell } });

            if (cell.IsBoss)
            {
                EventBus.Publish(new OnBossRevealed { X = x, Y = y });
                return RevealResult.BossFound;
            }

            EventBus.Publish(new OnXPGained { Amount = cell.XPValue });
            return RevealResult.EnemyHit;
        }

        // Case vide ou chiffre : cascade.
        // FloodFill renvoie un buffer statique réutilisé → on le copie avant de publier.
        var revealed = new List<Cell>(MinesweeperLogic.FloodFill(_grid, x, y, _width, _height));

        int totalXP = 0;
        foreach (var c in revealed)
            if (c.IsEmpty) totalXP += c.XPValue;
        if (totalXP > 0)
            EventBus.Publish(new OnXPGained { Amount = totalXP });

        if (revealed.Count > 0)
        {
            Debug.Log($"<color=#00AAFF>[ArenaGrid]</color> Révélation ({x},{y}) → cascade de {revealed.Count} case(s)");
            EventBus.Publish(new OnCellsRevealed { Cells = revealed });
        }

        return revealed.Count > 0 ? RevealResult.Empty : RevealResult.Number;
    }

    /// <summary>
    /// Révèle UNE seule case, sans cascade FloodFill. Utilisé au montage de
    /// l arène pour poser le héros sur une case cachée (un arbre) qui devient une
    /// seule case révélée, sans ouvrir toute la forêt connectée. En jeu, la
    /// révélation normale (RevealCell, avec cascade) reste utilisée pour les clics.
    ///
    /// Ne fait rien sur une case hors grille, déjà révélée, ou un obstacle. La
    /// case du héros n étant jamais un ennemi, aucun ennemi n apparaît ici.
    /// </summary>
    public void RevealSingle(int x, int y)
    {
        if (!IsInBounds(x, y)) return;
        var cell = _grid[x, y];
        if (cell == null || cell.IsRevealed || cell.IsObstacle) return;

        cell.Reveal();
        Debug.Log($"<color=#00AAFF>[ArenaGrid]</color> Révélation simple ({x},{y}) (placement héros)");
        EventBus.Publish(new OnCellsRevealed { Cells = new List<Cell> { cell } });
    }

    public Vector3 GridToWorld(int gx, int gy, float z = 0f)
    {
        var p = GridGeometry.CellToWorld(gx, gy, _cellSize, _cellSpacing, z);
        p.x += _worldOffset.x;
        p.y += _worldOffset.y;
        return p;
    }

    public Vector2Int WorldToGrid(Vector3 worldPos)
    {
        worldPos.x -= _worldOffset.x;
        worldPos.y -= _worldOffset.y;
        return GridGeometry.WorldToCell(worldPos, _cellSize, _cellSpacing);
    }
}
