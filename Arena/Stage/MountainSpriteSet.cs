using UnityEngine;

/// <summary>
/// MountainSpriteSet — asset contenant le jeu de sprites de montagne (étape 8).
///
/// Comme CoastSpriteSet / CaveSpriteSet : un ScriptableObject assignable partout
/// (CombatArena pour le runtime, atelier Montagnes pour l aperçu). Il enveloppe le
/// MountainSprites de l aventure (mêmes pièces : angles, bordures, faces, virages,
/// tops) pour pouvoir le piquer via un ObjectField.
/// </summary>
[CreateAssetMenu(menuName = "MinesweeperRPG/Mountain Sprite Set", fileName = "MountainSpriteSet")]
public class MountainSpriteSet : ScriptableObject
{
    public MountainSprites sprites = new MountainSprites();

    public Sprite Get(PieceType t) => sprites != null ? sprites.Get(t) : null;
}