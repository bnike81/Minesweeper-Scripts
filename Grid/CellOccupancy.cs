using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// CellOccupancy — registre de l occupation des cases, PAR CALQUE DE GRILLE.
///
/// Deux registres distincts :
///   - BLOQUANT    : un décor posé sur la case (arbre, rocher, cabane…), enregistré
///                   par WorldObject. Une case bloquante ne reçoit pas de butin.
///   - OBJET AU SOL: un objet ramassable déjà présent, enregistré par GroundItem.
///                   Évite d empiler deux butins sur la même case.
///
/// POURQUOI CE FICHIER (chantier ②, sous-étape 2d)
///
/// Ces deux registres vivaient en statiques privés dans LootSystem :
///
///     private static readonly HashSet&lt;(int, int)&gt; _occupiedCells   = new();
///     private static readonly HashSet&lt;(int, int)&gt; _groundItemCells = new();
///
/// Deux problèmes.
///
/// 1. Ils étaient indexés (x, y) SANS CALQUE. Un arbre en (5,3) sur la surface
///    marquait donc (5,3) occupé partout : en grotte et en arène, le butin
///    refusait de tomber sur cette case sans que rien ne s y trouve. C est
///    exactement la famille de bug que le chantier ② élimine — et le projet avait
///    déjà le bon patron juste à côté, BattlefieldEffectRegistry, qui indexe ses
///    effets déposables par (GridLayer, x, y). Ce fichier suit ce patron.
///
/// 2. Un système de BUTIN n a pas à être le propriétaire du registre d occupation
///    du monde. Le pathfinding, les spawners de secteurs et les PNJ ont la même
///    question à poser ; aucun n a de raison de passer par LootSystem.
///
/// IMPORTANT POUR LES APPELANTS : retenez le calque au moment de l enregistrement
/// et repassez-le au désenregistrement. Un WorldObject détruit alors que le héros
/// est descendu en grotte ne doit pas effacer une entrée de la couche grotte —
/// c est pourquoi RegisterBlocking / UnregisterBlocking prennent un GridLayer
/// explicite, et pourquoi WorldObject et GroundItem mémorisent le leur.
///
/// Le registre est STATIQUE (rien à poser en scène) ; un hôte MonoBehaviour est
/// créé automatiquement au premier enregistrement, pour recevoir les événements
/// de nettoyage (régénération de grille, nouvelle partie).
/// </summary>
public class CellOccupancy : MonoBehaviour
{
    private static readonly HashSet<(GridLayer, int, int)> _blocking
        = new HashSet<(GridLayer, int, int)>();

    private static readonly HashSet<(GridLayer, int, int)> _groundItems
        = new HashSet<(GridLayer, int, int)>();

    private static CellOccupancy _host;

    // =========================================================================
    // Hôte (nettoyage sur régénération)
    // =========================================================================

    private static void EnsureHost()
    {
        if (_host != null) return;
        var go = new GameObject("CellOccupancy");
        _host = go.AddComponent<CellOccupancy>();
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnGridGenerated>(OnGridGeneratedEvt);
        EventBus.Subscribe<OnRunStarted>(OnRunStartedEvt);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnGridGenerated>(OnGridGeneratedEvt);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStartedEvt);
    }

    private void OnGridGeneratedEvt(OnGridGenerated e) => ClearAll();
    private void OnRunStartedEvt(OnRunStarted e) => ClearAll();

    // =========================================================================
    // Décors bloquants (WorldObject)
    // =========================================================================

    public static void RegisterBlocking(GridLayer layer, int x, int y)
    {
        EnsureHost();
        _blocking.Add((layer, x, y));
    }

    public static void UnregisterBlocking(GridLayer layer, int x, int y)
        => _blocking.Remove((layer, x, y));

    /// <summary>Un décor bloquant occupe-t-il cette case, sur ce calque ?</summary>
    public static bool IsOccupied(GridLayer layer, int x, int y)
        => _blocking.Contains((layer, x, y));

    /// <summary>Idem, sur le calque ACTIF.</summary>
    public static bool IsOccupied(int x, int y)
        => _blocking.Contains((ActiveGrid.Layer, x, y));

    // =========================================================================
    // Objets au sol (GroundItem)
    // =========================================================================

    public static void RegisterGroundItem(GridLayer layer, int x, int y)
    {
        EnsureHost();
        _groundItems.Add((layer, x, y));
    }

    public static void UnregisterGroundItem(GridLayer layer, int x, int y)
        => _groundItems.Remove((layer, x, y));

    /// <summary>Un objet ramassable est-il déjà au sol sur cette case du calque ?</summary>
    public static bool HasGroundItem(GridLayer layer, int x, int y)
        => _groundItems.Contains((layer, x, y));

    /// <summary>Idem, sur le calque ACTIF.</summary>
    public static bool HasGroundItem(int x, int y)
        => _groundItems.Contains((ActiveGrid.Layer, x, y));

    // =========================================================================
    // Entretien
    // =========================================================================

    /// <summary>Vide les deux registres (régénération de grille, nouvelle partie).</summary>
    public static void ClearAll()
    {
        _blocking.Clear();
        _groundItems.Clear();
    }

    public static int BlockingCount => _blocking.Count;
    public static int GroundItemCount => _groundItems.Count;
}
