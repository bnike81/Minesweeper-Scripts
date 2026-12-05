using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// Inventory - Logique pure des slots d'inventaire.
/// Singleton accessible partout via Inventory.Instance.
/// Publie OnInventoryChanged a chaque modification.
/// </summary>
public class Inventory : MonoBehaviour, ISaveable
{
    public static Inventory Instance { get; private set; }

    // Items decouverts pour la premiere fois (animation Zelda)
    private System.Collections.Generic.HashSet<ItemID> _discovered = new();

    public bool HasDiscovered(ItemID id) => _discovered.Contains(id);
    public void MarkDiscovered(ItemID id) => _discovered.Add(id);

    [Header("=== Configuration ===")]
    [Tooltip("Nombre de slots (2 lignes de 4 = 8)")]
    [SerializeField, Range(4, 16)] private int _slotCount = 8;

    [Header("=== Base de donnees ===")]
    [Tooltip("Glisse l'asset ItemDatabase ici")]
    [SerializeField] private ItemDatabase _database;

    // Appele par LootSystem si Database est null
    public void ForceInitDatabase()
    {
        if (_database != null && Database == null)
        {
            _database.Initialize();
            Database = _database;
        }
    }

    [Header("=== Bourse ===")]
    [SerializeField, ReadOnly] private int _gold = 0;

    public static ItemDatabase Database { get; set; }

    public int Gold => _gold;
    public int SlotCount => _slotCount;

    // Slot : itemData + quantite
    public class Slot
    {
        public ItemData item;
        public int quantity;
        public bool IsEmpty => item == null || quantity <= 0;
    }

    private Slot[] _slots;

    // -------------------------------------------------------------------------

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;

        if (_database != null)
        {
            _database.Initialize();
            Database = _database;
        }
        else
            Debug.LogWarning("[Inventory] ItemDatabase non assigne !");

        InitSlots();
    }

    private void OnEnable() { EventBus.Subscribe<OnRunStarted>(OnRunStarted); SaveSystem.Register(this); }
    private void OnDisable() { EventBus.Unsubscribe<OnRunStarted>(OnRunStarted); SaveSystem.Unregister(this); }

    private void OnRunStarted(OnRunStarted evt)
    {
        InitSlots();
        _gold = 0;
        EventBus.Publish(new OnInventoryChanged());
        EventBus.Publish(new OnGoldChanged { Amount = 0, Total = 0 });
    }

    private void InitSlots()
    {
        _slots = new Slot[_slotCount];
        for (int i = 0; i < _slotCount; i++)
            _slots[i] = new Slot();
    }

    // -------------------------------------------------------------------------
    // Lecture
    // -------------------------------------------------------------------------

    public Slot GetSlot(int index)
    {
        if (index < 0 || index >= _slotCount) return null;
        return _slots[index];
    }

    public Slot[] GetAllSlots() => _slots;

    public int CountItem(ItemID id)
    {
        int total = 0;
        foreach (var slot in _slots)
            if (!slot.IsEmpty && slot.item.itemID == id)
                total += slot.quantity;
        return total;
    }

    // -------------------------------------------------------------------------
    // Ajouter
    // -------------------------------------------------------------------------

    /// <summary>
    /// Ajoute un objet. Retourne true si reussi, false si inventaire plein.
    /// </summary>
    public bool AddItem(ItemData item, int quantity = 1)
    {
        if (item == null || quantity <= 0) return false;

        // Pieces d'or -> vont directement dans la bourse
        if (item.itemType == ItemType.Currency)
        {
            AddGold(quantity * item.sellValue);
            return true;
        }

        int remaining = quantity;

        // 1. Remplir les piles existantes du meme objet
        if (item.stackable)
        {
            foreach (var slot in _slots)
            {
                if (slot.IsEmpty) continue;
                if (slot.item.itemID != item.itemID) continue;
                int space = item.maxStack - slot.quantity;
                if (space <= 0) continue;
                int add = Mathf.Min(space, remaining);
                slot.quantity += add;
                remaining -= add;
                if (remaining <= 0) break;
            }
        }

        // 2. Remplir des slots vides
        while (remaining > 0)
        {
            var emptySlot = FindEmptySlot();
            if (emptySlot == null)
            {
                Debug.LogWarning("[Inventory] Plein ! " + remaining + "x " + item.displayName + " perdu.");
                EventBus.Publish(new OnInventoryChanged());
                return false;
            }
            int add = item.stackable ? Mathf.Min(item.maxStack, remaining) : 1;
            emptySlot.item = item;
            emptySlot.quantity = add;
            remaining -= add;
        }

        Debug.Log("<color=#AAFFAA>[Inventory]</color> +" + quantity + "x " + item.displayName);
        EventBus.Publish(new OnInventoryChanged());
        return true;
    }

    // -------------------------------------------------------------------------
    // Retirer
    // -------------------------------------------------------------------------

    /// <summary>
    /// Retire une quantite d'un objet. Retourne true si reussi.
    /// </summary>
    public bool RemoveItem(ItemID id, int quantity = 1)
    {
        if (CountItem(id) < quantity) return false;

        int remaining = quantity;
        foreach (var slot in _slots)
        {
            if (slot.IsEmpty || slot.item.itemID != id) continue;
            int remove = Mathf.Min(slot.quantity, remaining);
            slot.quantity -= remove;
            if (slot.quantity <= 0) { slot.item = null; slot.quantity = 0; }
            remaining -= remove;
            if (remaining <= 0) break;
        }

        EventBus.Publish(new OnInventoryChanged());
        return true;
    }

    // -------------------------------------------------------------------------
    // Bourse
    // -------------------------------------------------------------------------

    public void AddGold(int amount)
    {
        if (amount <= 0) return;
        _gold += amount;
        Debug.Log("<color=#FFD700>[Inventory]</color> +" + amount + " pieces -> total=" + _gold);
        EventBus.Publish(new OnGoldChanged { Amount = amount, Total = _gold });
    }

    public bool SpendGold(int amount)
    {
        if (_gold < amount) return false;
        _gold -= amount;
        EventBus.Publish(new OnGoldChanged { Amount = -amount, Total = _gold });
        return true;
    }

    // -------------------------------------------------------------------------
    // Utiliser un objet (pomme, steack cuit)
    // -------------------------------------------------------------------------

    public bool UseItem(ItemID id)
    {
        // Trouver l'objet
        ItemData data = null;
        foreach (var slot in _slots)
        {
            if (!slot.IsEmpty && slot.item.itemID == id)
            { data = slot.item; break; }
        }
        if (data == null) return false;

        // Appliquer l'effet - PlayerStats.Heal gere tout
        if (data.healAmount > 0)
        {
            PlayerStats.Instance?.Heal(data.healAmount);
            EventBus.Publish(new OnNotification
            {
                Message = "+" + data.healAmount + " PV (" + data.displayName + ")",
                Type = NotificationType.Item
            });
        }

        RemoveItem(id, 1);
        return true;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private Slot FindEmptySlot()
    {
        foreach (var slot in _slots)
            if (slot.IsEmpty) return slot;
        return null;
    }

    public bool IsFull()
    {
        foreach (var slot in _slots)
            if (slot.IsEmpty) return false;
        return true;
    }

    // =========================================================================
    // Sauvegarde de l INVENTAIRE (chantier 6c)
    // =========================================================================
    //
    // ─── ON ECRIT L IDENTITE, PAS LA REFERENCE ───
    //
    // Slot.item est un ItemData, c est-a-dire un ScriptableObject : une REFERENCE
    // d objet, qui ne se serialise pas. On ecrit donc l identifiant de l objet et on
    // le retrouve dans la base au chargement. C est le meme raisonnement que pour
    // les ennemis du chantier 4, et c est pour ca que ces chantiers passaient avant
    // celui-ci.
    //
    // ─── POURQUOI LE NOM DE L ENUM ET PAS SA VALEUR ───
    //
    // On ecrit « PieceOr » et non 1. Un entier se decale des qu on supprime ou
    // reordonne une valeur de l enum ItemID, et toutes les sauvegardes deviennent
    // fausses EN SILENCE : le joueur retrouve des pommes a la place de son or. Le
    // nom, lui, ne bouge qu a un renommage volontaire, et un renommage se voit.
    //
    // ─── CE QUI EST SAUVEGARDE ───
    //
    // Les emplacements (objet + quantite), l or, et la liste des objets DECOUVERTS —
    // celle qui declenche l animation de premiere decouverte. Sans elle, chaque
    // chargement ferait redecouvrir tout l inventaire.
    //
    // Pas _slotCount : c est un reglage du composant, comme les stats de PlayerStats.

    /// <summary>Etat de l inventaire, tel qu il est ecrit dans le fichier.</summary>
    [System.Serializable]
    public class InventorySave
    {
        public int gold;
        public string[] slotItem;        // nom d enum ItemID, ou null si vide
        public int[] slotQuantity;
        public string[] discovered;      // noms d enum des objets deja decouverts
    }

    public string SaveId => "player.inventory";

    /// <summary>20 : une entite du joueur, au meme rang que sa position.</summary>
    public int RestoreOrder => 20;

    public object CaptureState()
    {
        int n = _slots != null ? _slots.Length : 0;
        var d = new InventorySave
        {
            gold = _gold,
            slotItem = new string[n],
            slotQuantity = new int[n]
        };

        for (int i = 0; i < n; i++)
        {
            var s = _slots[i];
            if (s == null || s.IsEmpty) continue;
            d.slotItem[i] = s.item.itemID.ToString();
            d.slotQuantity[i] = s.quantity;
        }

        var disc = new System.Collections.Generic.List<string>();
        foreach (var id in _discovered) disc.Add(id.ToString());
        d.discovered = disc.ToArray();

        return d;
    }

    public void RestoreState(SaveState state)
    {
        if (state.IsEmpty) return;

        var d = state.As<InventorySave>();

        if (_slots == null)
        {
            Debug.LogWarning("[Save] player.inventory : emplacements pas encore crees, " +
                             "inventaire inchange.");
            return;
        }

        _gold = d.gold;

        // Vider d abord : un emplacement occupe dans la partie en cours et vide dans
        // la sauvegarde doit se vider, pas garder son contenu.
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] == null) _slots[i] = new Slot();
            _slots[i].item = null;
            _slots[i].quantity = 0;
        }

        var db = Database;
        int restored = 0, unknown = 0;

        if (d.slotItem != null)
        {
            // Le nombre d emplacements peut avoir change entre la sauvegarde et
            // maintenant (reglage du composant) : on remplit ce qui rentre, et on dit
            // ce qui ne rentre pas plutot que de le perdre en silence.
            int n = Mathf.Min(_slots.Length, d.slotItem.Length);
            for (int i = 0; i < n; i++)
            {
                if (string.IsNullOrEmpty(d.slotItem[i])) continue;
                if (!System.Enum.TryParse(d.slotItem[i], out ItemID id)) { unknown++; continue; }

                var data = db != null ? db.Get(id) : null;
                if (data == null) { unknown++; continue; }

                _slots[i].item = data;
                _slots[i].quantity = d.slotQuantity != null && i < d.slotQuantity.Length
                    ? Mathf.Max(1, d.slotQuantity[i]) : 1;
                restored++;
            }

            if (d.slotItem.Length > _slots.Length)
                Debug.LogWarning($"[Save] player.inventory : la sauvegarde avait " +
                                 $"{d.slotItem.Length} emplacements, l inventaire en a " +
                                 $"{_slots.Length}. Le surplus est perdu.");
        }

        _discovered.Clear();
        if (d.discovered != null)
            foreach (var s in d.discovered)
                if (System.Enum.TryParse(s, out ItemID id)) _discovered.Add(id);

        if (unknown > 0)
            Debug.LogWarning($"[Save] player.inventory : {unknown} objet(s) inconnu(s) " +
                             $"ignore(s) — renomme(s) dans l enum, ou absent(s) de " +
                             $"ItemDatabase.");

        // L interface ne sait pas que l inventaire a change.
        EventBus.Publish(new OnInventoryChanged());
        EventBus.Publish(new OnGoldChanged { Amount = 0, Total = _gold });

        Debug.Log($"[Save] player.inventory restaure : {restored} objet(s), {_gold} or.");
    }

}
