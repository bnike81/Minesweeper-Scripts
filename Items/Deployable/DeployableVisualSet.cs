using UnityEngine;

/// <summary>
/// DeployableVisualSet — sprites du CALQUE OBJET (seul) pour la categorie « objets
/// deposables ». Le CORPS (degaine/rengaine objet) vit sur HeroCombat et est PARTAGE par
/// toute la categorie ; seul l objet change d un DeployableVisualSet a l autre
/// (piege a loup, fumigene, ...). Exactement le pendant de WeaponVisualSet pour les armes.
///
/// Les tableaux doivent avoir le MEME nombre de frames que les tableaux de CORPS objet
/// correspondants sur HeroCombat (_objectDraw.../_objectSheath...), lus au meme index.
///
/// 1er objet = le piege a loup. Plus tard : fumigene, grenade... = nouveaux assets, zero code.
/// </summary>
[CreateAssetMenu(menuName = "MinesweeperRPG/Deployable Visual Set", fileName = "DeployableVisualSet")]
public class DeployableVisualSet : ScriptableObject
{
    public string displayName = "Piege a loup";

    [Header("Degaine (calque objet)")]
    public Sprite[] drawRight;
    public Sprite[] drawLeft;

    [Header("Rengaine (calque objet)")]
    public Sprite[] sheathRight;
    public Sprite[] sheathLeft;
}