using UnityEngine;

/// <summary>
/// ItemData - ScriptableObject definissant un objet du jeu.
/// Creer via Assets -> Create -> MinesweeperRPG -> ItemData
/// </summary>
[CreateAssetMenu(fileName = "Item_", menuName = "MinesweeperRPG/ItemData")]
public class ItemData : ScriptableObject
{
    [Header("=== Identite ===")]
    public ItemID itemID;
    public string displayName;
    [TextArea(2, 4)]
    public string description;
    public ItemType itemType;
    public Rarity rarity = Rarity.Common;

    [Header("=== Visuel ===")]
    public Sprite icon;

    [Header("=== Pile ===")]
    [Tooltip("Peut s'accumuler en pile (pomme x3, branches x5...)")]
    public bool stackable = true;
    [Tooltip("Quantite max par slot")]
    public int maxStack = 99;

    [Header("=== Effets ===")]
    [Tooltip("PV restaures a l'utilisation (0 = aucun soin)")]
    public int healAmount = 0;

    [Tooltip("Valeur en pieces si vendu")]
    public int sellValue = 1;

    [Tooltip("Prix d'achat chez un marchand (0 = non achetable)")]
    public int buyValue = 0;

    [Header("=== Munition (chantier ⑤ reduit) ===")]
    [Tooltip("Cet objet est une MUNITION : il va au compteur de l arme et non dans " +
             "l inventaire. C est le cas du javelot ramasse au sol.\n\n" +
             "Avant, HeroInteraction testait « item.itemID == ItemID.Javelin » en dur : " +
             "une deuxieme munition — fleche, carreau, pierre de fronde — aurait demande " +
             "d editer le code du heros.\n\n" +
             "Cocher pour une nouvelle munition. Le javelot est reconnu meme sans coche, " +
             "par le repli decrit dans IsAmmo.")]
    public bool isAmmo = false;

    /// <summary>
    /// Cet objet est-il une munition ? C est LA question a poser, jamais itemID.
    ///
    /// ─── POURQUOI UN REPLI SUR ItemID.Javelin ───
    ///
    /// Le drapeau isAmmo se relit FAUX sur un asset enregistre avant son existence —
    /// et l asset du javelot l a ete. Sans ce repli, le javelot cesserait d etre
    /// reconnu comme munition des l application de ce fichier : il partirait dans
    /// l inventaire au lieu du compteur, et seulement jusqu a ce que la case soit
    /// cochee a la main. Une regression silencieuse pour un gain de proprete.
    ///
    /// Le repli disparaitra quand le javelot aura sa case cochee ; en attendant il
    /// ne coute rien, et toute NOUVELLE munition passe par le drapeau.
    /// </summary>
    public bool IsAmmo => isAmmo || itemID == ItemID.Javelin;
}
