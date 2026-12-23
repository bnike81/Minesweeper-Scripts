using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Chantier ⑥ — 6l : amorce du mode AVENTURE.
///
/// A placer sur l UNIQUE objet de la scene « Aventure » (sinon vide). Au Play,
/// il charge en additif, DANS L ORDRE, les scenes dont l aventure a besoin, puis
/// lance la partie.
///
/// ─── ORDRE (critique) ───
///   Core → Hero → UI → Underground → Indoor, puis SceneLoader.StartGame() (MainGrid).
///
///   Hero AVANT UI : HeartBarUI (scene UI) lit les PV max via Equipment (scene
///   Hero) des son Start. UI avant Hero => barre de coeurs mal construite. C est
///   la meme contrainte que celle documentee dans ArenaBootstrap. L ancien
///   Bootstrapper de Core chargeait UI avant Hero : ce bootstrap corrige cela.
///
///   MainGrid en DERNIER, via StartGame() qui la rend active et appelle
///   StartNewRun() (generation du monde + passage en Playing).
///
/// Deux portes, une seule logique : ouvrir cette scene directement en test lance
/// l aventure ; le bouton « Aventure » du menu bascule simplement vers cette scene
/// (LoadScene Single), donc ce meme bootstrap s execute. Le menu ne duplique rien.
///
/// Core n est recharge que si ses managers n existent pas encore
/// (GameManager.Instance null) : apres un LoadScene Single depuis le menu, Core
/// persiste (DontDestroyOnLoad), on ne le recharge pas.
/// </summary>
[DefaultExecutionOrder(-1000)]
public class AventureBootstrap : MonoBehaviour
{
    /// <summary>
    /// Pose par le menu AVANT de basculer vers la scene Aventure : true => on
    /// recharge la derniere sauvegarde apres avoir lance la partie. Statique car
    /// il doit survivre au changement de scene. Remis a false une fois consomme.
    /// </summary>
    public static bool ChargerDemande;

    /// <summary>
    /// Nom de la scene Aventure, capte a l Awake. Permet au « Continuer » depuis un game
    /// over de relancer EXACTEMENT comme le menu (LoadScene Single de cette scene) sans
    /// coder le nom en dur ni le cabler dans l Inspector. Statique : survit au LoadScene.
    /// </summary>
    public static string SceneName { get; private set; }

    private void Awake()
    {
        // gameObject.scene.name = la scene qui porte ce bootstrap = la scene Aventure.
        SceneName = gameObject.scene.name;
    }

    [SerializeField] private bool _verbose = true;

    private IEnumerator Start()
    {
        if (_verbose) Debug.Log("<color=#88CCFF>[AventureBootstrap]</color> Chargement du mode aventure…");

        // Core : on le recharge des que sa SCENE n est pas chargee — PAS selon
        // GameManager.Instance. Pourquoi : un LoadScene(Single) depuis le menu
        // decharge la scene Core (donc sa CAMERA et son EventSystem), alors que
        // GameManager/SceneLoader survivent en DontDestroyOnLoad. Se fier au
        // manager laisserait l aventure sans camera. En rechargeant la scene, la
        // camera et l EventSystem reviennent ; les doublons de managers se
        // detruisent seuls dans leur Awake (garde Instance != this). Charger()
        // saute deja la scene si elle est presente (ouverture directe en test).
        yield return Charger(SceneLoader.SCENE_CORE);

        // Ordre critique : Hero avant UI.
        yield return Charger(SceneLoader.SCENE_HERO);
        yield return Charger(SceneLoader.SCENE_UI);
        yield return Charger(SceneLoader.SCENE_UNDERGROUND);
        yield return Charger(SceneLoader.SCENE_INDOOR);

        // Laisser les Awake/Start des managers s executer avant de lancer.
        yield return null;

        // MainGrid + generation du monde + Playing.
        if (SceneLoader.Instance != null)
            SceneLoader.Instance.StartGame();
        else
            Debug.LogWarning("<color=#FF8800>[AventureBootstrap]</color> SceneLoader.Instance null — " +
                             "la scene Core est-elle bien chargee ?");

        // « Charger » : on vient de generer un monde neuf, on y applique maintenant
        // l etat sauvegarde (meme principe que F9 sur une partie en cours). La
        // reconstruction complete du monde depuis la seule sauvegarde reste le
        // chantier ⑧ — ici le monde est d abord genere, puis l etat ecrase dessus.
        if (ChargerDemande)
        {
            ChargerDemande = false;
            if (SaveSystem.HasSave(0))
            {
                yield return null;                       // laisser StartGame s installer
                bool ok = SaveSystem.Load(0);
                if (_verbose) Debug.Log($"<color=#88CCFF>[AventureBootstrap]</color> " +
                                        $"Chargement sauvegarde -> {(ok ? "OK" : "ECHEC")}");
            }
            else
            {
                Debug.LogWarning("<color=#FF8800>[AventureBootstrap]</color> « Charger » demande " +
                                 "mais aucune sauvegarde — on reste sur la nouvelle partie.");
            }
        }

        if (_verbose) Debug.Log("<color=#88CCFF>[AventureBootstrap]</color> Mode aventure pret.");
    }

    private IEnumerator Charger(string scene)
    {
        if (SceneManager.GetSceneByName(scene).isLoaded)
        {
            if (_verbose) Debug.Log($"<color=#88CCFF>[AventureBootstrap]</color> Deja la : {scene}");
            yield break;
        }
        var op = SceneManager.LoadSceneAsync(scene, LoadSceneMode.Additive);
        while (op != null && !op.isDone) yield return null;
        if (_verbose) Debug.Log($"<color=#88CCFF>[AventureBootstrap]</color> Chargee : {scene}");
    }
}
