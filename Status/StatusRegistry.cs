using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// StatusRegistry — l HORLOGE des statuts, et la seule du jeu.
///
/// Tient la liste des StatusHolder vivants et leur fait décompter un tour, au
/// même moment que les effets déposables (fumigène, piège) et que les rondes
/// d ennemis. Suit le patron de BattlefieldEffectRegistry, qui fonctionne déjà :
/// statique, hôte MonoBehaviour auto-créé, aucun objet à poser en scène.
///
/// ═══ CE QU EST UN TOUR, ET CE QUI N EN EST PAS UN ═══
///
/// Un tour = **une action du héros TERMINÉE**, en combat comme en mode libre.
/// L horloge est donc OnHeroActionComplete, et elle seule.
///
/// Consomment un tour :
///   - un déplacement                     (HeroController, fin de MoveAlongSegments)
///   - une révélation, vide ou ennemi     (HeroController, fin d ApproachAndReveal)
///   - une attaque de mêlée               (HeroCombat)
///   - un tir à l arc ou au javelot       (HeroCombat : « le tir consomme le tour »)
///
/// Ne consomment PAS de tour — ce sont des préparatifs :
///   - dégainer ou changer d arme         (HeroCombat : « Action gratuite »)
///   - changer de catégorie (touches E/F)
///   - poser ou lancer un objet déposable (un seul par tour, mais gratuit)
///
/// ═══ POURQUOI PAS OnHeroActionPerformed ═══
///
/// Les deux événements ne veulent pas dire la même chose, et ce n était écrit
/// nulle part :
///
///   OnHeroActionPerformed -> l action est ENGAGÉE, publié au clic.
///   OnHeroActionComplete  -> l action est TERMINÉE, le tour est consommé.
///
/// BattlefieldEffectRegistry écoutait LES DEUX et décomptait sur chacun. Or un
/// déplacement publie Performed au clic puis Complete à l arrivée, et un tir fait
/// de même : le fumigène perdait donc **2 tours par action**, et une fumée réglée
/// à 3 tours ne durait qu une action et demie. Corrigé en même temps que cette
/// sous-étape, pour que les deux systèmes partagent vraiment la même horloge.
///
/// Complete est bien le signal qui fait autorité : c est déjà lui que TurnManager
/// utilise pour clore le tour du héros. Si une action ne le publiait pas, le
/// combat resterait bloqué — ce qui n arrive pas.
/// </summary>
public class StatusRegistry : MonoBehaviour
{
    private static readonly List<StatusHolder> _holders = new List<StatusHolder>();
    private static StatusRegistry _host;

    // =========================================================================
    // Hôte auto-créé
    // =========================================================================

    private static void EnsureHost()
    {
        if (_host != null) return;
        var go = new GameObject("StatusRegistry");
        _host = go.AddComponent<StatusRegistry>();
    }

    public static void Register(StatusHolder h)
    {
        if (h == null) return;
        EnsureHost();
        if (!_holders.Contains(h)) _holders.Add(h);
    }

    public static void Unregister(StatusHolder h)
    {
        if (h != null) _holders.Remove(h);
    }

    private void OnEnable()
    {
        // L horloge, et elle seule : l action TERMINÉE (voir l en-tête).
        EventBus.Subscribe<OnHeroActionComplete>(OnHeroActionDone);
        EventBus.Subscribe<OnGridGenerated>(OnGridGeneratedEvt);
        EventBus.Subscribe<OnRunStarted>(OnRunStartedEvt);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnHeroActionComplete>(OnHeroActionDone);
        EventBus.Unsubscribe<OnGridGenerated>(OnGridGeneratedEvt);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStartedEvt);
    }

    private void OnHeroActionDone(OnHeroActionComplete e) => TickAll();
    private void OnGridGeneratedEvt(OnGridGenerated e) => ClearAll();
    private void OnRunStartedEvt(OnRunStarted e) => ClearAll();

    // =========================================================================
    // API
    // =========================================================================

    /// <summary>Fait décompter un tour à tous les porteurs vivants.</summary>
    public static void TickAll()
    {
        // Copie défensive : un Tick peut tuer un ennemi (dégâts périodiques), donc
        // retirer un porteur de la liste pendant qu on la parcourt.
        var snapshot = _holders.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            var h = snapshot[i];
            if (h != null) h.Tick();
        }
    }

    /// <summary>Vide tous les statuts de tout le monde (nouvelle partie, régénération).</summary>
    public static void ClearAll()
    {
        var snapshot = _holders.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            var h = snapshot[i];
            if (h != null) h.RemoveAll();
        }
    }

    public static int HolderCount => _holders.Count;
}
