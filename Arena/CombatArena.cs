using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// CombatArena — Orchestrateur de l arène de combat.
///
/// Composant central du mode arène (test et futur mode Colisée).
/// Configuration via Inspector : taille grille, couleur sol, position héros,
/// liste d ennemis à placer.
///
/// Flow d init :
///   Start() → yield jusqu a ce que Core/UI/Hero soient chargés
///          → ArenaGrid.Build(width, height)
///          → BuildFloor() : instancie les ArenaCellView
///          → PlaceHero(heroStartPos)
///          → PlaceEnemies() : spawn chaque entry de la liste
///          → fini — le combat se jouera naturellement au clic
///
/// REUTILISABLE :
///   - En scène TestArena.unity (standalone, utilise ArenaBootstrap)
///   - Dans Indoor (futur mode Colisée en ville) sans ArenaBootstrap
///
/// MODE STAGE (chantier Stage Arena, étape 2) :
///   Si activeStage est assigné, l arène est construite depuis ce StageConfig :
///   cases cachées, terrain, ennemis cachés, chiffres du démineur.
///   Touches : F1-F9 = stage de la palette, F10 = retour à l arène plate,
///   1-9 = config d ennemis par-dessus le stage, 0 = ennemis peints du stage.
/// </summary>
public class CombatArena : MonoBehaviour
{
    [Header("Grille")]
    [Min(3)] public int gridWidth = 10;
    [Min(3)] public int gridHeight = 10;
    [Tooltip("OBSOLÈTE — plus lu. Le pas des cases vient désormais de GridGeometry " +
             "(1.0625), source de vérité partagée par toutes les grilles. Ce champ " +
             "reste pour ne pas casser la scène ; il sera retiré plus tard.")]
    public float cellStep = GridGeometry.CellStep;
    [Tooltip("Taille visuelle d une case. Si < cellStep, laisse un gap visible entre cases.")]
    public float cellVisualSize = 1.0f;
    [Tooltip("Couleur de fond des cases.")]
    public Color floorColor = new Color(0.82f, 0.74f, 0.58f);
    [Tooltip("Centre la grille d arène à l écran (décalage pixel-perfect sur le " +
             "lattice de l aventure). Décoché : grille à l origine (0,0).")]
    public bool centerGridOnZero = true;

    [Header("Caméra")]
    [Tooltip("Si vrai, centre la Main Camera sur la grille (sans jamais zoomer).")]
    public bool autoPositionCamera = true;
    [Tooltip("Marge à respecter au-dessus et en dessous de la grille (en cases). " +
             "Si la grille tient dans cette marge → pas de scroll. Sinon → scroll " +
             "vertical, borné par cette marge (on ne défile jamais au-delà).")]
    public float cameraMargin = 1.5f;
    [Tooltip("Nombre de rangées (cases) visibles à l écran — taille de vue FIXE, " +
             "AUCUN zoom : les cases gardent toujours la même taille. Une grille plus " +
             "haute que ça défile à la molette. Règle-le pour coller à l aventure " +
             "(ex. 13). Si laissé à 0, 13 est utilisé par défaut.")]
    public float cameraVisibleRows = 13f;
    [Tooltip("Unités de monde défilées par cran de molette.")]
    public float cameraScrollStep = 1f;
    [Tooltip("Caméra de l arène. VIDE = Camera.main. Si plusieurs caméras existent " +
             "(Core + arène), assigne ICI celle qui rend l arène, sinon le zoom/scroll " +
             "agit sur la mauvaise caméra (les cases ne changent pas quand tu règles " +
             "Camera Visible Rows).")]
    public Camera arenaCamera;

    // Scroll vertical (grille plus haute que l écran)
    private bool _camScrollEnabled;
    private float _camScrollMin, _camScrollMax;
    private Camera _cam;

    [Header("Héros")]
    [Tooltip("Position initiale du héros dans la grille (x, y).")]
    public Vector2Int heroStartPos = new Vector2Int(5, 1);

    [Header("Ennemis — liste à spawner au start")]
    public List<EnemySpawnEntry> enemies = new List<EnemySpawnEntry>();

    [Header("Références (optionnel — auto si null)")]
    public ArenaGrid arenaGrid;
    public ArenaEnemyPlacer enemyPlacer;
    public Transform cellsParent;    // Parent GO pour les ArenaCellView instances

    [Header("Visuels de biome (étape 3 — vraies vues forêt/plage)")]
    [Tooltip("Base de biomes (prefabs forêt/plage, sprites d arbres et de sol). " +
             "Si vide, lue automatiquement via BiomeDatabase.Instance.")]
    public BiomeDatabase biomeDatabase;

    [Header("Côte (étape 6 — habillage de l eau peinte)")]
    [Tooltip("Jeu de sprites de côte. À assigner ici : il est dans la scène MainGrid " +
             "(non chargée en arène), donc on ne peut pas le lire automatiquement. " +
             "Vide = l eau reste une case vide.")]
    public CoastSpriteSet coastSpriteSet;
    [Tooltip("Calque de tri des tuiles d eau (sous les arbres/ennemis).")]
    public string coastSortingLayer = "Grid";
    [Tooltip("Ordre de tri des tuiles d eau dans leur calque.")]
    public int coastSortingOrder = 1;
    [Tooltip("Durée d une frame d animation des vagues (6 frames).")]
    [Range(0.1f, 5f)] public float coastFrameDuration = 0.8f;

    [Header("Grotte (étape 7 — murs autotilés + sol de grotte)")]
    [Tooltip("Jeu de sprites de grotte (murs, roche cachée, sol, chiffres). À assigner " +
             "ici : il est dans la scène MainGrid, non chargée en arène. Vide = les cases " +
             "de grotte retombent sur un pavé de secours.")]
    public CaveSpriteSet caveSpriteSet;

    [Header("Montagne (étape 8 — pièces de l aventure tamponnées)")]
    [Tooltip("Jeu de sprites de montagne (MountainSpriteSet : angles, bordures, " +
             "faces, virages, tops). À assigner ici comme la côte et la grotte. " +
             "Vide = les montagnes tamponnées ne s affichent pas (les cases restent " +
             "des obstacles).")]
    public MountainSpriteSet mountainSpriteSet;
    [Tooltip("Calque de tri des pièces de montagne.")]
    public string mountainSortingLayer = "Grid";
    [Tooltip("Ordre de tri de base (les cases basses passent devant).")]
    public int mountainSortingOrder = 3;

    [Header("Fog (étape 9 — brouillard par biome)")]
    [Tooltip("Réglages du brouillard de l arène. Surface = identique à FogOfWar " +
             "(maingrid), Underground = identique à UndergroundFog : un réglage se " +
             "transfère tel quel. enableFog = interrupteur maître ; enableSurfaceFog " +
             "et enableUndergroundFog = par biome. Le composant ArenaFog est géré " +
             "automatiquement (ajouté au runtime) ; ne rien régler dessus.")]
    public ArenaFog.Settings fogSettings = new ArenaFog.Settings();

    [Header("Config externe (optionnel — si assignée, override les champs ci-dessus)")]
    [Tooltip("ScriptableObject ArenaConfig. Si assigné, ses valeurs écrasent " +
             "les champs locaux de CombatArena au BuildArena().")]
    public ArenaConfig activeConfig;

    [Header("Configs disponibles (switch runtime par touches 1-9)")]
    [Tooltip("Liste des configs accessibles par touches 1 à 9 pendant Play. " +
             "Touche R : reset avec config active. Touche 0 : repasser aux champs locaux.")]
    public List<ArenaConfig> availableConfigs = new List<ArenaConfig>();

    [Tooltip("Afficher le mapping touches ↔ configs au Start.")]
    public bool logKeyBindings = true;

    [Header("Stages (grilles peintes — touches F1 à F9)")]
    [Tooltip("Stage chargé au démarrage. Vide = arène plate classique.")]
    public StageConfig activeStage;
    [Tooltip("Palette de stages : le n°1 se charge avec F1, le n°2 avec F2, etc. F10 = arène plate.")]
    public StagePalette stagePalette;

    [System.Serializable]
    public class EnemySpawnEntry
    {
        public CellContent enemyType = CellContent.Enemy_Wolf;
        public Vector2Int position = new Vector2Int(5, 5);
    }

    // Trackés pour le Reset
    private readonly List<GameObject> _spawnedCells = new List<GameObject>();
    private readonly List<EnemyInstance> _spawnedEnemies = new List<EnemyInstance>();

    // Origine de la grille : toujours (0,0), comme l aventure. En arène c est la
    // CAMÉRA qu on centre (PositionCamera), pas la grille. Conservé pour le calcul
    // de cadrage de la caméra.
    private Vector2 _gridOffset = Vector2.zero;

    // Vues et ennemis du stage en cours (mode stage uniquement)
    private StageVisuals _stageVisuals;
    private ArenaFog _arenaFog;

    // Index courant pour le défilement « suivant » (touches . et ,). Permet de
    // parcourir TOUTE la palette / toute la liste de configs, au-delà des 9 touches
    // directes. Synchronisé quand on charge par F1-F9 / 1-9 (ces touches restent
    // les favoris d accès direct).
    private int _stageCycleIdx = -1;
    private int _configCycleIdx = -1;

    private static readonly Key[] _stageKeys =
    {
        Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6, Key.F7, Key.F8, Key.F9
    };

    private IEnumerator Start()
    {
        // Attendre que Core/UI/Hero soient chargés (via ArenaBootstrap en standalone)
        yield return WaitForDependencies();

        // Auto-wire si pas setup dans Inspector
        if (arenaGrid == null) arenaGrid = GetComponent<ArenaGrid>() ?? gameObject.AddComponent<ArenaGrid>();
        if (enemyPlacer == null) enemyPlacer = GetComponent<ArenaEnemyPlacer>() ?? gameObject.AddComponent<ArenaEnemyPlacer>();

        BuildArena();

        if (logKeyBindings) LogKeyBindings();
    }

    /// <summary>
    /// Switch runtime via touches clavier.
    ///   F1-F9 : charger le stage stagePalette.stages[index-1] (favoris directs)
    ///   F10   : quitter le mode stage (arène plate)
    ///   .     : stage SUIVANT — défile toute la palette (au-delà des 9 touches)
    ///   1-9   : charger la config availableConfigs[index-1] (favoris directs)
    ///           (en mode stage : ses ennemis remplacent ceux du stage)
    ///   ,     : config SUIVANTE — défile toute la liste availableConfigs
    ///   0     : arène plate → champs locaux ; mode stage → ennemis peints du stage
    ///   R     : reset avec le stage / la config actifs
    /// </summary>
    private void Update()
    {
        HandleCameraScroll();

        var kb = Keyboard.current;
        if (kb == null) return;

        // Touches F1-F9 → stage de la palette
        for (int i = 0; i < _stageKeys.Length; i++)
        {
            if (!kb[_stageKeys[i]].wasPressedThisFrame) continue;

            var stage = stagePalette != null ? stagePalette.Get(i) : null;
            if (stage != null)
            {
                _stageCycleIdx = i; // le défilement « . » repartira d ici
                Debug.Log($"<color=#FFDD44>[CombatArena]</color> Switch → stage F{i + 1} '{stage.displayName}'");
                SwitchStage(stage);
            }
            else
            {
                Debug.Log($"<color=#FF8800>[CombatArena]</color> Touche F{i + 1} — " +
                          "pas de stage à cet emplacement de la palette");
            }
            return;
        }

        // Touche F10 → quitter le mode stage
        if (kb[Key.F10].wasPressedThisFrame)
        {
            if (activeStage != null)
            {
                Debug.Log("<color=#FFDD44>[CombatArena]</color> Sortie du mode stage → arène plate");
                SwitchStage(null);
            }
            return;
        }

        // Touche . → stage SUIVANT (défile toute la palette)
        if (kb[Key.Period].wasPressedThisFrame)
        {
            CycleStage(+1);
            return;
        }

        // Touches 1-9 → config availableConfigs[0..8]
        for (int i = 0; i < 9; i++)
        {
            var key = (Key)((int)Key.Digit1 + i);
            if (kb[key].wasPressedThisFrame)
            {
                if (i < availableConfigs.Count && availableConfigs[i] != null)
                {
                    _configCycleIdx = i; // le défilement « , » repartira d ici
                    Debug.Log($"<color=#FFDD44>[CombatArena]</color> Switch → config #{i + 1} " +
                              $"'{availableConfigs[i].displayName}'");
                    SwitchConfig(availableConfigs[i]);
                }
                else
                {
                    Debug.Log($"<color=#FF8800>[CombatArena]</color> Touche {i + 1} — " +
                              $"pas de config assignée a availableConfigs[{i}]");
                }
                return;
            }
        }

        // Touche , → config SUIVANTE (défile toute la liste)
        if (kb[Key.Comma].wasPressedThisFrame)
        {
            CycleConfig(+1);
            return;
        }

        // Touche 0 → repasser aux champs locaux
        if (kb[Key.Digit0].wasPressedThisFrame)
        {
            Debug.Log(activeStage != null
                ? "<color=#FFDD44>[CombatArena]</color> Switch → ennemis peints du stage"
                : "<color=#FFDD44>[CombatArena]</color> Switch → champs locaux (aucune config)");
            activeConfig = null;
            ResetArena();
            return;
        }

        // Touche R → reset avec la config active
        if (kb[Key.R].wasPressedThisFrame)
        {
            Debug.Log("<color=#FFDD44>[CombatArena]</color> Reset arena");
            ResetArena();
            return;
        }
    }

    /// <summary>
    /// Charge le stage suivant (dir=+1) de la palette, en défilant TOUTE la liste
    /// (au-delà des 9 touches F). Reprend après le dernier stage chargé.
    /// </summary>
    private void CycleStage(int dir)
    {
        int n = (stagePalette != null && stagePalette.stages != null) ? stagePalette.stages.Count : 0;
        if (n == 0)
        {
            Debug.Log("<color=#FF8800>[CombatArena]</color> Aucune palette de stages à défiler");
            return;
        }

        for (int step = 1; step <= n; step++)
        {
            int idx = Mod(_stageCycleIdx + dir * step, n);
            var stage = stagePalette.Get(idx);
            if (stage != null)
            {
                _stageCycleIdx = idx;
                Debug.Log($"<color=#FFDD44>[CombatArena]</color> Stage suivant → #{idx + 1} '{stage.displayName}'");
                SwitchStage(stage);
                return;
            }
        }
        Debug.Log("<color=#FF8800>[CombatArena]</color> Aucun stage valide dans la palette");
    }

    /// <summary>
    /// Charge la config suivante (dir=+1) de availableConfigs, en défilant TOUTE la
    /// liste (au-delà des 9 touches chiffres). Reprend après la dernière config.
    /// </summary>
    private void CycleConfig(int dir)
    {
        int n = availableConfigs != null ? availableConfigs.Count : 0;
        if (n == 0)
        {
            Debug.Log("<color=#FF8800>[CombatArena]</color> Aucune config à défiler");
            return;
        }

        for (int step = 1; step <= n; step++)
        {
            int idx = Mod(_configCycleIdx + dir * step, n);
            var cfg = availableConfigs[idx];
            if (cfg != null)
            {
                _configCycleIdx = idx;
                Debug.Log($"<color=#FFDD44>[CombatArena]</color> Config suivante → #{idx + 1} '{cfg.displayName}'");
                SwitchConfig(cfg);
                return;
            }
        }
        Debug.Log("<color=#FF8800>[CombatArena]</color> Aucune config valide dans la liste");
    }

    /// <summary>Modulo toujours positif (pour un index qui démarre à -1).</summary>
    private static int Mod(int a, int n) => ((a % n) + n) % n;

    /// <summary>Affiche le mapping touches ↔ configs en console.</summary>
    private void LogKeyBindings()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("<color=#FFDD44>[CombatArena]</color> Touches arène :");
        sb.AppendLine("  0 → champs locaux (pas de config)");
        for (int i = 0; i < 9; i++)
        {
            if (i < availableConfigs.Count && availableConfigs[i] != null)
                sb.AppendLine($"  {i + 1} → '{availableConfigs[i].displayName}'");
            else
                sb.AppendLine($"  {i + 1} → (libre)");
        }
        int cfgCount = availableConfigs != null ? availableConfigs.Count : 0;
        sb.AppendLine($"  , → config suivante (défile les {cfgCount} configs)");
        sb.AppendLine("  R → reset avec config active");
        for (int i = 0; i < _stageKeys.Length; i++)
        {
            var stage = stagePalette != null ? stagePalette.Get(i) : null;
            if (stage != null)
                sb.AppendLine($"  F{i + 1} → stage '{stage.displayName}' ({stage.width}x{stage.height})");
        }
        int stageCount = (stagePalette != null && stagePalette.stages != null) ? stagePalette.stages.Count : 0;
        sb.AppendLine($"  . → stage suivant (défile les {stageCount} stages)");
        sb.AppendLine("  F10 → arène plate (quitter le mode stage)");
        Debug.Log(sb.ToString());
    }

    /// <summary>Attend que HeroController et TurnManager soient disponibles.</summary>
    private IEnumerator WaitForDependencies()
    {
        float timeout = 5f;
        while (timeout > 0f)
        {
            if (HeroController.Instance != null && TurnManager.Instance != null)
                yield break;
            timeout -= Time.deltaTime;
            yield return null;
        }
        Debug.LogWarning("<color=#FF8800>[CombatArena]</color> Dependencies non trouvées après 5s " +
                         $"(Hero={HeroController.Instance != null}, TM={TurnManager.Instance != null})");
    }

    // =========================================================================
    // Calibration grille — reprise de l aventure
    // =========================================================================

    /// <summary>
    /// Taille et espacement des cases, lus dans GridGeometry — la source de vérité
    /// du projet — pour que l arène soit calibrée EXACTEMENT comme l aventure :
    /// une case (x,y) tombe au même endroit du monde dans les deux modes.
    ///
    /// Avant (chantier ②, phase 2a), on les reprenait de la grille d aventure
    /// (GridManager), avec un repli sur le champ local cellStep (1.05) et un
    /// espacement nul. Deux problèmes : l arène dépendait de l aventure pour se
    /// calibrer, et dans un build d arène sans la scène MainGrid le repli donnait
    /// un pas de 1.05 — soit 16.8 px, non alignable au pixel — au lieu du vrai
    /// pas de 1.0625 (17 px). La grille d arène était donc décalée par rapport
    /// aux objets posés au sol, qui utilisent GridGeometry.
    /// </summary>
    private void ResolveCellMetrics(out float cellSize, out float cellSpacing)
    {
        cellSize = GridGeometry.CellSize;
        cellSpacing = GridGeometry.CellSpacing;
    }

    /// <summary>
    /// Base de biomes : champ local, sinon l accès central BiomeDatabase.Instance.
    ///
    /// Avant (chantier ②, phase 2a), on allait la chercher dans la grille de
    /// SURFACE via GridManager.BiomeDatabaseAsset : l arène dépendait donc de la
    /// grille d aventure pour ses propres visuels. Elle ne lui demande plus rien.
    /// </summary>
    private BiomeDatabase ResolveBiomeDatabase()
    {
        if (biomeDatabase != null) return biomeDatabase;
        return BiomeDatabase.Instance;
    }

    /// <summary>
    /// Décalage pour centrer la petite grille d arène à l écran. Arrondi au pixel
    /// (16 px/unité) : la grille reste alignée pixel-perfect sur le MÊME lattice
    /// que l aventure (translation entière en pixels), donc une transition
    /// arène↔aventure se fait sans décalage. Comme tout passe par GridToWorld
    /// (vues, héros, ennemis), rien ne se décale par rapport au centre des cases.
    /// </summary>
    private Vector2 CenteringOffset(int w, int h, float cellSize, float cellSpacing)
    {
        float step = GridGeometry.Step(cellSize, cellSpacing);
        float ox = Mathf.RoundToInt(-(w - 1) * step * 0.5f * 16f) / 16f;
        float oy = Mathf.RoundToInt(-(h - 1) * step * 0.5f * 16f) / 16f;
        return new Vector2(ox, oy);
    }

    // =========================================================================
    // Construction
    // =========================================================================

    public void BuildArena()
    {
        // Nouveau run : réinitialise PV, endurance, XP et niveau du héros à chaque
        // (re)construction (changement de stage et/ou de config). Les systèmes
        // abonnés à OnRunStarted — PlayerStats, StaminaManager, barres d UI — se
        // remettent à zéro. Les systèmes d aventure (LootSystem…) sont neutralisés
        // en arène par leur garde ArenaGrid.Instance.
        EventBus.Publish(new OnRunStarted());

        // Mode stage : la grille vient du StageConfig
        if (activeStage != null)
        {
            if (BuildStage(activeStage)) return;

            Debug.LogError($"<color=#FF4444>[CombatArena]</color> Stage '{activeStage.displayName}' " +
                           "invalide — retour à l arène plate");
            activeStage = null;
        }

        // Si une config externe est assignee, appliquer ses valeurs
        if (activeConfig != null)
        {
            ApplyConfig(activeConfig);
            Debug.Log($"<color=#00FF88>[CombatArena]</color> Config appliquée : '{activeConfig.displayName}'");
        }

        Debug.Log($"<color=#00FF88>[CombatArena]</color> Build arena {gridWidth}x{gridHeight} " +
                  $"with {enemies.Count} enemies");

        ResolveCellMetrics(out float cs, out float csp);
        _gridOffset = centerGridOnZero ? CenteringOffset(gridWidth, gridHeight, cs, csp) : Vector2.zero;

        // 1. Grille logique (calibrée comme l aventure, centrée à l écran)
        arenaGrid.Build(gridWidth, gridHeight, cs, csp, _gridOffset);

        // 2. Visuel (sprites de sol)
        BuildFloor();

        // 3. Marquer ennemis dans la grille (avant placement visuel)
        foreach (var e in enemies)
        {
            if (!arenaGrid.IsInBounds(e.position.x, e.position.y))
            {
                Debug.LogWarning($"[CombatArena] {e.enemyType} position ({e.position.x},{e.position.y}) hors limites");
                continue;
            }
            arenaGrid.MarkEnemyAt(e.position.x, e.position.y, e.enemyType);
        }

        // 4. Placer le héros
        PlaceHero();

        // 5. Spawn les ennemis (prefab + EnemyInstance.Initialize)
        foreach (var e in enemies)
        {
            if (!arenaGrid.IsInBounds(e.position.x, e.position.y)) continue;
            // Interdire sur la case du héros
            if (e.position == heroStartPos)
            {
                Debug.LogWarning($"[CombatArena] {e.enemyType} à position hero — skip");
                continue;
            }
            var ei = enemyPlacer.PlaceEnemy(e.enemyType, e.position.x, e.position.y, arenaGrid);
            if (ei != null) _spawnedEnemies.Add(ei);
        }

        // 6. Positionner la caméra pour englober toute la grille
        if (autoPositionCamera) PositionCamera();

        // Arène plate : pas de biome, pas de case cachée → pas de fog.
        EnsureArenaFog();
        _arenaFog.Clear();

        Debug.Log($"<color=#00FF88>[CombatArena]</color> Arena prête — " +
                  $"{_spawnedEnemies.Count} ennemi(s) actif(s)");
    }

    /// <summary>
    /// Copie les valeurs d une ArenaConfig vers les champs locaux.
    /// Appele automatiquement au BuildArena si activeConfig est assigne.
    /// </summary>
    public void ApplyConfig(ArenaConfig cfg)
    {
        if (cfg == null) return;

        gridWidth = cfg.gridWidth;
        gridHeight = cfg.gridHeight;
        cellStep = cfg.cellStep;
        cellVisualSize = cfg.cellVisualSize;
        floorColor = cfg.floorColor;
        centerGridOnZero = cfg.centerGridOnZero;
        // heroStartPos n est plus porte par l ArenaConfig : CombatArena le decide
        // (voir PlaceHero / ResolveHeroStart).

        // Convertir ArenaConfig.EnemySpawnEntry → CombatArena.EnemySpawnEntry
        enemies.Clear();
        if (cfg.enemies != null)
        {
            foreach (var e in cfg.enemies)
            {
                if (e == null) continue;
                enemies.Add(new EnemySpawnEntry
                {
                    enemyType = e.enemyType,
                    position = e.position
                });
            }
        }
    }

    /// <summary>Change la config active ET reset l arene avec.</summary>
    public void SwitchConfig(ArenaConfig cfg)
    {
        activeConfig = cfg;
        ResetArena();
    }

    // =========================================================================
    // Mode stage
    // =========================================================================

    /// <summary>
    /// Charge un stage (null = retour à l arène plate) et reset l arène.
    /// Un changement de stage revient toujours aux ennemis peints dans le stage ;
    /// les touches 1-9 appliquent ensuite une config d ennemis par-dessus.
    /// </summary>
    public void SwitchStage(StageConfig stage)
    {
        activeStage = stage;
        activeConfig = null;
        ResetArena();
    }

    /// <summary>Construit l arène depuis un StageConfig. False si le stage est invalide.</summary>
    private bool BuildStage(StageConfig stage)
    {
        // v1 : tant que l editeur n existe pas, le texte ASCII est la source de
        // verite. On le (re)importe a chaque chargement, pour que ce qui est tape
        // dans le champ asciiSource soit exactement ce qui est joue — sans passer
        // par le menu contextuel "Importer le texte ASCII".
        if (stage.useAsciiAsSource && !string.IsNullOrWhiteSpace(stage.asciiSource))
        {
            string importErr;
            if (!stage.LoadFromAscii(stage.asciiSource, stage.defaultBiome, out importErr))
                Debug.LogError($"<color=#FF4444>[Stage]</color> '{stage.displayName}' : " +
                               $"ASCII invalide — {importErr}. Cases precedentes conservees.");
            else
                Debug.Log($"<color=#66DDFF>[Stage]</color> '{stage.displayName}' : ASCII importe " +
                          $"({stage.width}x{stage.height}, biome {stage.defaultBiome}).");
        }

        var errors = new List<string>();
        var warnings = new List<string>();
        stage.Validate(errors, warnings);

        foreach (var w in warnings)
            Debug.LogWarning($"<color=#FFAA00>[Stage]</color> '{stage.displayName}' : {w}");
        if (errors.Count > 0)
        {
            foreach (var e in errors)
                Debug.LogError($"<color=#FF4444>[Stage]</color> '{stage.displayName}' : {e}");
            return false;
        }

        gridWidth = stage.width;
        gridHeight = stage.height;

        ResolveCellMetrics(out float cs, out float csp);
        // Grille centrée à l écran via un décalage pixel-perfect, sur le même
        // lattice que l aventure. Tout passe par GridToWorld (vues, héros, ennemis),
        // donc rien ne se décale par rapport au centre des cases.
        _gridOffset = centerGridOnZero ? CenteringOffset(gridWidth, gridHeight, cs, csp) : Vector2.zero;

        // 1. Grille logique : terrain, cases cachées, contenus, chiffres
        arenaGrid.BuildFromStage(stage, cs, csp, _gridOffset);

        // 2. Config d ennemis par-dessus le stage (touches 1-9)
        if (activeConfig != null) ApplyEnemyConfigOnStage(activeConfig);

        // 3. Vraies vues de biome (forêt/plage) + apparition des ennemis par la vue.
        //    Les ennemis cachés apparaîtront à la révélation, via la vue elle-même.
        EnsureCellsParent();
        if (_stageVisuals == null) _stageVisuals = GetComponent<StageVisuals>();
        if (_stageVisuals == null) _stageVisuals = gameObject.AddComponent<StageVisuals>();
        _stageVisuals.Build(arenaGrid, cellsParent, ResolveBiomeDatabase(), enemyPlacer, cs, csp, cellVisualSize,
                            coastSpriteSet, coastSortingLayer, coastSortingOrder, coastFrameDuration,
                            caveSpriteSet,
                            mountainSpriteSet != null ? mountainSpriteSet.sprites : null,
                            stage.mountains, mountainSortingLayer, mountainSortingOrder);

        // 4. Héros + caméra
        PlaceHero();
        if (autoPositionCamera) PositionCamera();

        // 5. Fog selon le biome du stage (après le héros : la grotte a besoin de
        //    sa position pour la vision initiale). Le mode découle du biome, les
        //    interrupteurs vivent sur le composant ArenaFog.
        EnsureArenaFog();
        _arenaFog.Build(arenaGrid, stage.defaultBiome, cellVisualSize, cellsParent, fogSettings);

        Debug.Log($"<color=#00FF88>[CombatArena]</color> Stage prêt : '{stage.displayName}' " +
                  $"{gridWidth}x{gridHeight} — {_stageVisuals.SpawnedEnemyCount} ennemi(s) visible(s)" +
                  (activeConfig != null ? $" — ennemis de la config '{activeConfig.displayName}'" : "") +
                  "\n" + stage.ToAscii());
        return true;
    }

    /// <summary>
    /// Remplace les ennemis du stage par ceux d une ArenaConfig.
    /// La taille et le départ du héros restent ceux du stage.
    /// Un ennemi posé sur une case cachée sera caché ; sur un obstacle, il est ignoré.
    /// </summary>
    private void ApplyEnemyConfigOnStage(ArenaConfig cfg)
    {
        arenaGrid.ClearEnemies();

        int placed = 0, skipped = 0;
        if (cfg.enemies != null)
        {
            foreach (var e in cfg.enemies)
            {
                if (e == null) continue;

                // Ennemi sur une case infranchissable (eau, mur, montagne) ou hors
                // grille : on l oublie sans gener le jeu, avec un avertissement.
                if (!arenaGrid.MarkEnemyAt(e.position.x, e.position.y, e.enemyType))
                {
                    skipped++;
                    Debug.LogWarning($"<color=#FFAA00>[Stage]</color> {e.enemyType} en " +
                                     $"({e.position.x},{e.position.y}) ignoré : hors grille ou case infranchissable.");
                    continue;
                }
                placed++;
            }
        }

        arenaGrid.RecomputeNumbers();
        Debug.Log($"<color=#00FF88>[CombatArena]</color> Config '{cfg.displayName}' appliquée sur le stage : " +
                  $"{placed} ennemi(s) posé(s), {skipped} ignoré(s)");
    }

    private void EnsureCellsParent()
    {
        if (cellsParent != null) return;
        var parentGO = new GameObject("Cells");
        parentGO.transform.SetParent(transform, false);
        cellsParent = parentGO.transform;
    }

    /// <summary>Récupère (ou crée) le composant ArenaFog porté par cet objet.</summary>
    private void EnsureArenaFog()
    {
        if (_arenaFog == null) _arenaFog = GetComponent<ArenaFog>();
        if (_arenaFog == null) _arenaFog = gameObject.AddComponent<ArenaFog>();
    }

    /// <summary>Instancie les ArenaCellView colorés pour chaque case.</summary>
    private void BuildFloor()
    {
        EnsureCellsParent();

        for (int x = 0; x < gridWidth; x++)
        {
            for (int y = 0; y < gridHeight; y++)
            {
                var go = new GameObject($"ArenaCell_{x}_{y}");
                go.transform.SetParent(cellsParent, false);
                // Utiliser GridToWorld pour appliquer l offset
                go.transform.position = arenaGrid.GridToWorld(x, y, 0.1f);

                var view = go.AddComponent<ArenaCellView>();
                view.Setup(x, y, cellVisualSize, floorColor);

                _spawnedCells.Add(go);
            }
        }
    }

    /// <summary>Positionne la Main Camera pour que toute la grille soit visible.</summary>
    /// <summary>Caméra de l arène : champ assigné, sinon Camera.main, sinon la 1ʳᵉ trouvée.</summary>
    private Camera ResolveCamera()
    {
        if (arenaCamera != null) return arenaCamera;
        var m = Camera.main;
        if (m != null) return m;
        return FindObjectOfType<Camera>();
    }

    private void PositionCamera()
    {
        var cam = ResolveCamera();
        if (cam == null)
        {
            Debug.LogWarning("[CombatArena] Aucune caméra trouvée (assigne 'Arena Camera').");
            return;
        }
        if (!cam.orthographic)
        {
            Debug.LogWarning($"[CombatArena] Caméra '{cam.name}' non-orthographique — laissée intacte");
            return;
        }
        _cam = cam;

        // Neutralise le CameraController de l aventure s il est présent sur cette
        // caméra (MainCamera réutilisée) : il relerp la caméra vers son target et a
        // son propre scroll molette → il recentrait la vue et se battait avec le
        // scroll de l arène. En arène, c est CombatArena qui gère la caméra.
        var advCtrl = cam.GetComponent<CameraController>();
        if (advCtrl != null && advCtrl.enabled)
        {
            advCtrl.enabled = false;
            Debug.Log("<color=#FFDD44>[CombatArena]</color> CameraController de l aventure " +
                      "désactivé — l arène gère la caméra.");
        }

        // Dimensions et positions RÉELLES de la grille construite (issues du stage
        // config via ArenaGrid, placées comme les visuels avec GridToWorld), et NON
        // des champs gridWidth/gridHeight qui peuvent être ceux de l arène plate.
        int w, h; float step, centerX, gridBottomY, gridTopY;
        if (arenaGrid != null && arenaGrid.IsBuilt)
        {
            w = arenaGrid.Width; h = arenaGrid.Height; step = arenaGrid.CellStep;
            Vector3 bl = arenaGrid.GridToWorld(0, 0);
            Vector3 tr = arenaGrid.GridToWorld(w - 1, h - 1);
            centerX = (bl.x + tr.x) * 0.5f;
            gridBottomY = bl.y - 0.5f * step;
            gridTopY = tr.y + 0.5f * step;
        }
        else
        {
            w = gridWidth; h = gridHeight; step = cellStep;
            float cY = (h - 1) * step * 0.5f + _gridOffset.y;
            centerX = (w - 1) * step * 0.5f + _gridOffset.x;
            gridBottomY = cY - h * 0.5f * step;
            gridTopY = cY + h * 0.5f * step;
        }
        float centerY = (gridBottomY + gridTopY) * 0.5f;
        float halfGridH = (gridTopY - gridBottomY) * 0.5f;

        // AUCUN zoom auto : taille de vue FIXE, pilotée par les rangées visibles
        // (défaut 13). Les cases gardent toujours la même taille à l écran.
        float rows = cameraVisibleRows > 0f ? cameraVisibleRows : 13f;
        cam.orthographicSize = rows * 0.5f * step;
        float size = cam.orthographicSize;
        float z = cam.transform.position.z;

        // Scroll vertical (recalculé à CHAQUE stage). reach > 0 ⇔ grille + marge plus
        // grande que la vue ⇔ scroll nécessaire.
        float reach = halfGridH + cameraMargin * step - size;
        if (reach <= 0f)
        {
            _camScrollEnabled = false;
            cam.transform.position = new Vector3(centerX, centerY, z);
        }
        else
        {
            // Grille trop haute : scroll actif, on DÉMARRE en bas (héros spawn en bas).
            _camScrollEnabled = true;
            _camScrollMin = centerY - reach; // bas (marge basse)
            _camScrollMax = centerY + reach; // haut
            cam.transform.position = new Vector3(centerX, _camScrollMin, z);
        }

        Debug.Log($"<color=#00FF88>[CombatArena]</color> Caméra '{cam.name}' " +
                  $"({centerX:F2},{cam.transform.position.y:F2}) grille {w}x{h} " +
                  $"size={size:F2} scroll={(_camScrollEnabled ? "ACTIF (grille haute)" : "bloqué")}");
    }

    /// <summary>Scroll vertical à la molette quand la grille dépasse l écran.</summary>
    private void HandleCameraScroll()
    {
        if (!_camScrollEnabled) return;
        var mouse = Mouse.current;
        if (mouse == null) return;

        float wheel = mouse.scroll.ReadValue().y;
        if (wheel > 0.01f || wheel < -0.01f)
        {
            var cam = _cam != null ? _cam : ResolveCamera();
            if (cam == null) return;
            var p = cam.transform.position;
            p.y = Mathf.Clamp(p.y + (wheel > 0f ? cameraScrollStep : -cameraScrollStep),
                              _camScrollMin, _camScrollMax);
            cam.transform.position = p;
        }
    }

    /// <summary>
    /// Place le héros sur une case de sol marchable.
    ///
    /// Le départ vient du champ heroStartPos (décidé par le script, plus par les
    /// configs). Si cette case ne convient pas (hors grille, obstacle, ou occupée
    /// par un ennemi), on prend la case marchable la plus proche du centre-bas, en
    /// préférant une case déjà révélée. Si la case retenue est cachée (un arbre),
    /// on la révèle pour que le héros se tienne sur du sol ouvert — comme le
    /// premier clic de l aventure.
    /// </summary>
    private void PlaceHero()
    {
        var hero = HeroController.Instance;
        if (hero == null)
        {
            Debug.LogWarning("[CombatArena] HeroController.Instance null — impossible de placer le héros");
            return;
        }

        heroStartPos = ResolveHeroStart();

        // Révéler la case de départ si elle est cachée — en RÉVÉLATION SIMPLE
        // (sans cascade), pour que l arbre du héros devienne une seule case vide
        // sans ouvrir toute la forêt connectée. La cascade normale reste active
        // en jeu via les clics (RevealCell).
        var startCell = arenaGrid.GetCell(heroStartPos.x, heroStartPos.y);
        if (startCell != null && !startCell.IsRevealed)
            arenaGrid.RevealSingle(heroStartPos.x, heroStartPos.y);

        var worldPos = arenaGrid.GridToWorld(heroStartPos.x, heroStartPos.y);
        hero.transform.position = worldPos;
        hero.SetGridPosition(heroStartPos);

        // v13 arena : forcer l apparition (dans le jeu normal c est OnFirstClick
        // qui fait HasAppeared=true + enable SpriteRenderer).
        var state = HeroState.Instance;
        if (state != null) state.HasAppeared = true;

        var sr = hero.GetComponent<SpriteRenderer>();
        if (sr != null) sr.enabled = true;

        hero.RestoreIdleSprite();

        Debug.Log($"<color=#00FF88>[CombatArena]</color> Hero placé à grid({heroStartPos.x},{heroStartPos.y}) " +
                  $"world({worldPos.x:F2},{worldPos.y:F2}) HasAppeared=true, SR enabled");
    }

    /// <summary>Case où le héros peut se tenir : dans la grille, ni obstacle, ni ennemi.</summary>
    private bool IsGoodHeroCell(int x, int y)
    {
        if (!arenaGrid.IsInBounds(x, y)) return false;
        var c = arenaGrid.GetCell(x, y);
        if (c == null || c.IsObstacle) return false;
        if (c.IsEnemy || c.IsBoss) return false;
        return true;
    }

    /// <summary>
    /// Choisit une case de départ marchable : heroStartPos si elle convient, sinon
    /// la case marchable la plus proche du centre-bas (distance de Manhattan), en
    /// préférant une case déjà révélée.
    /// </summary>
    private Vector2Int ResolveHeroStart()
    {
        if (IsGoodHeroCell(heroStartPos.x, heroStartPos.y)) return heroStartPos;

        // Origine de la recherche : la position voulue si elle est dans la grille,
        // sinon le centre-bas de la grille.
        Vector2Int origin = arenaGrid.IsInBounds(heroStartPos.x, heroStartPos.y)
            ? heroStartPos
            : new Vector2Int(gridWidth / 2, 0);

        Vector2Int bestRevealed = new Vector2Int(-1, -1); int bestRevealedD = int.MaxValue;
        Vector2Int bestAny = new Vector2Int(-1, -1); int bestAnyD = int.MaxValue;

        for (int x = 0; x < gridWidth; x++)
        {
            for (int y = 0; y < gridHeight; y++)
            {
                if (!IsGoodHeroCell(x, y)) continue;
                int d = Mathf.Abs(x - origin.x) + Mathf.Abs(y - origin.y);
                if (d < bestAnyD) { bestAnyD = d; bestAny = new Vector2Int(x, y); }

                var c = arenaGrid.GetCell(x, y);
                if (c != null && c.IsRevealed && d < bestRevealedD)
                { bestRevealedD = d; bestRevealed = new Vector2Int(x, y); }
            }
        }

        if (bestRevealed.x >= 0) return bestRevealed; // sol déjà révélé, de préférence
        if (bestAny.x >= 0) return bestAny;           // sinon un arbre (sera révélé par PlaceHero)
        return new Vector2Int(gridWidth / 2, 0);      // dernier recours (Validate a refusé le tout-obstacle)
    }

    // =========================================================================
    // Reset (sans relancer Play)
    // =========================================================================

    [ContextMenu("Reset Arena")]
    public void ResetArena()
    {
        foreach (var ei in _spawnedEnemies)
            if (ei != null) Destroy(ei.gameObject);
        _spawnedEnemies.Clear();

        foreach (var cell in _spawnedCells)
            if (cell != null) Destroy(cell);
        _spawnedCells.Clear();

        // Vues et ennemis du stage précédent (sans effet en arène plate)
        if (_stageVisuals != null) _stageVisuals.Clear();
        if (_arenaFog != null) _arenaFog.Clear();

        arenaGrid?.Clear();

        BuildArena();
    }
}
