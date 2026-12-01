using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// BiomeDatabase — registre central de tous les biomes.
/// ScriptableObject à créer dans Assets/MinesweeperRPG/
/// et à assigner dans l'Inspector de GridManager.
///
/// Usage :
///   BiomeDatabase.Instance.Get(BiomeType.Forest)
///   _biomeDatabase.GetCellPrefab(BiomeType.Mountain)
///
/// ─── ACCÈS CENTRAL (chantier ②, phase 2a) ───
///
/// Instance suit la convention déjà en place dans le projet pour EnemyDatabase
/// et ProjectileDatabase : un ScriptableObject s enregistre lui-même dans
/// OnEnable, donc il est disponible dès que l asset est chargé (c est-à-dire dès
/// que quelque chose le référence, par exemple le champ _biomeDatabase de
/// GridManager dans la scène Core).
///
/// POURQUOI : avant, CombatArena allait chercher la base de biomes à travers la
/// grille de SURFACE (GridManager.BiomeDatabaseAsset). L arène dépendait donc de
/// la grille d aventure pour afficher ses propres visuels. Ça ne se voyait pas,
/// parce que GridManager vit dans la scène Core et est donc toujours présent —
/// mais le jour où il déménage dans MainGrid, l arène perd ses visuels sans
/// qu aucune erreur ne le signale. Avec Instance, l arène ne demande plus rien
/// à l aventure.
/// </summary>
[CreateAssetMenu(fileName = "BiomeDatabase", menuName = "MinesweeperRPG/BiomeDatabase")]
public class BiomeDatabase : ScriptableObject
{
    /// <summary>
    /// Accès central à la base de biomes, sans passer par une grille.
    /// Renseigné automatiquement au chargement de l asset (OnEnable).
    /// </summary>
    public static BiomeDatabase Instance { get; private set; }

    [Header("=== Biomes enregistrés ===")]
    public List<BiomeData> biomes = new();

    private void OnEnable() => Instance = this;

    // =========================================================================
    // API
    // =========================================================================

    public BiomeData Get(BiomeType type)
    {
        foreach (var b in biomes)
            if (b != null && b.biomeType == type)
                return b;
        Debug.LogWarning("[BiomeDatabase] Biome non trouvé : " + type);
        return null;
    }

    public GameObject GetCellPrefab(BiomeType type)
    {
        return Get(type)?.cellPrefab;
    }

    public EnemySpawnTable GetEnemyTable(BiomeType type)
    {
        return Get(type)?.enemySpawnTable;
    }

    public Sprite GetGroundHidden(BiomeType type)
    {
        return Get(type)?.groundHidden;
    }

    public Sprite GetGroundRevealed(BiomeType type)
    {
        return Get(type)?.groundRevealed;
    }

    /// <summary>
    /// Retourne tous les prefabs de cases enregistrés.
    /// Utilisé par CellViewPool.Prewarm() au démarrage.
    /// </summary>
    public IEnumerable<GameObject> GetAllCellPrefabs()
    {
        foreach (var b in biomes)
            if (b?.cellPrefab != null) yield return b.cellPrefab;
    }
}
