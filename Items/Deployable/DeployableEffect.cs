using UnityEngine;

/// <summary>
/// DeployableEffect - Base generique des objets deposables sur le champ de bataille
/// (piege a loup, fumigene, ...). Un effet occupe UNE case de la grille active et reste
/// enregistre dans le BattlefieldEffectRegistry jusqu'a sa suppression.
///
/// Sous-classes : WolfTrapEffect (piege), SmokeEffect (fumigene, sous-etape 5.2).
///
/// Cycle de vie :
///   - Deploy  : BattlefieldEffectRegistry.Deploy(...) instancie le prefab, le place sur la
///               case et appelle InitDeployed() -> OnDeployed().
///   - Entree  : quand un ennemi arrive sur la case (EnemyInstance.SetGridPosition ->
///               Registry.NotifyEnemyEntered), OnEnemyEntered(e) est appele.
///   - Tick    : OnTurnTick() (effets a duree : fumigene) - cable en 5.2.
///   - Remove  : Remove() se desenregistre puis detruit le GameObject.
/// </summary>
public class DeployableEffect : MonoBehaviour
{
    /// <summary>Case occupee par l'effet (coordonnees grille).</summary>
    public Vector2Int Cell { get; private set; }

    /// <summary>Calque de grille ou l'effet a ete pose (Surface / Underground / Arena).</summary>
    public GridLayer Layer { get; private set; }

    /// <summary>Appele par le registre juste apres l'instanciation/placement.</summary>
    public void InitDeployed(Vector2Int cell, GridLayer layer)
    {
        Cell = cell;
        Layer = layer;
        OnDeployed();
    }

    /// <summary>Hook sous-classe : configuration visuelle initiale (piege arme, etc.).</summary>
    protected virtual void OnDeployed() { }

    /// <summary>Hook sous-classe : un ennemi (au sol) vient d'arriver sur la case.</summary>
    public virtual void OnEnemyEntered(EnemyInstance enemy) { }

    /// <summary>Hook sous-classe : avance d'un tour (effets a duree - fumigene). 5.2.</summary>
    public virtual void OnTurnTick() { }

    /// <summary>Retire l'effet du registre et detruit le GameObject.</summary>
    public void Remove()
    {
        BattlefieldEffectRegistry.Unregister(this);
        if (this != null && gameObject != null) Destroy(gameObject);
    }
}