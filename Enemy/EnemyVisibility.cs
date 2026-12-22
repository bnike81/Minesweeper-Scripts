using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// EnemyVisibility (R4a) — visibilité de couche d'un ennemi. Extrait de EnemyInstance
/// (refactor pré-alpha). Composant dédié sur le MÊME GameObject que EnemyInstance,
/// auto-ajouté en Awake du cœur (comme EnemyHealthBar / EnemyHoverUI), et qui garde une
/// référence vers le cœur (source de vérité : couche, état mort/depeuplé, type).
///
/// Comportement STRICTEMENT identique à l'ancien bloc « Visible seulement sur sa propre
/// couche » de EnemyInstance (chantier ⑥ 6h1, correctif) — refactor pur, zéro changement.
///
/// ─── LE PROBLEME (rappel) ───
/// Un ennemi de SURFACE apparu dans une grotte restait visible/mobile/attaquable. Tous les
/// ennemis naissent A LA RACINE de la scène ; SceneLoader ne masque qu'en UNE passe au moment
/// de la transition (instantané) — un ennemi créé après y échappe pour toujours. Un ennemi
/// sait sur quelle couche il vit (6h1) ; il peut donc répondre lui-même de sa visibilité, à
/// tout moment. L'arène et le plateau ne correspondent à aucune ZoneScene : on n'y touche pas.
/// </summary>
public class EnemyVisibility : MonoBehaviour
{
    private EnemyInstance _enemy;

    /// <summary>Lie ce composant à son cœur. Appelé par EnemyInstance.Awake.</summary>
    public void Init(EnemyInstance enemy)
    {
        _enemy = enemy;
    }

    private static bool _zoneHookInstalled;

    /// <summary>
    /// Un SEUL abonnement, statique, pour tous les ennemis. Il ne peut pas vivre dans
    /// OnEnable/OnDisable : un ennemi qui se désactive lui-même s'y désabonnerait, et plus
    /// rien ne pourrait le faire revenir.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallZoneHook()
    {
        if (_zoneHookInstalled) return;
        _zoneHookInstalled = true;
        EventBus.Subscribe<OnZoneTransitionComplete>(_ =>
        {
            RefreshLayerVisibilityAll();

            // 6h3 correctif : un changement de zone fait aussi changer le monde sous un
            // curseur qui n a pas bouge. Sans ca, le rayon de perception d un ennemi survole
            // au moment du depart restait affiche dans la zone suivante — ou l ennemi n est
            // meme plus la. (ResetAllHoverVisuals reste porté par EnemyInstance.)
            EnemyInstance.ResetAllHoverVisuals();
        });
    }

    /// <summary>Couche de la zone actuellement AFFICHEE.</summary>
    private static GridLayer DisplayedLayer()
    {
        var sl = SceneLoader.Instance;
        if (sl == null) return GridLayer.Surface;

        switch (sl.CurrentZone)
        {
            case SceneLoader.ZoneScene.Underground: return GridLayer.Underground;
            case SceneLoader.ZoneScene.Indoor: return GridLayer.Indoor;
            default: return GridLayer.Surface;
        }
    }

    /// <summary>
    /// Remet chaque ennemi dans l'état que sa couche impose. Appelé à la fin de chaque
    /// transition de zone — donc APRES que SceneLoader a restauré ses objets masqués,
    /// puisqu'il publie l'événement en dernier. C'est volontaire : cette passe a le dernier mot.
    /// </summary>
    public static void RefreshLayerVisibilityAll()
    {
        var all = EnemyInstance.All;
        for (int i = 0; i < all.Count; i++)
        {
            var e = all[i];
            if (e == null) continue;
            e.Visibility?.ApplyLayerVisibility();
        }
    }

    private static readonly HashSet<string> _strayWarned = new HashSet<string>();

    public void ApplyLayerVisibility()
    {
        if (_enemy == null) return;
        if (_enemy.IsDespawned || _enemy.IsDead) return;

        var layer = _enemy.Layer;

        // Couches sans ZoneScene correspondante : on n'y touche pas.
        if (layer != GridLayer.Surface &&
            layer != GridLayer.Indoor &&
            layer != GridLayer.Underground) return;

        var shown = DisplayedLayer();
        bool show = layer == shown;

        if (gameObject == null || gameObject.activeSelf == show) return;

        if (!show)
        {
            // Un ennemi qu on masque ALORS QU IL VIENT DE NAITRE est l anomalie elle-meme :
            // on la nomme, une fois par couple couche/type, pour que le chemin fautif soit
            // identifiable s il se reproduit.
            string key = layer + ":" + _enemy.EnemyType;
            if (_strayWarned.Add(key))
                Debug.LogWarning(
                    $"[EnemyInstance] {_enemy.Enemy} est sur la couche {layer} alors que la zone " +
                    $"affichee est {shown} — masque. S il vient d apparaitre en pleine " +
                    $"visite d une autre zone, c est qu une vue de {layer} s est " +
                    $"rafraichie au mauvais moment. (Message unique pour ce type.)");
        }

        gameObject.SetActive(show);
    }
}
