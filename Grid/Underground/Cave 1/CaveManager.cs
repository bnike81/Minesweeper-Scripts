using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// CaveManager — Transitions surface ↔ grottes.
///
/// MAPPING DIRECT :
///   Chaque portail surface connaît sa position cave exacte.
///   Chaque portail cave connaît sa position surface exacte.
///   Pas de comparaison Y — mapping strict 1:1.
///
/// GÉNÉRATION ADDITIVE :
///   GenerateCave(caveIndex) génère une cave sur l'UndergroundGrid
///   SANS effacer les caves précédentes. Appelé par MountainBuilder
///   quand la montagne se génère en surface.
///
/// SORTIE :
///   Le héros revient à la position surface du portail qu'il utilise.
/// </summary>
public class CaveManager : MonoBehaviour
{
    public static CaveManager Instance { get; private set; }

    [Header("Contenu Underground")]
    [SerializeField] private GameObject _undergroundContent;

    [Header("Références")]
    [SerializeField] private CaveGenerator _caveGenerator;
    [SerializeField] private UndergroundGrid _undergroundGrid;
    [SerializeField] private UndergroundFog _fog;

    // ── CaveSpawners ──────────────────────────────────────────────────────────

    private readonly List<CaveSpawner> _spawners = new();

    public void RegisterSpawner(CaveSpawner s)
    {
        if (s != null && !_spawners.Contains(s))
        {
            // Warning si un spawner avec le même index existe déjà
            foreach (var existing in _spawners)
                if (existing.CaveIndex == s.CaveIndex)
                    Debug.LogWarning($"[CaveManager] ⚠ CaveSpawner doublon index={s.CaveIndex} ! " +
                                    $"Vérifier Inspector : chaque montagne doit avoir un Cave Index unique.");
            _spawners.Add(s);
        }
    }
    public void UnregisterSpawner(CaveSpawner s) => _spawners.Remove(s);
    public CaveSpawner GetSpawner(int ci)
    {
        foreach (var s in _spawners) if (s.CaveIndex == ci) return s;
        return null;
    }

    // ── Portails : mapping direct surface ↔ cave ──────────────────────────────

    public struct PortalLink
    {
        public int surfaceX, surfaceY;     // position surface (main grid)
        public int caveX, caveY;           // position cave (underground grid)
        public int caveIndex;
    }

    private readonly List<PortalLink> _portalLinks = new();
    private readonly HashSet<int> _generatedCaves = new();
    private readonly Dictionary<int, CaveLayout> _caveLayouts = new();

    private PortalLink _activeLink;

    public bool IsInCave { get; private set; }
    public int ActiveCaveIndex => _activeLink.caveIndex;

    // =========================================================================
    // Ce que la sauvegarde a besoin de savoir, et de pouvoir faire (chantier ⑥ 6h3)
    // =========================================================================

    /// <summary>
    /// Le portail par lequel le heros est descendu : index de grotte et case de
    /// SURFACE de l entree. Faux s il n est pas en grotte, ou si aucun portail n est
    /// actif.
    ///
    /// C est la cle de la restauration de zone : avec ces coordonnees, le chargement
    /// rappelle EnterCave exactement comme si le joueur descendait, au lieu de
    /// reimplementer la transition — donc sans risquer d en oublier une etape.
    /// </summary>
    public bool TryGetActiveEntrance(out int caveIndex, out int surfaceX, out int surfaceY)
    {
        caveIndex = _activeLink.caveIndex;
        surfaceX = _activeLink.surfaceX;
        surfaceY = _activeLink.surfaceY;
        return IsInCave && surfaceX >= 0 && surfaceY >= 0;
    }

    /// <summary>
    /// Remonte en surface par le portail actif. Sans effet si le heros n est pas en
    /// grotte.
    ///
    /// ExitCave demande les coordonnees COTE GROTTE du portail, que l appelant
    /// exterieur n a aucune raison de connaitre : ce raccourci les prend sur le lien
    /// actif, qui est deja la bonne reponse.
    /// </summary>
    public void ExitToSurface()
    {
        if (!IsInCave) return;
        ExitCave(_activeLink.caveX, _activeLink.caveY);
    }

    /// <summary>Container parent pour les objets underground (auto-hide à la sortie).</summary>
    public Transform UndergroundContentRoot =>
        _undergroundContent != null ? _undergroundContent.transform : transform;

    /// <summary>
    /// Cet objet appartient-il au SOUS-SOL ? Test faisant AUTORITÉ, utilisé par
    /// SceneLoader pour ne pas traiter les objets de grotte comme des objets de
    /// surface égarés.
    ///
    /// POURQUOI — correction de la transition MainGrid ↔ Underground.
    ///
    /// SceneLoader.HideDynamicSurfaceObjects() cache tout EnemyInstance,
    /// GroundItem, TrapInstance, NPC… qui n est PAS dans la scène MainGrid. Son
    /// intention est de rattraper les objets de SURFACE nés dans une autre scène,
    /// parce que MainGrid n était pas la scène active au moment du spawn. Mais
    /// « pas dans MainGrid » est aussi vrai de TOUT objet de grotte — d où le
    /// comportement observé : les ennemis découverts en grotte réapparaissaient en
    /// surface avec leurs indicateurs de perception, disparaissaient de la grotte
    /// au retour, et revenaient en surface à la sortie suivante.
    ///
    /// Le test est volontairement indépendant du placement dans la hiérarchie : il
    /// accepte la racine du contenu souterrain ET les conteneurs de chaque
    /// CaveSpawner enregistré, où que ceux-ci se trouvent dans la scène.
    /// </summary>
    // =========================================================================
    // [CaveDiag] RECENSEMENT TEMPORAIRE — à retirer une fois le diagnostic fait
    //
    // Recense tous les EnemyInstance et GroundItem de la scène aux moments clés de
    // la transition, avec leur parent, leur état actif propre et hérité. Trois
    // issues possibles, et le log les distingue sans ambiguïté :
    //
    //   - l objet est ABSENT du recensement      -> il a été détruit
    //   - actifSoi=False                         -> quelqu un l a désactivé lui
    //   - actifSoi=True mais actifHier=False     -> c est un PARENT qui le masque,
    //                                               et le log dit lequel
    //
    // Filtre la console sur « [CaveDiag] ».
    // =========================================================================

    private void CaveCensus(string moment)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"[CaveDiag] ===== {moment} =====");

        var root = UndergroundContentRoot;
        sb.AppendLine($"[CaveDiag] racine sous-sol = " +
                      $"{(root != null ? root.name : "NULL")} " +
                      $"actifSoi={(root != null && root.gameObject.activeSelf)} " +
                      $"actifHier={(root != null && root.gameObject.activeInHierarchy)}");

        foreach (var s in _spawners)
        {
            if (s == null) continue;
            sb.AppendLine($"[CaveDiag] spawner cave={s.CaveIndex} " +
                          $"cells={Desc(s.CellsContainer)} " +
                          $"enemies={Desc(s.EnemiesContainer)} " +
                          $"items={Desc(s.ItemsContainer)}");
        }

        Census<EnemyInstance>(sb, "ENNEMI");
        Census<GroundItem>(sb, "OBJET");

        Debug.Log(sb.ToString());
    }

    private static string Desc(Transform t)
        => t == null ? "NULL"
                     : $"{t.name}(enfants={t.childCount},actifSoi={t.gameObject.activeSelf})";

    private void Census<T>(System.Text.StringBuilder sb, string label)
        where T : MonoBehaviour
    {
        var all = FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int n = 0;
        foreach (var c in all)
        {
            if (c == null) continue;
            var go = c.gameObject;
            bool souterrain = BelongsToUnderground(go);
            // On ne journalise que ce qui est censé appartenir au sous-sol, pour
            // ne pas noyer la console avec toute la surface.
            if (!souterrain) continue;
            n++;
            sb.AppendLine($"[CaveDiag]   {label} '{go.name}' " +
                          $"parent={(go.transform.parent != null ? go.transform.parent.name : "AUCUN")} " +
                          $"actifSoi={go.activeSelf} actifHier={go.activeInHierarchy} " +
                          $"pos={go.transform.position} scene={go.scene.name}");
        }
        sb.AppendLine($"[CaveDiag]   -> {n} {label}(s) rattache(s) au sous-sol");

        // Et ceux qui ne sont rattachés à RIEN de souterrain : les orphelins, qui
        // sont la cause probable s il en reste.
        int orphelins = 0;
        foreach (var c in all)
        {
            if (c == null) continue;
            var go = c.gameObject;
            if (BelongsToUnderground(go)) continue;
            if (go.transform.parent == null) orphelins++;
        }
        sb.AppendLine($"[CaveDiag]   -> {orphelins} {label}(s) SANS PARENT (orphelins)");
    }

    public static bool BelongsToUnderground(GameObject go)
    {
        if (go == null) return false;
        var cm = Instance;
        if (cm == null) return false;

        var t = go.transform;

        // 1. Sous la racine du contenu souterrain.
        var root = cm.UndergroundContentRoot;
        if (root != null && t.IsChildOf(root)) return true;

        // 2. Sous un CaveSpawner ou l un de ses conteneurs (cellules, ennemis,
        //    objets), même si ce spawner est placé ailleurs dans la scène.
        foreach (var s in cm._spawners)
        {
            if (s == null) continue;
            if (t.IsChildOf(s.transform)) return true;
            if (s.CellsContainer != null && t.IsChildOf(s.CellsContainer)) return true;
            if (s.EnemiesContainer != null && t.IsChildOf(s.EnemiesContainer)) return true;
            if (s.ItemsContainer != null && t.IsChildOf(s.ItemsContainer)) return true;
        }

        return false;
    }

    /// <summary>Retourne le Y min et max de la cave active dans la grille.</summary>
    public (int minY, int maxY) GetCaveYRange(int caveIndex)
    {
        if (_caveLayouts.TryGetValue(caveIndex, out var layout))
        {
            // CaveBotY = borne basse réelle de la génération (inclut zone sous portails)
            int minY = Mathf.Max(0, layout.CaveBotY);
            int maxY = layout.ExitLocalY + layout.Height / 2;
            return (minY, maxY);
        }
        return (0, 9999);
    }

    // =========================================================================
    // INIT
    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;

        if (_caveGenerator == null) _caveGenerator = GetComponentInChildren<CaveGenerator>(true);
        if (_undergroundGrid == null) _undergroundGrid = FindObjectOfType<UndergroundGrid>(true);
        if (_fog == null) _fog = FindObjectOfType<UndergroundFog>(true);

        if (_undergroundContent == null)
        {
            var visuals = FindObjectOfType<UndergroundVisuals>(true);
            if (visuals != null)
                _undergroundContent = visuals.transform.parent?.gameObject ?? visuals.gameObject;
        }
        _undergroundContent?.SetActive(false);
    }

    private void OnEnable() => EventBus.Subscribe<OnRunStarted>(OnRunStarted);
    private void OnDisable() => EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);

    private void OnRunStarted(OnRunStarted _)
    {
        _portalLinks.Clear();
        _generatedCaves.Clear();
        _caveLayouts.Clear();
        IsInCave = false;
        _undergroundContent?.SetActive(false);
        _undergroundGrid?.Clear();
    }

    /// <summary>
    /// Dereferences toutes les grottes enregistrees (portails surface, caves generees,
    /// agencements) et vide la grille souterraine. A appeler quand on recharge un etat
    /// ANTERIEUR a l apparition des montagnes (p.ex. autosave niveau 1) : les grottes
    /// etaient rattachees a des montagnes qui vont etre demontees, donc leurs
    /// enregistrements sont devenus perimes. Sans ce reset, le respawn de montagne a la
    /// remontee retomberait sur le garde-anti-doublon (RegisterEntrance) et sur
    /// _generatedCaves, et la grotte ne serait jamais recreee -> plus de grotte
    /// enterable. A n appeler qu en surface (hors grotte) : le Continuer passe par la
    /// remontee surface avant de charger.
    /// </summary>
    public void ResetForReload()
    {
        _portalLinks.Clear();
        _generatedCaves.Clear();
        _caveLayouts.Clear();
        IsInCave = false;
        _undergroundContent?.SetActive(false);
        _undergroundGrid?.Clear();
        Debug.Log("[CaveManager] Grottes deref (rechargement sous le niveau d apparition).");
    }

    // =========================================================================
    // ENREGISTREMENT DES PORTAILS SURFACE
    //
    // Appelé par MountainBuilder.AttachCaveEntrance quand la montagne spawn.
    // On stocke la position surface — la position cave sera remplie après
    // génération via LinkCavePortals().
    // =========================================================================

    public void RegisterEntrance(int gridX, int gridY, bool isBottom, int caveIndex = 0)
    {
        // Éviter les doublons
        foreach (var l in _portalLinks)
            if (l.surfaceX == gridX && l.surfaceY == gridY) return;

        _portalLinks.Add(new PortalLink
        {
            surfaceX = gridX,
            surfaceY = gridY,
            caveX = -1,
            caveY = -1,  // pas encore connu
            caveIndex = caveIndex
        });
        Debug.Log($"[CaveManager] Portail surface : ({gridX},{gridY}) cave={caveIndex}");
    }

    public void RegisterEntrance(int gridX, int gridY, bool isBottom)
        => RegisterEntrance(gridX, gridY, isBottom, 0);

    // =========================================================================
    // GÉNÉRATION ADDITIVE
    //
    // Appelé par MountainBuilder QUAND la montagne se génère.
    // Génère la cave correspondante sur l'UndergroundGrid SANS effacer
    // les caves précédentes.
    // =========================================================================

    public void GenerateCave(int caveIndex)
    {
        if (_generatedCaves.Contains(caveIndex)) return;

        // Recherche CaveGenerator si null
        if (_caveGenerator == null) _caveGenerator = GetComponentInChildren<CaveGenerator>(true);
        if (_caveGenerator == null) _caveGenerator = FindObjectOfType<CaveGenerator>(true);
        if (_caveGenerator == null)
        {
            Debug.LogError($"[CaveManager] ❌ CaveGenerator null pour cave={caveIndex}");
            return;
        }

        var spawner = GetSpawner(caveIndex);
        if (spawner != null && spawner.Config != null)
        {
            _caveGenerator._config = spawner.Config;
            Debug.Log($"[CaveManager] Config={spawner.Config.name} pour cave={caveIndex}");
        }
        else
        {
            Debug.LogWarning($"[CaveManager] ⚠ Pas de CaveSpawner/Config pour cave={caveIndex}, " +
                             $"utilise config existante={_caveGenerator._config?.name ?? "null"}");
        }

        var portals = new List<PortalLink>();
        foreach (var l in _portalLinks)
            if (l.caveIndex == caveIndex) portals.Add(l);

        Debug.Log($"[CaveManager] GenerateCave({caveIndex}) : {portals.Count} portails, " +
                  $"total links={_portalLinks.Count}");

        if (portals.Count == 0)
        {
            Debug.LogWarning($"[CaveManager] Aucun portail pour cave={caveIndex}");
            // Lister tous les portals pour diagnostic
            foreach (var l in _portalLinks)
                Debug.Log($"  → link: surface=({l.surfaceX},{l.surfaceY}) cave=({l.caveX},{l.caveY}) ci={l.caveIndex}");
            return;
        }

        bool wasActive = _undergroundContent != null && _undergroundContent.activeSelf;
        _undergroundContent?.SetActive(true);

        int entryX = portals[0].surfaceX, entryY = portals[0].surfaceY;
        int exitX = entryX, exitY = entryY;
        bool isTwoWay = true;

        if (portals.Count >= 2)
        {
            exitX = portals[1].surfaceX;
            exitY = portals[1].surfaceY;
            isTwoWay = false;
        }

        Transform cellParent = null;
        if (spawner != null)
        {
            spawner.EnsureContainers();
            cellParent = spawner.CellsContainer;
        }

        bool additive = _generatedCaves.Count > 0;
        _caveGenerator.Generate(entryX, entryY, exitX, exitY,
                                isTwoWay, additive, cellParent);

        if (_caveGenerator.Layout != null)
        {
            _caveLayouts[caveIndex] = _caveGenerator.Layout;
            LinkCavePortals(caveIndex, _caveGenerator.Layout, portals);
            _generatedCaves.Add(caveIndex);
            Debug.Log($"[CaveManager] ✅ Cave {caveIndex} générée additive={additive} " +
                      $"Entry={_caveGenerator.Layout.EntryPos} Exit={_caveGenerator.Layout.ExitPos}");
        }
        else
        {
            Debug.LogError($"[CaveManager] ❌ Cave {caveIndex} Layout null après Generate ! " +
                           $"config={_caveGenerator._config?.name ?? "null"}");
        }

        if (!wasActive) _undergroundContent?.SetActive(false);
    }

    private void LinkCavePortals(int ci, CaveLayout layout, List<PortalLink> portals)
    {
        if (portals.Count == 1)
        {
            var p = portals[0];
            p.caveX = layout.EntryPos.x;
            p.caveY = layout.EntryPos.y;
            UpdateLink(p);
        }
        else if (portals.Count >= 2)
        {
            var lo = portals[0];
            var hi = portals[1];
            if (hi.surfaceY < lo.surfaceY) { var tmp = lo; lo = hi; hi = tmp; }

            lo.caveX = layout.EntryPos.x; lo.caveY = layout.EntryPos.y;
            hi.caveX = layout.ExitPos.x; hi.caveY = layout.ExitPos.y;

            UpdateLink(lo);
            UpdateLink(hi);
        }
    }

    private void UpdateLink(PortalLink updated)
    {
        for (int i = 0; i < _portalLinks.Count; i++)
        {
            if (_portalLinks[i].surfaceX == updated.surfaceX &&
                _portalLinks[i].surfaceY == updated.surfaceY)
            {
                _portalLinks[i] = updated;
                Debug.Log($"[CaveManager] Link : surface({updated.surfaceX},{updated.surfaceY}) " +
                          $"↔ cave({updated.caveX},{updated.caveY}) ci={updated.caveIndex}");
                return;
            }
        }
    }

    // =========================================================================
    // ENTRÉE DANS LA GROTTE
    // =========================================================================

    public void EnterCave(int entranceGridX, int entranceGridY)
    {
        if (IsInCave) return;
        if (IndoorManager.Instance?.IsIndoor == true) return;

        // Trouver le PortalLink du portail surface cliqué
        PortalLink? found = null;
        foreach (var l in _portalLinks)
        {
            if (Mathf.Abs(l.surfaceX - entranceGridX) <= 1 &&
                Mathf.Abs(l.surfaceY - entranceGridY) <= 2)
            { found = l; break; }
        }
        if (!found.HasValue) return;

        int ci = found.Value.caveIndex;

        // Générer si pas encore fait OU si les liens sont incomplets
        if (!_generatedCaves.Contains(ci))
        {
            GenerateCave(ci);
        }

        // Re-lire le link APRÈS génération
        found = null;
        foreach (var l in _portalLinks)
        {
            if (Mathf.Abs(l.surfaceX - entranceGridX) <= 1 &&
                Mathf.Abs(l.surfaceY - entranceGridY) <= 2 &&
                l.caveIndex == ci)
            { found = l; break; }
        }

        // Si toujours pas lié → forcer régénération (nettoyage + retry)
        if (found.HasValue && found.Value.caveX < 0)
        {
            Debug.LogWarning($"[CaveManager] ⚠ Portail non lié, régénération cave={ci}...");
            _generatedCaves.Remove(ci);
            GenerateCave(ci);

            // Re-lire une dernière fois
            found = null;
            foreach (var l in _portalLinks)
            {
                if (Mathf.Abs(l.surfaceX - entranceGridX) <= 1 &&
                    Mathf.Abs(l.surfaceY - entranceGridY) <= 2 &&
                    l.caveIndex == ci)
                { found = l; break; }
            }
        }

        if (!found.HasValue || found.Value.caveX < 0)
        {
            Debug.LogError($"[CaveManager] ❌ Portail cave non lié ! " +
                           $"surface=({entranceGridX},{entranceGridY}) cave={ci} " +
                           $"caveX={found?.caveX ?? -99} portals={_portalLinks.Count} " +
                           $"generated={_generatedCaves.Contains(ci)}");
            return;
        }

        _activeLink = found.Value;

        _undergroundContent?.SetActive(true);

        SceneLoader.Instance?.EnterUnderground();
        EventBus.Subscribe<OnZoneTransitionComplete>(OnCaveReady);

        IsInCave = true;
        Debug.Log($"[CaveManager] ► cave={ci} " +
                  $"surface=({_activeLink.surfaceX},{_activeLink.surfaceY}) " +
                  $"→ cave=({_activeLink.caveX},{_activeLink.caveY})");
    }

    private void OnCaveReady(OnZoneTransitionComplete e)
    {
        EventBus.Unsubscribe<OnZoneTransitionComplete>(OnCaveReady);
        if (e.Zone != SceneLoader.ZoneScene.Underground) return;

        int ci = _activeLink.caveIndex;

        // Spawn hero sur le portail (+1 car le portail layout est décalé de 1 en Y)
        var spawnGrid = new Vector2Int(_activeLink.caveX, _activeLink.caveY + 1);
        var spawnWorld = _undergroundGrid.GridToWorld(spawnGrid.x, spawnGrid.y);
        HeroController.Instance?.TeleportToCave(spawnGrid.x, spawnGrid.y, spawnWorld);

        // Révéler zone safe autour du spawn (portail + voisins)
        RevealSafeZone(spawnGrid.x, spawnGrid.y);

        // ── Isoler la cave active ─────────────────────────────────────────────
        // Activer le CaveSpawner actif, désactiver les autres.
        // Les cells, ennemis et items de chaque cave sont enfants de leur spawner.
        foreach (var spawner in _spawners)
        {
            if (spawner == null) continue;
            bool isActive = spawner.CaveIndex == ci;
            spawner.CellsContainer?.gameObject.SetActive(isActive);
            spawner.EnemiesContainer?.gameObject.SetActive(isActive);
            spawner.ItemsContainer?.gameObject.SetActive(isActive);
        }

        CaveCensus($"APRES RE-ENTREE cave={ci}");  // [CaveDiag] à retirer après diagnostic

        _fog?.UpdateVision(spawnGrid.x, spawnGrid.y);
        TooltipUI.Hide();

        Debug.Log($"[CaveManager] ► Spawn cave={ci} grid=({spawnGrid.x},{spawnGrid.y})");
    }

    // =========================================================================
    // SORTIE DE LA GROTTE
    //
    // Le héros revient à la position surface du portail qu'il utilise.
    // Mapping direct : on cherche le PortalLink dont la cave pos correspond.
    // =========================================================================

    public void ExitCave(int portalCaveX, int portalCaveY)
    {
        if (!IsInCave) return;

        // Trouver le PortalLink dont la position cave correspond
        PortalLink? exitLink = null;
        int bestDist = int.MaxValue;
        foreach (var l in _portalLinks)
        {
            if (l.caveX < 0) continue; // pas encore lié
            int d = Mathf.Abs(l.caveX - portalCaveX) + Mathf.Abs(l.caveY - portalCaveY);
            if (d < bestDist) { bestDist = d; exitLink = l; }
        }

        if (!exitLink.HasValue) return;

        _activeLink = exitLink.Value;

        CaveCensus("AVANT SORTIE");           // [CaveDiag] à retirer après diagnostic
        _undergroundContent?.SetActive(false);
        CaveCensus("APRES masquage grotte");  // [CaveDiag] à retirer après diagnostic
        SceneLoader.Instance?.ExitUnderground();
        EventBus.Subscribe<OnZoneTransitionComplete>(OnReturnToSurface);

        IsInCave = false;
        Debug.Log($"[CaveManager] ◄ cave=({portalCaveX},{portalCaveY}) " +
                  $"→ surface=({_activeLink.surfaceX},{_activeLink.surfaceY})");
    }

    private void OnReturnToSurface(OnZoneTransitionComplete e)
    {
        EventBus.Unsubscribe<OnZoneTransitionComplete>(OnReturnToSurface);
        if (e.Zone != SceneLoader.ZoneScene.MainGrid) return;

        // Retour direct à la position surface du portail utilisé.
        // On veut bien une position de SURFACE ici : on demande donc sa conversion
        // à la grille de surface elle-même, au lieu de recalculer à la main avec un
        // pas codé en dur (chantier ②, phase 2a). Si elle est absente, on retombe
        // sur la formule canonique du projet, qui est la même.
        var world = GridManager.Instance != null
            ? GridManager.Instance.GridToWorld(_activeLink.surfaceX, _activeLink.surfaceY)
            : GridGeometry.CellToWorld(_activeLink.surfaceX, _activeLink.surfaceY);
        HeroController.Instance?.TeleportToCave(
            _activeLink.surfaceX, _activeLink.surfaceY, world);

        Debug.Log($"[CaveManager] ◄ Retour surface ({_activeLink.surfaceX},{_activeLink.surfaceY})");
    }

    // =========================================================================
    // SAFE ZONE — Révèle portail + voisins pour que le héros puisse bouger
    // =========================================================================

    private void RevealSafeZone(int cx, int cy)
    {
        if (_undergroundGrid == null) return;

        // On collecte les cases SÛRES de la zone de spawn (révélées ou déjà révélées)
        // pour les publier ensuite : c est ce qui relance le check d activation du
        // combat (voir plus bas).
        var zone = new List<Cell>();
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                int nx = cx + dx, ny = cy + dy;
                if (!_undergroundGrid.IsInBounds(nx, ny)) continue;
                if (!_undergroundGrid.IsFloor(nx, ny)) continue;
                var cell = _undergroundGrid.GetCell(nx, ny);
                if (cell == null) continue;
                // Ne révéler que les cases sûres (pas d'ennemis dans la zone de spawn)
                if (!cell.IsRevealed && !cell.IsDangerous)
                    cell.ForceReveal();
                zone.Add(cell);
            }
        UndergroundCellView.RefreshAllViews();

        // RELANCE DU CHECK D ACTIVATION DE COMBAT.
        //
        // Le TurnManager ne (ré)évalue les ennemis pour le combat que sur
        // OnCellsRevealed ou une action du héros. À la RE-ENTRÉE dans une grotte déjà
        // explorée, AUCUNE nouvelle case n est révélée (elles le sont déjà) et aucune
        // action n a encore eu lieu : le check ne repartait donc jamais, et les
        // ennemis déjà révélés restaient hors combat — figés, inattaquables. En
        // publiant la révélation de la zone de spawn ici (y compris cases déjà
        // révélées), on déclenche DelayedActivationCheck, qui réévalue TOUS les
        // ennemis présents. Sûr aussi à la 1re entrée (il ne fait que réévaluer).
        if (zone.Count > 0)
            EventBus.Publish(new OnCellsRevealed { Cells = zone, IsSummary = false });
    }

    // =========================================================================
    // UPDATE — Fog
    // =========================================================================

    private void Update()
    {
        if (!IsInCave || _fog == null || _undergroundGrid == null) return;
        var hero = HeroController.Instance;
        if (hero == null) return;
        var heroGrid = _undergroundGrid.WorldToGrid(hero.transform.position);
        _fog.UpdateVision(heroGrid.x, heroGrid.y);
    }
}
