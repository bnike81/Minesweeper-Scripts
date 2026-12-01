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
public class LootSystem : MonoBehaviour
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

    /// <summary>Retourne la LootTable correspondant au biome de la case.</summary>
    private LootTable GetTableForBiome(BiomeType biome)
    {
        return biome switch
        {
            BiomeType.Forest => _forestLootTable,
            BiomeType.Cave => _caveLootTable,
            BiomeType.Beach => _beachLootTable,
            _ => _forestLootTable   // fallback forêt
        };
    }

    // -------------------------------------------------------------------------
    // Inspector — Drops ennemis
    // -------------------------------------------------------------------------

    [Header("--- Loup ---")]
    [SerializeField, Range(0f, 1f)] private float _wolfSteakChance = 0.50f;
    [SerializeField, Range(0f, 1f)] private float _wolfHideChance = 0.15f;

    [Header("--- Ours ---")]
    [SerializeField, Range(0f, 1f)] private float _bearSteakChance = 0.65f;
    [SerializeField, Range(0f, 1f)] private float _bearHideChance = 0.25f;

    [Header("--- Mercenaire ---")]
    [Tooltip("Chance de trouver des pièces sur un mercenaire vaincu")]
    [SerializeField, Range(0f, 1f)] private float _mercGoldChance = 0.70f;
    [SerializeField, Range(1, 5)] private int _mercGoldAmount = 2;

    [Header("--- Bandit ---")]
    [SerializeField, Range(0f, 1f)] private float _banditGoldChance = 0.50f;
    [SerializeField, Range(1, 3)] private int _banditGoldAmount = 1;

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
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
        EventBus.Unsubscribe<OnCellsRevealed>(OnCellsRevealed);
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

    public void RollEnemyDrop(CellContent enemyType, Vector3 worldPos)
    {
        if (_rng == null) _rng = new System.Random();

        switch (enemyType)
        {
            case CellContent.Enemy_Wolf:
                if (Roll(_wolfSteakChance)) GiveItem(ItemID.SteackCru, 1, worldPos);
                if (Roll(_wolfHideChance)) GiveItem(ItemID.PeauAnimal, 1, worldPos);
                break;

            case CellContent.Enemy_Bear:
                if (Roll(_bearSteakChance)) GiveItem(ItemID.SteackCru, 1, worldPos);
                if (Roll(_bearHideChance)) GiveItem(ItemID.PeauAnimal, 1, worldPos);
                break;

            case CellContent.Enemy_Mercenary:
                if (Roll(_mercGoldChance)) GiveItem(ItemID.PieceOr, _mercGoldAmount, worldPos);
                break;

            case CellContent.Enemy_BanditSword:
                if (Roll(_banditGoldChance)) GiveItem(ItemID.PieceOr, _banditGoldAmount, worldPos);
                break;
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
}
