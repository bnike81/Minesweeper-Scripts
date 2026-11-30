using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// MountainConfig — une montagne composée à la main (étape 8, atelier).
///
/// Comme ArenaConfig (ennemis) et StageConfig (terrain), c est un asset réutilisable.
/// Il contient une COMPOSITION de pièces de montagne de l aventure (PieceType) posées
/// sur une petite grille d atelier à taille libre. On le « tamponne » ensuite sur un
/// stage : l empreinte marque les cases en obstacle, et le runtime pose les vraies
/// pièces à l emplacement voulu.
///
/// Rien n est généré au hasard : la montagne est exactement celle que tu as composée.
/// </summary>
[CreateAssetMenu(menuName = "MinesweeperRPG/Mountain Config", fileName = "MountainConfig")]
public class MountainConfig : ScriptableObject
{
    public string displayName = "Montagne sans nom";

    [Header("Grille d atelier (libre, non bornée par le stage)")]
    [Min(1)] public int workshopWidth = 20;
    [Min(1)] public int workshopHeight = 20;

    /// <summary>Une pièce posée : son type + sa case (coin bas) sur la grille d atelier.</summary>
    [System.Serializable]
    public struct Piece
    {
        public PieceType type;
        public int x;
        public int y; // case du BAS de la pièce (les pièces hautes montent vers +y)
    }

    public List<Piece> pieces = new List<Piece>();

    /// <summary>
    /// Cases d atelier couvertes par les pièces = empreinte qui bloquera le stage.
    /// Une pièce de hauteur h en (x,y) couvre (x, y) à (x, y+h-1).
    /// </summary>
    public HashSet<(int, int)> Footprint()
    {
        var set = new HashSet<(int, int)>();
        if (pieces == null) return set;
        foreach (var p in pieces)
        {
            int h = Mathf.Max(1, MountainPieceData.GetHeight(p.type));
            for (int dy = 0; dy < h; dy++)
                set.Add((p.x, p.y + dy));
        }
        return set;
    }

    /// <summary>Nombre de pièces (pour l UI / validation).</summary>
    public int PieceCount => pieces != null ? pieces.Count : 0;
}