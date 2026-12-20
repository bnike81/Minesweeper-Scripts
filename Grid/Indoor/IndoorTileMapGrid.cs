using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// IndoorTilemapGrid — Même système de coordonnées que MainGrid.
///
/// DÉTECTION AUTO DE LA PORTE :
///   Scan le bord bas du tilemap pour trouver le trou dans le mur (case sol sans mur).
///   Pas besoin de régler DoorTilePos à la main.
///
/// COORDONNÉES :
///   Après AlignToOutdoorDoor, l'offset (_ox, _oy) place la porte à la même
///   position monde que la porte de la cabane en MainGrid.
///   GridToWorld(x,y) = (x*cs + _ox, y*cs + _oy)
///   WorldToGrid(w)   = (round((w.x-_ox)/cs), round((w.y-_oy)/cs))
/// </summary>
public class IndoorTilemapGrid : MonoBehaviour, IGridContext
{
    [Header("Tilemaps (assigner dans l'Inspector)")]
    [SerializeField] private Tilemap _background;
    [SerializeField] private Tilemap _wallBackground;
    [SerializeField] private Tilemap _collisions;

    [Header("Porte")]
    [Tooltip("Coordonnées de la porte dans le tilemap (en cellules absolues tilemap).\n" +
             "Laissez (0,0) pour auto-détection du trou dans le bord bas.")]
    [SerializeField] private Vector2Int _doorTilePos;
    [SerializeField, Range(0, 3)] private int _spawnOffset = 1;

    [Header("Correction d'alignement")]
    [Tooltip("Décalage constant entre la porte indoor et la porte outdoor.\n" +
             "Si l'intérieur est décalé de +5 en X et +2 en Y par rapport à la porte,\n" +
             "mettre (5, 2) ici. Le tilemap sera shifté de (-5, -2) cases.")]
    [SerializeField] private Vector2Int _alignCorrection = Vector2Int.zero;

    // ── Données ───────────────────────────────────────────────────────────────
    private float _cs;          // CellStep (= GridGeometry.CellStep)
    private float _ox, _oy;    // offset monde appliqué par AlignToOutdoorDoor
    private BoundsInt _bounds;
    private Cell[,] _cells;

    // ── IGridContext ──────────────────────────────────────────────────────────
    public int Width => _bounds.size.x;
    public int Height => _bounds.size.y;
    // Métriques : lues dans GridGeometry (source de vérité du projet) et non plus
    // sur la grille de surface. Un intérieur n a pas à dépendre de MainGrid pour
    // connaître la taille de ses propres cases. Voir chantier ②, phase 2a.
    public float CellStep => _cs;
    public float CellSpacing => GridGeometry.CellSpacing;
    public float CellSize => GridGeometry.CellSize;

    public bool IsReady { get; private set; }
    public Vector2Int DoorTilePos { get; private set; }
    public Vector2Int SurfaceReturnPos { get; private set; }
    public void SetSurfaceReturnPos(Vector2Int p) => SurfaceReturnPos = p;

    /// <summary>Porte effective (auto-détectée + correction d'alignement).</summary>
    public Vector2Int EffectiveDoor =>
        new Vector2Int(DoorTilePos.x + _alignCorrection.x,
                       DoorTilePos.y + _alignCorrection.y);

    /// <summary>Vérifie si la position grille est la porte de sortie.</summary>
    public bool IsEffectiveDoor(Vector2Int gridPos) =>
        gridPos.x == EffectiveDoor.x && gridPos.y == EffectiveDoor.y;

    /// <summary>Position de spawn = porte effective + offset vers l'intérieur.</summary>
    public Vector3 HeroSpawnWorldPos
    {
        get
        {
            int ex = DoorTilePos.x + _alignCorrection.x;
            int ey = DoorTilePos.y + _alignCorrection.y + _spawnOffset;
            return GridToWorld(ex, ey);
        }
    }
    public Vector2Int HeroSpawnGrid
    {
        get
        {
            int ex = DoorTilePos.x + _alignCorrection.x;
            int ey = DoorTilePos.y + _alignCorrection.y + _spawnOffset;
            return new Vector2Int(ex, ey);
        }
    }

    // ── Coordonnées ───────────────────────────────────────────────────────────

    public Vector3 GridToWorld(int gx, int gy, float z = 0f) =>
        new Vector3(gx * _cs + _ox, gy * _cs + _oy, z);

    public Vector2Int WorldToGrid(Vector3 w) =>
        new Vector2Int(
            Mathf.RoundToInt((w.x - _ox) / _cs),
            Mathf.RoundToInt((w.y - _oy) / _cs));

    // ── Grille ────────────────────────────────────────────────────────────────

    public Cell GetCell(int x, int y)
    {
        if (_cells == null || !IsInBounds(x, y)) return null;
        return _cells[x - _bounds.xMin, y - _bounds.yMin];
    }

    public bool IsInBounds(int x, int y) =>
        _cells != null &&
        x >= _bounds.xMin && x < _bounds.xMax &&
        y >= _bounds.yMin && y < _bounds.yMax;

    public bool IsBlocked(int x, int y)
    {
        if (!IsInBounds(x, y)) return true;

        // La porte effective est toujours marchable (sinon le héros ne peut pas y aller)
        var door = EffectiveDoor;
        if (x == door.x && y == door.y) return false;

        var tp = new Vector3Int(x, y, 0);
        if (_wallBackground?.GetTile(tp) != null) return true;
        if (_collisions?.GetTile(tp) != null) return true;
        if (_background?.GetTile(tp) == null) return true;
        return false;
    }

    /// <summary>
    /// IGridContext — mur dur (infranchissable marche ET saut) en intérieur.
    /// Un intérieur est entièrement révélé d'entrée : il n'y a ni fog ni case
    /// cachée franchissable, donc aucune distinction entre « bloqué » et « dur ».
    /// Tout ce qui bloque la marche (mur, collision, hors-bâtiment) bloque aussi
    /// le saut : IsHardWall reflète exactement IsBlocked, porte effective comprise.
    /// </summary>
    public bool IsHardWall(int x, int y) => IsBlocked(x, y);

    public RevealResult RevealCell(int x, int y)
    {
        // Utiliser la porte effective (avec correction d'alignement)
        var door = EffectiveDoor;
        if (x == door.x && y == door.y)
        {
            // Passer par ApproachThenExitBuilding (comme le clic porte) : marche jusqu'a la
            // porte PUIS sortie, et surtout respecte le cheat dev "instant portals". L'ancien
            // appel direct a ExitBuilding court-circuitait l'approche ET le cheat.
            HeroController.Instance?.ApproachThenExitBuilding(x, y);
            return RevealResult.Empty;
        }
        return RevealResult.AlreadyRevealed;
    }

    // =========================================================================
    // IGridContext — membres sans objet en intérieur (chantier ②, phase 2b)
    //
    // Un intérieur n est pas une grille de démineur : tout y est visible d entrée,
    // il n y a ni case cachée, ni danger, ni combat. Ce fichier ne contient aucune
    // ligne touchant à CellContent ou aux ennemis, et EnemyInstance le notait déjà
    // (« IndoorTileMapGrid : actuellement pas de combat Indoor → rien »).
    //
    // Ces quatre membres existent donc pour satisfaire l interface, et ne font
    // volontairement rien. Le jour où un intérieur accueillera un combat — une
    // cave de maison, un donjon de bâtiment — c est ici qu il faudra reprendre le
    // modèle de GridManager.
    // =========================================================================

    /// <summary>Sans objet : aucune case cachée à marquer en intérieur.</summary>
    public void ToggleFlag(int x, int y) { }

    /// <summary>Sans objet : aucun danger placé aléatoirement en intérieur.</summary>
    public void ReserveCircle(int centerX, int centerY, float radius) { }

    /// <summary>Sans objet : pas de combat en intérieur.</summary>
    public void OnEnemyDefeated(int x, int y) { }

    /// <summary>Sans objet : pas d ennemi en ronde en intérieur.</summary>
    public void MoveEnemyOnGrid(int fromX, int fromY, int toX, int toY) { }

    // =========================================================================
    // ALIGNEMENT sur la porte outdoor
    // =========================================================================

    public void AlignToOutdoorDoor(Vector2Int outdoorDoor)
    {
        _cs = GridGeometry.CellStep;

        // S'assurer que la grille est construite (avec auto-détection porte)
        if (_cells == null) BuildGrid();

        // Position monde cible = position outdoor de la porte
        float targetX = outdoorDoor.x * _cs;
        float targetY = outdoorDoor.y * _cs;

        // Porte effective = auto-détectée + correction
        int effDoorX = DoorTilePos.x + _alignCorrection.x;
        int effDoorY = DoorTilePos.y + _alignCorrection.y;

        // On veut : GridToWorld(effDoorX, effDoorY) = (targetX, targetY)
        _ox = targetX - effDoorX * _cs;
        _oy = targetY - effDoorY * _cs;

        // Repositionner le Unity Grid
        var gridTf = _background?.transform.parent;
        if (gridTf != null)
            gridTf.position = new Vector3(_ox, _oy, 0f);

        Debug.Log($"[IndoorTilemapGrid] Aligné : porte auto={DoorTilePos} " +
                  $"correction=({_alignCorrection.x},{_alignCorrection.y}) " +
                  $"effective=({effDoorX},{effDoorY}) " +
                  $"→ world({targetX:F2},{targetY:F2}), offset=({_ox:F2},{_oy:F2})");
        Debug.Log($"[IndoorTilemapGrid] HeroSpawn grid={HeroSpawnGrid} " +
                  $"world={HeroSpawnWorldPos}");
    }

    // =========================================================================
    // CONSTRUCTION DE LA GRILLE
    // =========================================================================

    private void Awake() => BuildIfNeeded();
    private void OnEnable() => BuildIfNeeded();

    private void BuildIfNeeded()
    {
        if (_background != null && _cells == null)
            BuildGrid();
    }

    public void BuildGrid()
    {
        if (_background == null)
        {
            Debug.LogError("[IndoorTilemapGrid] ❌ Background Tilemap non assigné !");
            return;
        }

        _cs = GridGeometry.CellStep;

        // Lire l'offset courant du Grid Unity
        var gridTf = _background.transform.parent;
        if (gridTf != null) { _ox = gridTf.position.x; _oy = gridTf.position.y; }

        // Comprimer les bounds
        _background.CompressBounds();
        _wallBackground?.CompressBounds();
        _collisions?.CompressBounds();

        _bounds = _background.cellBounds;
        void Expand(Tilemap tm)
        {
            if (tm == null) return;
            var b = tm.cellBounds;
            _bounds.xMin = Mathf.Min(_bounds.xMin, b.xMin);
            _bounds.yMin = Mathf.Min(_bounds.yMin, b.yMin);
            _bounds.xMax = Mathf.Max(_bounds.xMax, b.xMax);
            _bounds.yMax = Mathf.Max(_bounds.yMax, b.yMax);
        }
        Expand(_wallBackground);
        Expand(_collisions);

        int w = _bounds.size.x, h = _bounds.size.y;
        if (w <= 0 || h <= 0)
        {
            Debug.LogWarning("[IndoorTilemapGrid] Tilemaps vides !");
            return;
        }

        // Créer les cells
        _cells = new Cell[w, h];
        for (int xi = 0; xi < w; xi++)
            for (int yi = 0; yi < h; yi++)
            {
                var cell = new Cell(xi + _bounds.xMin, yi + _bounds.yMin, BiomeType.None);
                cell.ForceReveal();
                _cells[xi, yi] = cell;
            }

        // ── Auto-détecter la porte ────────────────────────────────────────────
        DoorTilePos = _doorTilePos != Vector2Int.zero
            ? _doorTilePos          // valeur manuelle dans l'Inspector
            : AutoDetectDoor();     // scan automatique du bord bas

        IsReady = true;

        Debug.Log($"[IndoorTilemapGrid] ✅ {w}×{h} cases. " +
                  $"Bounds=({_bounds.xMin},{_bounds.yMin})→({_bounds.xMax},{_bounds.yMax}) " +
                  $"Porte={DoorTilePos} cs={_cs:F3}");
    }

    /// <summary>
    /// Cherche le trou dans le bord bas du tilemap :
    /// case avec Background mais SANS WallBackground ni Collisions.
    /// </summary>
    private Vector2Int AutoDetectDoor()
    {
        int y = _bounds.yMin; // bord bas
        for (int x = _bounds.xMin; x < _bounds.xMax; x++)
        {
            var tp = new Vector3Int(x, y, 0);
            bool hasSol = _background?.GetTile(tp) != null;
            bool hasWall = _wallBackground?.GetTile(tp) != null
                        || _collisions?.GetTile(tp) != null;
            if (hasSol && !hasWall)
            {
                Debug.Log($"[IndoorTilemapGrid] Porte auto-détectée en ({x},{y})");
                return new Vector2Int(x, y);
            }
        }

        // Fallback : centre du bord bas
        int cx = (_bounds.xMin + _bounds.xMax) / 2;
        Debug.LogWarning($"[IndoorTilemapGrid] Aucune porte trouvée, fallback centre ({cx},{y})");
        return new Vector2Int(cx, y);
    }

    // =========================================================================
    // UPDATE — Tooltip porte
    // =========================================================================

    private bool _tooltipShown;
    private Camera _cam;

    private void Update()
    {
        if (!IsReady || IndoorManager.Instance == null || !IndoorManager.Instance.IsIndoor)
        {
            if (_tooltipShown) { TooltipUI.Hide(); _tooltipShown = false; }
            return;
        }

        // 6m-2 : pendant le sommeil, la porte ne doit ni afficher de tooltip ni
        // laisser sortir — on reste endormi jusqu au reveil (clic sur le sac/heros).
        if (RestController.Instance != null && RestController.Instance.IsResting)
        {
            if (_tooltipShown) { TooltipUI.Hide(); _tooltipShown = false; }
            return;
        }

        // Camera.main est NULL dans ce projet (caméra de Core non taggée MainCamera) :
        // on reprend le repli maison (FindObjectOfType) déjà utilisé par le rideau de
        // game-over, mis en cache. Sans lui, le clic de sortie sur la porte ne marchait
        // jamais — on ne sortait qu'en MARCHANT sur la porte.
        if (_cam == null)
            _cam = Camera.main != null ? Camera.main : FindObjectOfType<Camera>();
        var cam = _cam;
        if (cam == null) return;

        // Position monde de la souris — via le NOUVEL Input System.
        //
        // C était Input.mousePosition, l ancienne API. Le reste du projet est passé
        // au nouvel Input System (TooltipUI, GameModeConfig, HeroController), et
        // selon la configuration d « Active Input Handling » l ancienne API peut
        // renvoyer (0,0) en silence. La position souris tombait alors dans le coin
        // bas-gauche de l écran, donc jamais sur la porte : le tooltip « Sortir de
        // la cabane » n apparaissait jamais, et le clic de sortie non plus.
        var mouse = UnityEngine.InputSystem.Mouse.current;
        Vector3 mouseScreen = mouse != null
            ? (Vector3)mouse.position.ReadValue()
            : Input.mousePosition;
        float camDist = Mathf.Abs(cam.transform.position.z);
        Vector3 mouseWorld = cam.ScreenToWorldPoint(
            new Vector3(mouseScreen.x, mouseScreen.y, camDist));

        // Convertir en coordonnées grille indoor
        Vector2Int mouseGrid = WorldToGrid(mouseWorld);

        if (IsEffectiveDoor(mouseGrid))
        {
            if (!_tooltipShown)
            {
                // 6m-1b : libellé du bâtiment actif (plus de "cabane" en dur,
                // désormais correct pour la tente et tout futur intérieur).
                TooltipUI.Show($"Sortir de {IndoorManager.Instance?.ActiveLabel ?? "ce bâtiment"}");
                _tooltipShown = true;
            }

            // ─── SORTIE AU CLIC SUR LA PORTE ──────────────────────────────────
            //
            // Cette boucle savait déjà reconnaître la porte — elle affiche
            // « Sortir de la cabane » — mais rien n agissait sur le clic. La seule
            // sortie câblée était IndoorExitTrigger : un GameObject « DoorExit »
            // à poser à la main dans la scène, avec un BoxCollider2D aligné sur la
            // tuile de porte, et qui ne déclenche que sur OnTriggerEnter2D. S il
            // manque, s il est mal aligné, ou si le héros se trouve DÉJÀ dans le
            // collider parce qu il vient d y être téléporté en entrant, il ne se
            // passe jamais rien : on reste enfermé.
            //
            // Le clic sur la porte est le pendant naturel de la grotte, où l on
            // clique la case du portail pour remonter (UndergroundCellView). Comme
            // l intérieur est une tilemap et n a pas de vues de case, c est ici
            // qu il faut le gérer.
            //
            // On ignore le clic pendant un déplacement, pour ne pas déclencher la
            // transition au milieu d une marche en cours.
            if (mouse != null && mouse.leftButton.wasPressedThisFrame)
            {
                var hero = HeroController.Instance;
                if (hero == null || !hero.IsMoving)
                {
                    TooltipUI.Hide();
                    _tooltipShown = false;
                    var door = EffectiveDoor;
                    Debug.Log($"[IndoorTilemapGrid] Clic porte ({door.x},{door.y}) → marche puis sortie.");
                    HeroController.Instance?.ApproachThenExitBuilding(door.x, door.y);
                    return;
                }
            }
        }
        else if (_tooltipShown)
        {
            TooltipUI.Hide();
            _tooltipShown = false;
        }
    }

    // =========================================================================
    // SHOW / HIDE
    // =========================================================================

    public void Show() => gameObject.SetActive(true);
    public void Hide() => gameObject.SetActive(false);
}
