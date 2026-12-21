using System.Collections;
using UnityEngine;

/// <summary>
/// AutoSave — sauvegardes AUTOMATIQUES déclenchées par le système (pas par le
/// joueur), distinctes des sauvegardes EN JEU (feu de camp / lit).
///
/// ─── POURQUOI UNE RUBRIQUE À PART ───
///
/// Une sauvegarde en jeu suppose un héros disponible (apparu, pas en déplacement…) :
/// c'est le garde SaveGuard.CanSaveNow qui l'exige. Une sauvegarde AUTOMATIQUE, elle,
/// peut survenir à des moments où le héros n'est pas « disponible » au sens du jeu —
/// typiquement AVANT le premier clic, quand le héros n'est pas encore entré en jeu.
/// On passe donc par SaveSystem.Save(..., systemSnapshot:true), qui saute le bloc
/// « héros disponible » tout en gardant les vérifs essentielles (partie en cours,
/// pas de transition, pas de combat). Ce point central pourra resservir pour
/// d'autres autosaves (changement de niveau, de zone, etc.).
///
/// ─── PREMIER USAGE : LA SAVE INITIALE DE DÉBUT D'AVENTURE ───
///
/// Au démarrage d'une aventure, la grille se génère (async). Dès qu'elle est prête
/// (OnGridGenerated), on écrit une sauvegarde — avant le premier clic, donc avant
/// placement des dangers : c'est exactement l'état « grille générée, prêt pour le
/// premier clic ». Il existe ainsi TOUJOURS une sauvegarde (slot 0), que les repos
/// écraseront ensuite, et que « Continuer » au game over recharge.
///
/// Tant que cette save initiale n'est pas faite, <see cref="Ready"/> est faux : le
/// premier clic est refusé (GridManager.RevealCell consulte WorldReady). Le monde se
/// déploie puis se sauvegarde avant que le joueur puisse agir — point d'accroche
/// d'un futur écran de chargement.
///
/// Hôte créé à l'exécution et rendu PERSISTANT (DontDestroyOnLoad), comme les autres
/// hôtes runtime du projet — sinon il serait détruit au changement de scène en build.
/// </summary>
public class AutoSave : MonoBehaviour
{
    public static AutoSave Instance { get; private set; }

    /// <summary>
    /// Le monde est-il prêt à jouer ? Faux pendant la génération + la save initiale
    /// d'une nouvelle run ; vrai le reste du temps. Consulté par GridManager pour
    /// autoriser (ou non) le premier clic.
    /// </summary>
    public bool Ready { get; private set; } = true;

    private bool _saving;

    // Marge d'images après que la grille et le brouillard sont prêts : plage et côte
    // peignent leurs cases 1 à 2 images APRÈS (coroutines lancées sur le même
    // OnGridGenerated). On attend un peu plus pour capturer un terrain COMPLET.
    private const int SettleMarginFrames = 6;

    /// <summary>
    /// Raccourci sûr : prêt si aucun AutoSave n'existe (on ne bloque jamais par
    /// défaut), sinon l'état de l'instance.
    /// </summary>
    public static bool WorldReady => Instance == null || Instance.Ready;

    /// <summary>
    /// Rien ne porte l'autosave en scène : l'hôte est créé à l'exécution, comme
    /// DeathSequence / ZoneStateSaver, pour être à l'écoute avant les événements.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureHost()
    {
        if (Instance != null) return;
        var go = new GameObject("AutoSave");
        go.AddComponent<AutoSave>();
        // Persistant : sinon détruit au premier changement de scène dans un build.
        DontDestroyOnLoad(go);
    }

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
        EventBus.Subscribe<OnGridGenerated>(OnGridGenerated);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
        EventBus.Unsubscribe<OnGridGenerated>(OnGridGenerated);
    }

    // Nouvelle aventure : le monde se régénère → plus prêt tant que la save initiale
    // n'est pas écrite.
    private void OnRunStarted(OnRunStarted e)
    {
        Ready = false;
        _saving = false;
        StopAllCoroutines();
    }

    // Fin de génération de grille → on attend que le MONDE soit stabilisé, puis save
    // initiale → monde prêt (premier clic ouvert). Le garde évite tout déclenchement
    // sur un OnGridGenerated qui ne serait pas celui d'un démarrage (les extensions de
    // grille passent par un autre événement, mais on reste défensif).
    private void OnGridGenerated(OnGridGenerated e)
    {
        if (Ready || _saving) return;
        _saving = true;
        StartCoroutine(SaveWhenWorldSettled());
    }

    // La grille est générée, MAIS les générateurs de terrain (plage, côte) peignent
    // leurs cases dans des coroutines différées, APRÈS OnGridGenerated. Sauvegarder
    // tout de suite capturerait un terrain incomplet (plage/côte manquantes au
    // rechargement). On attend donc que la grille et le brouillard aient fini de se
    // construire — les conditions que la côte attend elle-même — puis une marge
    // d'images pour laisser plage/côte poser leurs dernières cases.
    private IEnumerator SaveWhenWorldSettled()
    {
        yield return null; // laisser démarrer les coroutines de terrain

        while (MainGrid.Instance != null && MainGrid.Instance.IsSpawning)
            yield return null;
        while (FogOfWar.Instance != null && FogOfWar.Instance.IsBuilding)
            yield return null;

        for (int i = 0; i < SettleMarginFrames; i++)
            yield return null;

        SaveInitial();

        // Prêt même si la save a échoué : on ne laisse jamais le joueur bloqué. En
        // cas d'échec, « Continuer » retombera simplement sur le garde-fou nouvelle
        // partie (il n'y aura pas de slot 0 à recharger).
        Ready = true;
        _saving = false;
    }

    /// <summary>
    /// Écrit la sauvegarde automatique (slot 0 par défaut) en mode système — sans le
    /// garde « héros disponible ». Public et paramétrable pour de futurs autosaves.
    /// </summary>
    public bool SaveInitial(int slot = 0)
    {
        bool ok = SaveSystem.Save(slot, systemSnapshot: true);
        Debug.Log(ok
            ? "<color=#AAFFAA>[AutoSave]</color> Save auto de début d'aventure écrite (slot "
              + slot + ")."
            : "<color=#FFAA00>[AutoSave]</color> Save auto REFUSÉE — voir SaveGuard.CanSaveNow.");
        return ok;
    }
}
