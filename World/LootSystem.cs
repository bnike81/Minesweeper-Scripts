using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// LootSystem — Gère les drops d'objets dans la grille.
///
/// ITEMS AU SOL : chaque biome a sa propre LootTable (ScriptableObject).
///   Quand une case vide est révélée, on lit cell.Biome → LootTable du biome
///   → roll chaque entrée de la table indépendamment.
///
/// DROPS ENNEMIS : configurés par ennemi (steak, peau, pièces).
///
/// Tous les taux sont réglables dans l'Inspector.
/// </summary>
public class LootSystem : MonoBehaviour, ISaveable
{
    public static LootSystem Instance { get; private set; }

    // -------------------------------------------------------------------------
    // Inspector — Tables de loot par biome
    // -------------------------------------------------------------------------

    [Header("═══ Loot par biome ═══")]
    [Tooltip("Table de loot pour les cases Forest")]
    [SerializeField] private LootTable _forestLootTable;

    [Tooltip("Table de loot pour les cases Cave")]
    [SerializeField] private LootTable _caveLootTable;

    [Tooltip("Table de loot pour les cases Beach")]
    [SerializeField] private LootTable _beachLootTable;

    [Tooltip("Table de loot pour les cases FirForest (îlot sapin : branche, résine, framboise)")]
    [SerializeField] private LootTable _firLootTable;

    /// <summary>Retourne la LootTable correspondant au biome de la case.</summary>
    private LootTable GetTableForBiome(BiomeType biome)
    {
        return biome switch
        {
            BiomeType.Forest => _forestLootTable,
            BiomeType.Cave => _caveLootTable,
            BiomeType.Beach => _beachLootTable,
            BiomeType.FirForest => _firLootTable,
            _ => _forestLootTable   // fallback forêt
        };
    }

    // -------------------------------------------------------------------------
    // Drops ennemis — PLUS DE CHAMPS ICI (chantier ④ 4f)
    // -------------------------------------------------------------------------
    //
    // Six champs sérialisés vivaient ici — _wolfSteakChance, _wolfHideChance,
    // _bearSteakChance, _bearHideChance, _mercGoldChance/_mercGoldAmount,
    // _banditGoldChance/_banditGoldAmount — lus par un switch sur le type d'ennemi.
    // Ajouter un ennemi avec du butin demandait donc d'éditer ce fichier ET
    // d'ajouter des champs dans l'Inspector.
    //
    // Le butin est maintenant une donnée de l'ennemi : EnemyData.drops, avec
    // EnemyDefaults pour les valeurs d'origine. Leurs chiffres ont été repris à
    // l'identique, ils ne sont pas perdus.

    // -------------------------------------------------------------------------
    // État interne
    // -------------------------------------------------------------------------

    private System.Random _rng;

    // -------------------------------------------------------------------------
    // Lifecycle
    // -------------------------------------------------------------------------

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
        EventBus.Subscribe<OnCellsRevealed>(OnCellsRevealed);
        SaveSystem.Register(this);              // chantier 6d
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
        EventBus.Unsubscribe<OnCellsRevealed>(OnCellsRevealed);
        SaveSystem.Unregister(this);            // chantier 6d
    }

    private void OnRunStarted(OnRunStarted evt)
    {
        _rng = new System.Random();
        _droppedCells = new HashSet<(GridLayer, int, int)>();
    }

    // -------------------------------------------------------------------------
    // Drop au sol — par biome
    // -------------------------------------------------------------------------

    private void OnCellsRevealed(OnCellsRevealed evt)
    {
        // Pas de butin en mode arène/stage : la grille active y est une ArenaGrid.
        if (ArenaGrid.Instance != null) return;

        if (_rng == null) _rng = new System.Random();
        var gm = ActiveGrid.Current;
        if (gm == null) return;

        GridLayer layer = ActiveGrid.Layer;

        foreach (var c in evt.Cells)
        {
            if (c.Content != CellContent.Empty && c.Content != CellContent.Number)
                continue;

            var key = (layer, c.X, c.Y);
            if (_droppedCells.Contains(key)) continue;
            _droppedCells.Add(key);
            if (CellOccupancy.IsOccupied(layer, c.X, c.Y)) continue;
            if (CellOccupancy.HasGroundItem(layer, c.X, c.Y)) continue;

            // ── Trouver la LootTable du biome de cette case ──────────────
            var table = GetTableForBiome(c.Biome);
            if (table == null || !table.HasEntries) continue;

            // Position monde : on la demande à la grille ACTIVE, qui applique son
            // propre décalage (la grotte a son _worldOriginY). Avant la sous-étape
            // 2d il y avait ici un cas particulier sur BiomeType.Cave et un calcul
            // à la main pour tout le reste — deux façons de faire la même chose,
            // dont une qui ignorait le décalage dès que le biome n était pas Cave.
            Vector3 worldPos = gm.GridToWorld(c.X, c.Y);

            // Roll chaque entrée indépendamment — un seul drop par case
            bool dropped = false;
            foreach (var entry in table.entries)
            {
                if (dropped) break;
                if (entry.item == ItemID.None) continue;
                if (Roll(entry.chance))
                {
                    int qty = entry.maxPerCell > 1
                        ? _rng.Next(1, entry.maxPerCell + 1)
                        : 1;
                    GiveItem(entry.item, qty, worldPos, c.Biome);
                    dropped = true;
                }
            }
        }
    }

    // Cache des cases déjà servies, pour éviter les doublons du flood fill.
    //
    // Indexé PAR CALQUE (chantier ②, sous-étape 2d) : il ne l était pas, donc une
    // case servie en surface interdisait tout butin sur la MÊME case en grotte ou
    // en arène, pour le reste de la partie.
    private HashSet<(GridLayer, int, int)> _droppedCells
        = new HashSet<(GridLayer, int, int)>();

    // ─── Les registres d occupation ont DÉMÉNAGÉ ───────────────────────────────
    //
    // Ils vivaient ici, en statiques privés indexés (x, y) SANS calque :
    //
    //     private static readonly HashSet<(int, int)> _occupiedCells   = new();
    //     private static readonly HashSet<(int, int)> _groundItemCells = new();
    //
    // Donc un arbre posé en (5,3) sur la surface marquait (5,3) occupé partout, et
    // le butin refusait de tomber sur cette case en grotte comme en arène. Et un
    // système de BUTIN n avait pas à être le propriétaire du registre d occupation
    // du monde : le pathfinding, les spawners de secteurs et les PNJ posent la
    // même question.
    //
    // Ils sont désormais dans World/CellOccupancy.cs, indexés (GridLayer, x, y)
    // sur le patron de BattlefieldEffectRegistry. Chantier ②, sous-étape 2d.

    // -------------------------------------------------------------------------
    // Drop ennemi — appelé depuis CellView après révélation ennemi
    // -------------------------------------------------------------------------

    /// <summary>
    /// Fait tomber le butin d un ennemi vaincu, d apres SES DONNEES.
    ///
    /// ─── ATTENTION : CETTE METHODE N A AUCUN APPELANT ───
    ///
    /// Elle n en avait deja aucun avant le chantier ④ : le commentaire d origine
    /// annonçait « appelé depuis CellView après révélation ennemi », mais CellView
    /// ne l appelle pas, et rien d autre non plus. Les ennemis ne lachent donc rien
    /// en jeu, et cette sous-etape ne change pas ca — brancher le butin est une
    /// decision de jeu, pas une cloture de chantier.
    ///
    /// Ce qui change : le butin est devenu une DONNEE de l ennemi. Le jour ou on
    /// branchera l appel, ajouter un ennemi avec du butin ne demandera aucune ligne
    /// de code, et un ennemi defini par identifiant texte fonctionnera aussi — d ou
    /// le parametre EnemyRef et non CellContent.
    ///
    /// Chaque entree est tiree independamment : un ennemi peut tout lacher, ou rien.
    /// </summary>
    public void RollEnemyDrop(EnemyRef enemy, Vector3 worldPos)
    {
        if (_rng == null) _rng = new System.Random();

        var drops = EnemyStats.Drops(enemy);
        for (int i = 0; i < drops.Length; i++)
        {
            var d = drops[i];
            if (d == null || d.item == ItemID.None) continue;
            if (!Roll(d.chance)) continue;

            int lo = Mathf.Max(1, d.minQuantity);
            int hi = Mathf.Max(lo, d.maxQuantity);
            int qty = lo == hi ? lo : _rng.Next(lo, hi + 1);

            GiveItem(d.item, qty, worldPos);
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private void GiveItem(ItemID id, int quantity, Vector3 worldPos,
                          BiomeType biome = BiomeType.Forest)
    {
        if (Inventory.Instance == null) return;

        // Si Database pas encore init, on force l'initialisation
        if (Inventory.Database == null)
            Inventory.Instance.ForceInitDatabase();

        if (Inventory.Database == null)
        {
            Debug.LogWarning("[LootSystem] Database introuvable — vérifie que ItemDatabase est assigné sur le GameObject Inventory");
            return;
        }

        var itemData = Inventory.Database.Get(id);
        if (itemData == null) return;

        SpawnGroundItem(itemData, quantity, worldPos, biome);

        Debug.Log("<color=#FFD700>[LootSystem]</color> Drop au sol : "
            + quantity + "x " + itemData.displayName
            + $" (biome={biome})");
    }

    private bool Roll(float chance)
    {
        return (float)_rng.NextDouble() < chance;
    }

    // -------------------------------------------------------------------------
    // Spawn objet au sol
    // -------------------------------------------------------------------------

    // ── Pool de GroundItems (réutilisation — évite Instantiate/Destroy répétés) ──
    [Header("Pool GroundItems")]
    [Tooltip("Prefab avec SpriteRenderer + GroundItem + BoxCollider2D (optionnel)")]
    [SerializeField] private GroundItem _groundItemPrefab;

    private readonly Queue<GroundItem> _groundItemPool = new Queue<GroundItem>(64);

    private GroundItem GetOrCreateGroundItem()
    {
        while (_groundItemPool.Count > 0)
        {
            var existing = _groundItemPool.Dequeue();
            if (existing != null) { existing.gameObject.SetActive(true); return existing; }
        }
        if (_groundItemPrefab != null)
        {
            var go2 = Instantiate(_groundItemPrefab);
            go2.gameObject.SetActive(false);
            return go2;
        }
        // Fallback : création manuelle
        var fallback = new GameObject("GroundItem");
        fallback.AddComponent<SpriteRenderer>();
        var gi = fallback.AddComponent<GroundItem>();
        var col2 = fallback.AddComponent<BoxCollider2D>();
        col2.size = Vector2.one * 0.8f;
        return gi;
    }

    /// <summary>
    /// Appelé par GroundItem quand l'item est ramassé → retourne au pool.
    /// </summary>
    public static void ReturnToPool(GroundItem item)
    {
        if (Instance == null || item == null) return;
        item.gameObject.SetActive(false);
        Instance._groundItemPool.Enqueue(item);
    }

    /// <summary>Spawn d'un item FIXE (planté au sol, pas de flottement), rendu SOUS les items
    /// volants. Superposable (ne vérifie pas l'occupation : un javelot peut se planter sur une
    /// case déjà occupée par un fixe, ex. coffre). Ex : javelot planté récupérable.</summary>
    public void SpawnFixedGroundItem(ItemData itemData, int quantity, Vector3 worldPos,
                                     BiomeType biome = BiomeType.Forest)
        => SpawnGroundItem(itemData, quantity, worldPos, biome, true);

    /// <param name="biome">
    /// Conservé pour les appelants, mais il ne décide PLUS du parentage ni de
    /// l ordre d affichage — c est le calque actif qui le fait (voir ci-dessous).
    /// </param>
    private void SpawnGroundItem(ItemData itemData, int quantity, Vector3 worldPos,
                                BiomeType biome = BiomeType.Forest, bool isFixed = false)
    {
        var item = GetOrCreateGroundItem();
        // Dé-parenter si recyclé du pool (un item cave pourrait encore être sous _undergroundContent)
        item.transform.SetParent(null, false);
        item.transform.position = worldPos + new Vector3(0f, 0f, -0.2f);
        item.transform.localScale = Vector3.one * 0.6f;

        // ─── « Suis-je en grotte ? » se demande au CALQUE, pas au biome ──────────
        //
        // C était auparavant : bool isCave = biome == BiomeType.Cave;
        //
        // Or le biome est un paramètre OPTIONNEL de GiveItem, qui vaut
        // BiomeType.Forest par défaut. Le dépôt par révélation de case le passe
        // bien (GiveItem(..., c.Biome)), mais RollEnemyDrop — tout le butin des
        // ennemis tués — appelle GiveItem(..., worldPos) SANS biome. Un objet
        // lâché par un ennemi tué en grotte était donc traité comme un objet de
        // surface, et n était pas parenté sous _undergroundContent.
        //
        // Conséquence observée : il devenait un objet RACINE de la scène MainGrid
        // (celle qui reste active pendant qu on est en grotte). Il était visible au
        // moment du dépôt, parce qu on l active explicitement juste après. Mais à
        // la sortie puis au retour en grotte, SceneLoader.SetMainGridVisible(false)
        // désactive TOUS les objets racines de MainGrid — donc l objet
        // disparaissait, sans avoir été ramassé, et ne revenait jamais.
        //
        // Le calque actif est la bonne source : il est juste quel que soit le biome
        // de la case et quel que soit le chemin de dépôt. Même leçon que le
        // chantier ② — ne pas déduire la couche d une donnée qui n est pas la
        // couche.
        bool isCave = ActiveGrid.Layer == GridLayer.Underground;

        var sr = item.GetComponent<SpriteRenderer>();
        if (sr != null)
        {
            sr.sprite = itemData.icon;
            sr.sortingLayerName = "CellContent";
            // Volant : 8 (surface) / 7 (cave, sous le fog). Fixe : SOUS les ennemis (ordre 7)
            // → l'ennemi passe devant le javelot planté. Surface 4, cave 6 (au-dessus du sol cave 5).
            sr.sortingOrder = isFixed ? (isCave ? 6 : 4) : (isCave ? 7 : 8);
        }

        // Cave : parenter sous _undergroundContent → auto-hide quand on sort
        if (isCave && CaveManager.Instance != null)
        {
            item.transform.SetParent(CaveManager.Instance.UndergroundContentRoot, true);
        }

        item.Initialize(itemData, quantity, isFixed);
        item.gameObject.SetActive(true);
    }

    // =========================================================================
    // Sauvegarde des OBJETS AU SOL (chantier 6d)
    // =========================================================================
    //
    // ─── POURQUOI ICI ET PAS SUR GroundItem ───
    //
    // Chaque objet au sol est un GameObject du pool, detruit et recree a volonte :
    // aucun n a d identite stable a travers un chargement. C est donc le systeme qui
    // les cree qui les sauvegarde, en bloc.
    //
    // ─── ON ECRIT LA CASE, PAS LA POSITION MONDE ───
    //
    // Un objet au sol flotte — GroundItemBobManager le fait osciller — donc sa
    // position monde a l instant de la sauvegarde n est pas une donnee, c est une
    // frame d animation. On ecrit la case, et on recalcule la position monde au
    // chargement : l objet repart de son point de repos.
    //
    // ─── _droppedCells FAIT PARTIE DE L ETAT ───
    //
    // Ce registre empeche de redeposer du butin sur une case qui en a deja eu. Sans
    // lui, recharger et revenir sur une zone ferait retomber du butin deja ramasse.
    //
    // ─── CE QUI N EST PAS SAUVEGARDE ───
    //
    // Les objets FIXES (isFixed) : ils sont poses par la generation ou les secteurs,
    // pas par le butin, et ils reviendront avec leur createur. Les sauvegarder
    // risquerait de les dupliquer.

    /// <summary>Etat des objets au sol, tel qu il est ecrit dans le fichier.</summary>
    [System.Serializable]
    public class GroundItemsSave
    {
        // Tableaux paralleles : un objet = un index dans les trois.
        public string[] item;        // nom d enum ItemID
        public int[] quantity;
        public int[] x;
        public int[] y;

        // Cases ayant deja laisse tomber du butin, pour ne pas en redeposer.
        public int[] droppedX;
        public int[] droppedY;
        public int[] droppedLayer;
    }

    public string SaveId => "world.grounditems";

    /// <summary>
    /// 25 : apres la grille (10) et apres l inventaire (20). L inventaire d abord,
    /// pour qu un objet ramasse ne puisse pas se retrouver a la fois en main et au sol.
    /// </summary>
    public int RestoreOrder => 25;

    public object CaptureState()
    {
        var items = new List<string>();
        var qty = new List<int>();
        var xs = new List<int>();
        var ys = new List<int>();

        var all = Object.FindObjectsOfType<GroundItem>(true);
        for (int i = 0; i < all.Length; i++)
        {
            var gi = all[i];
            if (gi == null || gi.ItemData == null) continue;
            if (gi.IsFixed) continue;                  // pose par la generation
            if (!gi.gameObject.activeInHierarchy) continue;   // dans le pool, pas en jeu

            items.Add(gi.ItemData.itemID.ToString());
            qty.Add(gi.Quantity);
            xs.Add(gi.GridX);
            ys.Add(gi.GridY);
        }

        var dx = new List<int>();
        var dy = new List<int>();
        var dl = new List<int>();
        if (_droppedCells != null)
            foreach (var (layer, cx, cy) in _droppedCells)
            {
                dl.Add((int)layer); dx.Add(cx); dy.Add(cy);
            }

        if (items.Count == 0 && dx.Count == 0) return null;

        return new GroundItemsSave
        {
            item = items.ToArray(),
            quantity = qty.ToArray(),
            x = xs.ToArray(),
            y = ys.ToArray(),
            droppedX = dx.ToArray(),
            droppedY = dy.ToArray(),
            droppedLayer = dl.ToArray()
        };
    }

    public void RestoreState(SaveState state)
    {
        // Retirer les objets au sol de la partie en cours, meme si le morceau est
        // absent : une sauvegarde sans objet au sol veut dire « il n y en avait pas »,
        // pas « laisse ceux-la ».
        ClearDroppedGroundItems();

        if (_droppedCells == null) _droppedCells = new HashSet<(GridLayer, int, int)>();
        _droppedCells.Clear();

        if (state.IsEmpty) return;

        var d = state.As<GroundItemsSave>();

        // Le registre des cases deja pillees
        if (d.droppedX != null && d.droppedY != null && d.droppedLayer != null)
        {
            int m = Mathf.Min(d.droppedX.Length, Mathf.Min(d.droppedY.Length, d.droppedLayer.Length));
            for (int i = 0; i < m; i++)
                _droppedCells.Add(((GridLayer)d.droppedLayer[i], d.droppedX[i], d.droppedY[i]));
        }

        // Les objets eux-memes
        if (d.item == null) { Debug.Log("[Save] world.grounditems : aucun objet au sol."); return; }

        var db = Inventory.Database;
        int n = Mathf.Min(d.item.Length, Mathf.Min(d.quantity.Length, Mathf.Min(d.x.Length, d.y.Length)));
        int restored = 0, unknown = 0;

        for (int i = 0; i < n; i++)
        {
            if (!System.Enum.TryParse(d.item[i], out ItemID id)) { unknown++; continue; }

            var data = db != null ? db.Get(id) : null;
            if (data == null) { unknown++; continue; }

            var grid = ActiveGrid.Current;
            if (grid == null || !grid.IsInBounds(d.x[i], d.y[i])) { unknown++; continue; }

            SpawnGroundItem(data, Mathf.Max(1, d.quantity[i]), grid.GridToWorld(d.x[i], d.y[i]));
            restored++;
        }

        if (unknown > 0)
            Debug.LogWarning($"[Save] world.grounditems : {unknown} objet(s) ignore(s) — " +
                             $"identifiant inconnu, absent d ItemDatabase, ou case hors grille.");

        Debug.Log($"[Save] world.grounditems restaure : {restored} objet(s) au sol, " +
                  $"{_droppedCells.Count} case(s) deja pillee(s).");
    }

    /// <summary>
    /// Retire les objets au sol issus du BUTIN. Les objets fixes restent : ils
    /// appartiennent a la generation, pas a la partie.
    /// </summary>
    private static void ClearDroppedGroundItems()
    {
        var all = Object.FindObjectsOfType<GroundItem>(true);
        int n = 0;
        for (int i = 0; i < all.Length; i++)
        {
            var gi = all[i];
            if (gi == null || gi.IsFixed) continue;
            Destroy(gi.gameObject);
            n++;
        }
        if (n > 0) Debug.Log($"[Save] {n} objet(s) au sol retire(s) avant restauration.");
    }

}
