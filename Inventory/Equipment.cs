using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// Equipment - Gere les 4 slots d'equipement du joueur.
/// Publie OnEquipmentChanged quand un equipement change.
/// </summary>
public class Equipment : MonoBehaviour, ISaveable
{
    public static Equipment Instance { get; private set; }

    // Equipements actuellement portes
    private Dictionary<EquipSlot, EquipmentData> _equipped
        = new Dictionary<EquipSlot, EquipmentData>();

    // -------------------------------------------------------------------------
    // Proprietes calculees
    // -------------------------------------------------------------------------

    public int AttackDamage
    {
        get
        {
            int total = 0;
            foreach (var e in _equipped.Values)
                if (e != null) total += e.attackDamage;
            return total;
        }
    }

    public int Defense
    {
        get
        {
            int total = 0;
            foreach (var e in _equipped.Values)
                if (e != null) total += e.defense;
            return total;
        }
    }

    public int BonusMaxHP
    {
        get
        {
            int total = 0;
            foreach (var e in _equipped.Values)
                if (e != null) total += e.bonusMaxHP;
            return total;
        }
    }

    public float XPMultiplier
    {
        get
        {
            float total = 0f;
            foreach (var e in _equipped.Values)
                if (e != null) total += e.xpBonusPercent;
            return 1f + total / 100f;
        }
    }

    public bool HasWeapon => _equipped.ContainsKey(EquipSlot.Weapon)
                          && _equipped[EquipSlot.Weapon] != null;

    // -------------------------------------------------------------------------
    // Lifecycle
    // -------------------------------------------------------------------------

    [Header("=== Arme de depart (test) ===")]
    [Tooltip("Arme equipe au demarrage pour tester le combat. Laisse vide en prod.")]
    [SerializeField] private EquipmentData _startWeapon;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void Start()
    {
        // Equipe l'arme de depart si definie (pour les tests)
        if (_startWeapon != null)
            Equip(_startWeapon);
    }

    private void OnEnable() { EventBus.Subscribe<OnRunStarted>(OnRunStarted); SaveSystem.Register(this); }
    private void OnDisable() { EventBus.Unsubscribe<OnRunStarted>(OnRunStarted); SaveSystem.Unregister(this); }

    private void OnRunStarted(OnRunStarted evt)
    {
        _equipped.Clear();
        EventBus.Publish(new OnEquipmentChanged());
    }

    // -------------------------------------------------------------------------
    // API publique
    // -------------------------------------------------------------------------

    public EquipmentData GetEquipped(EquipSlot slot)
    {
        _equipped.TryGetValue(slot, out var result);
        return result;
    }

    /// <summary>
    /// Equipe un objet dans son slot.
    /// Si un objet est deja equipe, le remet dans l'inventaire.
    /// </summary>
    public void Equip(EquipmentData data)
    {
        if (data == null) return;

        // Desequiper l'ancien si present
        if (_equipped.TryGetValue(data.slot, out var old) && old != null)
            Unequip(data.slot);

        _equipped[data.slot] = data;

        Debug.Log("<color=#AAFFFF>[Equipment]</color> Equipe : " + data.displayName);
        EventBus.Publish(new OnEquipmentChanged());
        EventBus.Publish(new OnNotification
        {
            Message = data.displayName + " equipe !",
            Type = NotificationType.Item
        });
    }

    /// <summary>
    /// Desequipe un slot et remet l'objet dans l'inventaire.
    /// </summary>
    public void Unequip(EquipSlot slot)
    {
        if (!_equipped.TryGetValue(slot, out var data) || data == null) return;

        _equipped[slot] = null;
        Inventory.Instance?.AddItem(data, 1);

        Debug.Log("<color=#AAFFFF>[Equipment]</color> Desequipe : " + data.displayName);
        EventBus.Publish(new OnEquipmentChanged());
    }

    // =========================================================================
    // Sauvegarde de l EQUIPEMENT (chantier 6c)
    // =========================================================================
    //
    // EquipmentData herite d ItemData, donc il porte deja itemID : l equipement se
    // designe exactement comme un objet d inventaire, par le NOM de l enum et non
    // par sa valeur (voir Inventory pour le pourquoi).
    //
    // La restauration passe par Equip(), pas par une ecriture directe dans
    // _equipped : Equip applique les bonus — attaque, defense, PV max, XP, butin —
    // et publie OnEquipmentChanged. Ecrire le dictionnaire a la main donnerait un
    // equipement affiche mais sans effet, ce qui est le pire des deux mondes.

    /// <summary>Etat de l equipement, tel qu il est ecrit dans le fichier.</summary>
    [System.Serializable]
    public class EquipmentSave
    {
        public string[] slot;        // nom d enum EquipSlot
        public string[] item;        // nom d enum ItemID
    }

    public string SaveId => "player.equipment";

    /// <summary>
    /// 21 : juste apres l inventaire. Si un jour l equipement devait consommer un
    /// emplacement d inventaire, l ordre compte.
    /// </summary>
    public int RestoreOrder => 21;

    public object CaptureState()
    {
        var slots = new System.Collections.Generic.List<string>();
        var items = new System.Collections.Generic.List<string>();

        foreach (var kv in _equipped)
        {
            if (kv.Value == null) continue;
            slots.Add(kv.Key.ToString());
            items.Add(kv.Value.itemID.ToString());
        }

        return new EquipmentSave { slot = slots.ToArray(), item = items.ToArray() };
    }

    public void RestoreState(SaveState state)
    {
        if (state.IsEmpty) return;

        var d = state.As<EquipmentSave>();
        if (d.slot == null || d.item == null) return;

        // Tout retirer d abord : un emplacement equipe dans la partie en cours et vide
        // dans la sauvegarde doit se vider, bonus compris.
        var current = new System.Collections.Generic.List<EquipSlot>(_equipped.Keys);
        foreach (var s in current)
            if (_equipped[s] != null) Unequip(s);

        var db = Inventory.Database;
        int restored = 0, unknown = 0;
        int n = Mathf.Min(d.slot.Length, d.item.Length);

        for (int i = 0; i < n; i++)
        {
            if (!System.Enum.TryParse(d.item[i], out ItemID id)) { unknown++; continue; }

            var data = db != null ? db.Get(id) as EquipmentData : null;
            if (data == null) { unknown++; continue; }

            Equip(data);          // applique les bonus et publie OnEquipmentChanged
            restored++;
        }

        if (unknown > 0)
            Debug.LogWarning($"[Save] player.equipment : {unknown} piece(s) inconnue(s) " +
                             $"ignoree(s) — renommee(s), absente(s) d ItemDatabase, ou " +
                             $"plus de type EquipmentData.");

        Debug.Log($"[Save] player.equipment restaure : {restored} piece(s).");
    }

}
