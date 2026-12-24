using UnityEngine;

/// <summary>
/// WeaponVisualSet — sprites du CALQUE ARME (seul) pour la catégorie « armes à une
/// main ». Le corps (mouvements d attaque/dégaine/heurt) vit sur HeroCombat et est
/// partagé par toute la catégorie ; seule l arme change d un WeaponVisualSet à l autre.
///
/// 1ʳᵉ arme = la dague. Plus tard : épée, sabre, etc. = nouveaux assets, zéro code.
///
/// Les tableaux doivent avoir le MÊME nombre de frames que les tableaux de CORPS
/// correspondants sur HeroCombat (ils sont lus au même index). Tous sont
/// redimensionnables dans l Inspector.
/// </summary>
[CreateAssetMenu(menuName = "MinesweeperRPG/Weapon Visual Set", fileName = "WeaponVisualSet")]
public class WeaponVisualSet : ScriptableObject
{
    public string displayName = "Dague";

    [Header("Attaque 1 (calque arme)")]
    public Sprite[] attack1Right;
    public Sprite[] attack1Left;

    [Header("Attaque 2 (calque arme)")]
    public Sprite[] attack2Right;
    public Sprite[] attack2Left;

    [Header("Dégaine (calque arme)")]
    public Sprite[] drawRight;
    public Sprite[] drawLeft;

    [Header("Rengaine (calque arme)")]
    public Sprite[] sheathRight;
    public Sprite[] sheathLeft;

    [Header("Heurt armé (calque arme)")]
    public Sprite[] hitRight;
    public Sprite[] hitLeft;

    [Header("Parade (calque arme) — armes mêlée uniquement")]
    public Sprite[] parryRight;
    public Sprite[] parryLeft;

    [Header("Course (calque arme) — 4 orientations, armes mêlée")]
    public Sprite[] runBack;   // course vers le HAUT
    public Sprite[] runFront;  // course vers le BAS
    public Sprite[] runRight;  // course vers la DROITE
    public Sprite[] runLeft;   // course vers la GAUCHE
}
