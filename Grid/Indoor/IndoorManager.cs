using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// IndoorManager — Transitions MainGrid ↔ Intérieurs Tilemap.
///
/// 6m-1b : PLUSIEURS intérieurs réglables dans l'Inspecteur.
///   Avant, un seul _indoorContent (CabaneSetup) était partagé par tous les
///   bâtiments : la tente aurait ouvert l'intérieur de la cabane. Désormais la
///   liste "Intérieurs" associe un ID logique ("cabane", "tente"...) à son
///   propre GameObject de contenu. Le spawner lie la position de surface à cet
///   ID via RegisterBuilding(x, y, id) ; à l'entrée, on active le contenu de
///   CET ID, et lui seul.
///
/// FLOW :
///   1. Spawner → RegisterBuilding(surfaceX, surfaceY, "cabane" | "tente")
///   2. BuildingDoorTrigger → EnterBuilding(x, y)
///   3. SceneLoader.EnterIndoor() → masque MainGrid + charge scène Indoor
///   4. OnIndoorSceneReady → active le contenu de l'ID + téléporte héros à la porte
///   5. Porte (marche ou clic) → ExitBuilding() → SceneLoader.ExitIndoor()
///   6. OnReturnToSurface → masque le contenu + retéléporte en surface
/// </summary>
public class IndoorManager : MonoBehaviour
{
    public static IndoorManager Instance { get; private set; }

    // ── Inspector ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Un intérieur = un ID logique + un libellé affiché + son GameObject de
    /// contenu (tilemaps + IndoorTilemapGrid). Le contenu est DÉSACTIVÉ au
    /// démarrage et ACTIVÉ uniquement quand on entre dans ce bâtiment.
    /// </summary>
    [System.Serializable]
    public class IndoorInterior
    {
        [Tooltip("ID logique, passé par le spawner via RegisterBuilding. Ex : \"cabane\", \"tente\".")]
        public string id = "cabane";

        [Tooltip("Libellé affiché dans les tooltips. Ex : \"Cabane du Berger\".")]
        public string label = "Bâtiment";

        [Tooltip("GO parent du contenu (3 Tilemaps + IndoorTilemapGrid [+ Devanture]).\n" +
                 "Doit être dans la scène Indoor, à côté des autres intérieurs.")]
        public GameObject content;
    }

    [Header("Intérieurs (+ / − dans l'Inspecteur)")]
    [Tooltip("Liste des intérieurs disponibles. Ajouter une entrée par bâtiment.\n" +
             "L'ID doit correspondre à celui passé par le spawner (RegisterBuilding).")]
    [SerializeField] private List<IndoorInterior> _interiors = new();

    [Header("Fog Indoor (partagé)")]
    [Tooltip("Composant IndoorFog sur ce GO ou un enfant — régénéré pour chaque intérieur.")]
    [SerializeField] private IndoorFog _indoorFog;

    // ── Registre des bâtiments (positions de surface, runtime) ──────────────────

    private struct Building
    {
        public int surfaceX, surfaceY;
        public string id;
        public string label;
    }

    private readonly List<Building> _buildings = new();
    private Building _active;

    // Contenu + grille de l'intérieur actif (résolus à l'entrée)
    private GameObject _activeContent;
    private IndoorTilemapGrid _tilemapGrid;

    // ── État ──────────────────────────────────────────────────────────────────

    public bool IsIndoor { get; private set; }

    /// <summary>Libellé du bâtiment actif, pour les tooltips (porte de sortie).</summary>
    public string ActiveLabel =>
        string.IsNullOrEmpty(_active.label) ? "ce bâtiment" : _active.label;

    /// <summary>Pour CaveCellView.OnPointerClick (compatibilité IGridContext).</summary>
    public IGridContext ActiveIndoor =>
        (_tilemapGrid != null && _tilemapGrid.IsReady) ? _tilemapGrid as IGridContext : null;

    /// <summary>
    /// 6m-1 : la case de SURFACE du batiment actif. La sauvegarde la lit pour
    /// rejouer l entree au chargement (strict equivalent de
    /// CaveManager.TryGetActiveEntrance pour la grotte). Faux hors interieur :
    /// l appelant ne doit alors rien enregistrer.
    /// </summary>
    public bool TryGetActiveBuilding(out int surfaceX, out int surfaceY)
    {
        surfaceX = _active.surfaceX;
        surfaceY = _active.surfaceY;
        return IsIndoor;
    }

    // =========================================================================
    // INIT
    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;

        // MASQUER tous les contenus d'intérieur au démarrage : aucune tilemap ne
        // doit être visible avant d'entrer dans le bâtiment correspondant.
        DeactivateAllInteriors();

        if (_interiors.Count == 0)
            Debug.LogWarning("[IndoorManager] ⚠️ Liste 'Intérieurs' vide dans l'Inspector !\n" +
                             "Ajouter au moins une entrée (id + libellé + contenu).");

        if (_indoorFog == null)
            _indoorFog = GetComponentInChildren<IndoorFog>(true);
        if (_indoorFog == null)
            _indoorFog = gameObject.AddComponent<IndoorFog>();
    }

    private void OnEnable() => EventBus.Subscribe<OnRunStarted>(OnRunStarted);
    private void OnDisable() => EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);

    private void OnRunStarted(OnRunStarted _)
    {
        _buildings.Clear();
        IsIndoor = false;
        _indoorFog?.Clear();
        DeactivateAllInteriors();
        _activeContent = null;
        _tilemapGrid = null;
    }

    private void DeactivateAllInteriors()
    {
        foreach (var it in _interiors)
            if (it != null && it.content != null)
                it.content.SetActive(false);
    }

    /// <summary>Retrouve l'intérieur par son ID, avec repli sur le premier si introuvable.</summary>
    private IndoorInterior ResolveInterior(string id)
    {
        foreach (var it in _interiors)
            if (it != null && it.id == id)
                return it;

        if (_interiors.Count > 0)
        {
            Debug.LogWarning($"[IndoorManager] Aucun intérieur d'id \"{id}\" — " +
                             $"repli sur \"{_interiors[0].id}\".");
            return _interiors[0];
        }
        return null;
    }

    // =========================================================================
    // ENREGISTREMENT DES BÂTIMENTS
    // =========================================================================

    public void RegisterBuilding(int surfaceX, int surfaceY, string id = "")
    {
        // Éviter les doublons (un spawner peut appeler 2× sur OnGridExtended)
        foreach (var b in _buildings)
            if (b.surfaceX == surfaceX && b.surfaceY == surfaceY) return;

        var interior = ResolveInterior(id);
        string label = interior != null
            ? interior.label
            : (string.IsNullOrEmpty(id) ? "Bâtiment" : id);

        _buildings.Add(new Building
        {
            surfaceX = surfaceX,
            surfaceY = surfaceY,
            id = id,
            label = label
        });
        Debug.Log($"[IndoorManager] Bâtiment enregistré : ({surfaceX},{surfaceY}) " +
                  $"id=\"{id}\" label=\"{label}\"");
    }

    // =========================================================================
    // ENTRÉE DANS LE BÂTIMENT
    // =========================================================================

    public void EnterBuilding(int surfaceX, int surfaceY)
    {
        if (IsIndoor) { Debug.Log("[IndoorManager] Déjà en intérieur."); return; }

        // ── Trouver le bâtiment ─────────────────────────────────────────────
        // 1) Correspondance EXACTE : la case cliquée EST la porte enregistrée.
        //    Avec plusieurs bâtiments, c'est ce qui lève toute ambiguïté.
        Building? found = null;
        foreach (var b in _buildings)
            if (b.surfaceX == surfaceX && b.surfaceY == surfaceY) { found = b; break; }

        // 2) Proximité (clic approximatif / approche du héros).
        if (!found.HasValue)
            foreach (var b in _buildings)
                if (Mathf.Abs(b.surfaceX - surfaceX) <= 1 &&
                    Mathf.Abs(b.surfaceY - surfaceY) <= 2)
                { found = b; break; }

        // 3) Bâtiment unique : tolérance historique.
        if (!found.HasValue && _buildings.Count == 1) found = _buildings[0];

        if (!found.HasValue)
        {
            Debug.LogWarning($"[IndoorManager] Aucun bâtiment près de ({surfaceX},{surfaceY}). " +
                             $"Enregistrés : {_buildings.Count}");
            return;
        }
        _active = found.Value;

        // ── Résoudre le contenu intérieur de CE bâtiment ────────────────────
        var interior = ResolveInterior(_active.id);
        _activeContent = interior?.content;
        if (_activeContent == null)
        {
            Debug.LogError($"[IndoorManager] ❌ Intérieur \"{_active.id}\" sans contenu " +
                           $"assigné dans l'Inspector — entrée annulée.");
            return;
        }

        // Charger la scène Indoor additivement → masque MainGrid
        SceneLoader.Instance?.EnterIndoor();

        // Attendre que la transition soit terminée pour téléporter le héros
        EventBus.Subscribe<OnZoneTransitionComplete>(OnIndoorSceneReady);

        IsIndoor = true;
        _leftDoorCellOnce = false;   // voir Update() : sortie en marchant sur la porte
        Debug.Log($"[IndoorManager] ► Entrée {_active.label} (id={_active.id})...");
    }

    // =========================================================================
    // SORTIE EN MARCHANT SUR LA CASE DE LA PORTE
    //
    // C est la case qui a servi à entrer, donc celle par laquelle on s attend à
    // ressortir. Avant, il n y avait que deux chemins, et aucun ne fonctionnait de
    // façon fiable :
    //
    //   - IndoorExitTrigger : un GameObject « DoorExit » à poser à la main dans la
    //     scène, avec un BoxCollider2D aligné sur la tuile de porte. Il ne réagit
    //     qu à OnTriggerEnter2D : s il manque, s il est mal aligné, ou si le héros
    //     se trouve déjà dedans, il ne se passe jamais rien.
    //   - le survol de la porte dans IndoorTilemapGrid, qui lisait la souris avec
    //     l ANCIEN Input.mousePosition alors que le reste du projet est passé au
    //     nouvel Input System — d où le tooltip qui n apparaissait pas.
    //
    // Cette boucle ne dépend ni d un collider à placer, ni de la souris : elle
    // compare la position grille du héros à la porte effective. Le héros arrive
    // une case À L INTÉRIEUR de la porte (_spawnOffset = 1 sur IndoorTilemapGrid),
    // donc pas d ambiguïté — mais on exige quand même qu il ait quitté la case de
    // la porte au moins une fois, au cas où cet offset serait mis à 0.
    // =========================================================================

    private bool _leftDoorCellOnce;

    private void Update()
    {
        if (!IsIndoor || _tilemapGrid == null || !_tilemapGrid.IsReady) return;

        var hero = HeroController.Instance;
        if (hero == null || hero.IsMoving) return;

        if (!_tilemapGrid.IsEffectiveDoor(hero.GridPosition))
        {
            _leftDoorCellOnce = true;
            return;
        }

        if (!_leftDoorCellOnce) return;

        Debug.Log($"[IndoorManager] Héros sur la porte " +
                  $"({hero.GridPosition.x},{hero.GridPosition.y}) → sortie.");
        ExitBuilding(hero.GridPosition.x, hero.GridPosition.y);
    }

    private void OnIndoorSceneReady(OnZoneTransitionComplete e)
    {
        EventBus.Unsubscribe<OnZoneTransitionComplete>(OnIndoorSceneReady);
        if (e.Zone != SceneLoader.ZoneScene.Indoor) return;

        // Activer le contenu indoor de l'intérieur actif (tilemaps visibles)
        if (_activeContent != null)
        {
            _activeContent.SetActive(true);
            Debug.Log($"[IndoorManager] Contenu \"{_active.id}\" activé.");
        }

        // Retrouver IndoorTilemapGrid dans CE contenu
        _tilemapGrid = _activeContent != null
            ? _activeContent.GetComponentInChildren<IndoorTilemapGrid>(true)
            : null;

        if (_tilemapGrid == null)
        {
            Debug.LogError($"[IndoorManager] ❌ IndoorTilemapGrid introuvable dans le contenu " +
                           $"\"{_active.id}\" !\nVérifier que la TileMapGrid porte le script.");
            return;
        }

        // Transmettre la position de retour surface
        _tilemapGrid.SetSurfaceReturnPos(
            new Vector2Int(_active.surfaceX, _active.surfaceY));

        // ── Aligner la porte indoor sur la porte outdoor (même système de coords) ─
        _tilemapGrid.AlignToOutdoorDoor(new Vector2Int(_active.surfaceX, _active.surfaceY));

        // ── Générer la grille + fog indoor ────────────────────────────────────
        _indoorFog?.Generate(_tilemapGrid);

        // ── Téléporter le héros à la porte ────────────────────────────────────
        var spawnWorld = _tilemapGrid.HeroSpawnWorldPos;
        var spawnGrid = _tilemapGrid.HeroSpawnGrid;
        HeroController.Instance?.TeleportToCave(spawnGrid.x, spawnGrid.y, spawnWorld);

        TooltipUI.Hide();

        Debug.Log($"[IndoorManager] ► Dans {_active.label} " +
                  $"— spawn ({spawnGrid.x},{spawnGrid.y}) world={spawnWorld}");
    }

    // =========================================================================
    // SORTIE DU BÂTIMENT
    // =========================================================================

    public void ExitBuilding(int doorX = 0, int doorY = 0)
    {
        if (!IsIndoor) return;

        // Masquer le contenu indoor actif + nettoyer le fog
        _indoorFog?.Clear();
        if (_activeContent != null) _activeContent.SetActive(false);

        // Décharger la scène Indoor
        SceneLoader.Instance?.ExitIndoor();

        EventBus.Subscribe<OnZoneTransitionComplete>(OnReturnToSurface);

        IsIndoor = false;
        _tilemapGrid = null;
    }

    private void OnReturnToSurface(OnZoneTransitionComplete e)
    {
        EventBus.Unsubscribe<OnZoneTransitionComplete>(OnReturnToSurface);
        if (e.Zone != SceneLoader.ZoneScene.MainGrid) return;

        // Retéléporter le héros en surface.
        //
        // On lit bien GridManager ici, et c est VOULU : la destination est une case
        // de SURFACE (la porte du bâtiment d où l on sort), pas une case de la grille
        // active. On demande donc la conversion à la grille de surface elle-même au
        // lieu de refaire le calcul à la main avec un pas codé en dur — même
        // correction que CaveManager en phase 2a. Chantier ②, phase 2c.
        var returnWorld = GridManager.Instance != null
            ? GridManager.Instance.GridToWorld(_active.surfaceX, _active.surfaceY)
            : GridGeometry.CellToWorld(_active.surfaceX, _active.surfaceY);
        HeroController.Instance?.TeleportToCave(
            _active.surfaceX, _active.surfaceY, returnWorld);

        Debug.Log($"[IndoorManager] ◄ Retour surface ({_active.surfaceX},{_active.surfaceY})");
    }
}
