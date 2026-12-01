using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// BattlefieldEffectRegistry - Registre des effets deposables (pieges, fumigenes) par case
/// ET par calque de grille (Surface / Underground / Arena). Unifie aventure + arene.
///
///   - Deploy  : instancie un prefab DeployableEffect sur une case et l'enregistre.
///   - GetAt   : effet present sur une case du calque actif (null sinon).
///   - NotifyEnemyEntered : appele par EnemyInstance quand un ennemi change de case.
///   - Nettoyage automatique a la regeneration de grille (OnGridGenerated / OnRunStarted).
///
/// Le registre est STATIQUE (aucun GameObject a poser en scene) ; un hote MonoBehaviour est
/// cree automatiquement au premier depot pour recevoir les evenements de nettoyage.
/// </summary>
public class BattlefieldEffectRegistry : MonoBehaviour
{
    private static readonly Dictionary<(GridLayer, int, int), DeployableEffect> _map
        = new Dictionary<(GridLayer, int, int), DeployableEffect>();

    private static BattlefieldEffectRegistry _host;

    // --- Hote (nettoyage sur regeneration) ----------------------------------
    private static void EnsureHost()
    {
        if (_host != null) return;
        var go = new GameObject("BattlefieldEffectRegistry");
        _host = go.AddComponent<BattlefieldEffectRegistry>();
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnGridGenerated>(OnGridGeneratedEvt);
        EventBus.Subscribe<OnRunStarted>(OnRunStartedEvt);

        // ─── UNE SEULE horloge : l action TERMINÉE (chantier ③, sous-étape 3a) ──
        //
        // Un tour = une action du héros terminée (déplacement, révélation, attaque,
        // tir), en combat COMME en mode libre. Dégainer une arme ou poser un objet
        // déposable sont des préparatifs gratuits : ils ne publient aucun de ces
        // événements, donc ils ne décomptent rien — c était déjà le cas.
        //
        // BUG CORRIGÉ ICI : on écoutait AUSSI OnHeroActionPerformed, et on
        // décomptait sur les deux. Or les deux événements ne veulent pas dire la
        // même chose :
        //
        //     OnHeroActionPerformed -> l action est ENGAGÉE, publié au clic
        //     OnHeroActionComplete  -> l action est TERMINÉE, le tour est consommé
        //
        // Un déplacement publie Performed au clic PUIS Complete à l arrivée ; un
        // tir fait de même. Le fumigène perdait donc 2 tours par action, et une
        // fumée réglée à 3 tours ne durait qu une action et demie.
        //
        // StatusRegistry utilise exactement la même horloge, pour que les durées de
        // statuts et celles des effets déposables soient comparables.
        EventBus.Subscribe<OnHeroActionComplete>(OnHeroActed);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnGridGenerated>(OnGridGeneratedEvt);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStartedEvt);
        EventBus.Unsubscribe<OnHeroActionComplete>(OnHeroActed);
    }

    private void OnGridGeneratedEvt(OnGridGenerated e) => ClearAll();
    private void OnRunStartedEvt(OnRunStarted e) => ClearAll();
    private void OnHeroActed(OnHeroActionComplete e) => TickAll();

    // --- API publique -------------------------------------------------------

    /// <summary>Instancie un effet deposable sur une case du calque actif et l'enregistre.
    /// Retourne l'instance, ou null si prefab absent / case deja occupee par un effet.</summary>
    public static DeployableEffect Deploy(DeployableEffect prefab, Vector2Int cell, Vector3 world)
    {
        if (prefab == null) return null;
        EnsureHost();

        GridLayer layer = ActiveGrid.Layer;
        var key = (layer, cell.x, cell.y);
        if (_map.ContainsKey(key)) return null; // une seule chose posee par case

        var inst = Object.Instantiate(prefab);
        inst.transform.position = world;
        _map[key] = inst;
        inst.InitDeployed(cell, layer);
        return inst;
    }

    /// <summary>Effet present sur une case du calque actif (null sinon).</summary>
    public static DeployableEffect GetAt(Vector2Int cell)
    {
        _map.TryGetValue((ActiveGrid.Layer, cell.x, cell.y), out var eff);
        return eff;
    }

    /// <summary>Y a-t-il deja un effet sur cette case du calque actif ?</summary>
    public static bool HasAt(Vector2Int cell)
        => _map.ContainsKey((ActiveGrid.Layer, cell.x, cell.y));

    /// <summary>Appele par EnemyInstance.SetGridPosition : notifie l'effet (piege) d'une entree.
    /// Rapide : ne touche rien si aucun effet enregistre.</summary>
    public static void NotifyEnemyEntered(EnemyInstance enemy, int x, int y)
    {
        if (_map.Count == 0 || enemy == null) return;
        if (_map.TryGetValue((ActiveGrid.Layer, x, y), out var eff) && eff != null)
            eff.OnEnemyEntered(enemy);
    }

    /// <summary>Desenregistre un effet (appele par DeployableEffect.Remove).</summary>
    public static void Unregister(DeployableEffect eff)
    {
        if (eff == null) return;
        var key = (eff.Layer, eff.Cell.x, eff.Cell.y);
        if (_map.TryGetValue(key, out var cur) && cur == eff)
            _map.Remove(key);
    }

    /// <summary>Avance d'un tour tous les effets (durees - fumigene). Cable en 5.2 (TurnManager).</summary>
    public static void TickAll()
    {
        if (_map.Count == 0) return;
        var list = new List<DeployableEffect>(_map.Values);
        foreach (var e in list) if (e != null) e.OnTurnTick();
    }

    /// <summary>Detruit et vide tous les effets (regeneration de grille / nouvelle run).</summary>
    public static void ClearAll()
    {
        foreach (var e in _map.Values)
            if (e != null && e.gameObject != null) Destroy(e.gameObject);
        _map.Clear();
    }
}
