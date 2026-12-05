using UnityEngine;

/// <summary>
/// ArenaEnemyPlacer — Spawn direct d ennemis a des positions explicites.
///
/// Reproduit le pattern de CellView.SpawnEnemyInstance mais sans passer
/// par les cells views : on crée l ennemi, on l instancie, on initialise.
///
/// Les ennemis sont deja marqués IsEnemy sur la grille par CombatArena,
/// donc le TurnManager les detectera naturellement en combat.
/// </summary>
public class ArenaEnemyPlacer : MonoBehaviour
{
    /// <summary>
    /// Place un ennemi a la position grille demandée. Retourne l EnemyInstance.
    /// Ne modifie PAS la grille (IsEnemy doit être mis avant via ArenaGrid.MarkEnemyAt).
    /// </summary>
    /// <summary>
    /// Place un ennemi en arene. Chantier ④ 4e : EnemyRef et non CellContent, pour
    /// accepter un ennemi designe par identifiant texte. La conversion implicite
    /// depuis CellContent garde les appels existants valides.
    /// </summary>
    public EnemyInstance PlaceEnemy(EnemyRef enemyType, int gridX, int gridY, ArenaGrid grid)
    {
        // 4e : la resolution passe par EnemyStats (identifiant d abord), donc la
        // variable locale db, devenue inutilisee, a disparu.
        var data = EnemyStats.DataOf(enemyType);

        GameObject go;
        // Utiliser GridToWorld pour appliquer l offset de la grille
        Vector3 worldPos = grid.GridToWorld(gridX, gridY, -0.15f);

        if (data != null && data.prefab != null)
        {
            // Spawn le prefab configuré (sprites, animator, behavior)
            go = Instantiate(data.prefab, null);
            go.transform.position = worldPos;
        }
        else
        {
            // Fallback : création dynamique minimale
            go = new GameObject($"Enemy_{enemyType}");
            go.transform.position = worldPos;

            var sr = go.AddComponent<SpriteRenderer>();
            sr.sortingLayerName = "CellContent";
            sr.sortingOrder = 7;

            var col = go.AddComponent<BoxCollider2D>();
            col.size = Vector2.one * 0.9f;

            Debug.LogWarning($"<color=#FFAA00>[ArenaEnemyPlacer]</color> " +
                             $"Pas de prefab pour {enemyType} dans EnemyDatabase — fallback minimal");
        }

        var ei = go.GetComponent<EnemyInstance>();
        if (ei == null) ei = go.AddComponent<EnemyInstance>();

        ei.Initialize(enemyType, gridX, gridY);

        Debug.Log($"<color=#00AAFF>[ArenaEnemyPlacer]</color> " +
                  $"Placed {enemyType} at ({gridX},{gridY})");

        return ei;
    }
}
