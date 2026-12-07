using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using TMPro;

/// <summary>
/// Chantier ⑥ — 6l : l ecran-titre.
///
/// A placer dans la scene « MainMenu ». Toi tu poses le FOND et le TITRE dans
/// cette scene ; ce composant ne batit que les BOUTONS, par-dessus, sur son
/// propre canvas. Tu regles leur emplacement dans l inspecteur (ancrage,
/// position de la colonne, espacement, taille) pour les placer la ou ton dessin
/// laisse de la place.
///
/// Les boutons ne font que BASCULER de scene (LoadScene Single) vers la porte
/// d entree du mode ; c est le bootstrap de cette scene qui charge le reste.
/// Le menu ne connait donc rien du detail des scenes de chaque mode.
///
///   Aventure → sous-panneau : Nouvelle partie / Charger / Retour
///   Arene    → bascule vers la scene Arena
///
/// « Charger » est grise s il n y a pas de sauvegarde (un seul slot, le 0).
/// </summary>
public class MainMenuController : MonoBehaviour
{
    [Header("═══ Scenes cibles ═══")]
    [Tooltip("Nom exact de la scene d entree de l aventure (Build Settings).")]
    [SerializeField] private string _sceneAventure = "Aventure";
    [Tooltip("Nom exact de la scene d entree de l arene (ex-TestArena).")]
    [SerializeField] private string _sceneArene = "Arena";

    [Header("═══ Placement de la colonne de boutons ═══")]
    [Tooltip("Ancrage dans l ecran (0,0 = bas gauche ; 0.5,0.5 = centre ; 1,1 = haut droit).")]
    [SerializeField] private Vector2 _ancrage = new Vector2(0.5f, 0.4f);
    [Tooltip("Decalage en pixels depuis l ancrage.")]
    [SerializeField] private Vector2 _decalage = Vector2.zero;
    [SerializeField] private Vector2 _tailleBouton = new Vector2(360f, 90f);
    [SerializeField] private float _espacement = 24f;
    [SerializeField] private int _ordreCanvas = 50;

    [Header("═══ Style ═══")]
    [SerializeField] private Color _couleurBouton = new Color(0.10f, 0.10f, 0.14f, 0.92f);
    [SerializeField] private Color _couleurBoutonGrise = new Color(0.10f, 0.10f, 0.14f, 0.45f);
    [SerializeField] private Color _couleurLabel = new Color(0.96f, 0.96f, 0.96f, 1f);
    [SerializeField] private float _tailleLabel = 34f;

    [Header("═══ Libelles ═══")]
    [SerializeField] private string _labelAventure = "Aventure";
    [SerializeField] private string _labelArene = "Arene";
    [SerializeField] private string _labelNouvelle = "Nouvelle partie";
    [SerializeField] private string _labelCharger = "Charger";
    [SerializeField] private string _labelRetour = "Retour";

    private GameObject _panneauRacine;   // niveau 1 : Aventure / Arene
    private GameObject _panneauAventure; // niveau 2 : Nouvelle / Charger / Retour
    private Transform _canvasRoot;

    private void Start()
    {
        StartCoroutine(Demarrer());
    }

    private IEnumerator Demarrer()
    {
        // Le menu a besoin de la scene Core : elle porte la CAMERA utilisee par
        // tout le jeu et l EventSystem sans lequel les boutons ne sont pas
        // cliquables. On la charge si elle n est pas deja la (ouverture de
        // MainMenu seule en test), puis on laisse ses Awake s executer.
        if (!SceneManager.GetSceneByName(SceneLoader.SCENE_CORE).isLoaded)
        {
            var op = SceneManager.LoadSceneAsync(SceneLoader.SCENE_CORE, LoadSceneMode.Additive);
            while (op != null && !op.isDone) yield return null;
            yield return null;
        }

        if (GameManager.Instance != null) GameManager.Instance.ChangeState(GameState.MainMenu);
        ConstruireUI();
        MontrerRacine();
    }

    // =========================================================================
    // Actions — publiques pour etre testables et cablables
    // =========================================================================

    /// <summary>Nouvelle partie : bascule vers l aventure, sans charger de sauvegarde.</summary>
    public void JouerNouvelle()
    {
        AventureBootstrap.ChargerDemande = false;
        Basculer(_sceneAventure);
    }

    /// <summary>Charger : bascule vers l aventure en demandant la reprise de la sauvegarde.</summary>
    public void JouerCharger()
    {
        if (!SaveSystem.HasSave(0)) return;     // rien a charger : no-op (bouton grise de toute facon)
        AventureBootstrap.ChargerDemande = true;
        Basculer(_sceneAventure);
    }

    /// <summary>Arene : bascule vers la scene du colysee.</summary>
    public void JouerArene() => Basculer(_sceneArene);

    private void Basculer(string scene)
    {
        if (string.IsNullOrEmpty(scene))
        {
            Debug.LogWarning("<color=#FF8800>[MainMenu]</color> Nom de scene vide.");
            return;
        }
        Debug.Log($"<color=#FF3366>[MainMenu]</color> Bascule vers « {scene} ».");
        SceneManager.LoadScene(scene, LoadSceneMode.Single);
    }

    // =========================================================================
    // Navigation des panneaux
    // =========================================================================

    private void MontrerRacine()
    {
        if (_panneauRacine != null) _panneauRacine.SetActive(true);
        if (_panneauAventure != null) _panneauAventure.SetActive(false);
    }

    private void MontrerAventure()
    {
        if (_panneauRacine != null) _panneauRacine.SetActive(false);
        if (_panneauAventure != null) _panneauAventure.SetActive(true);
    }

    // =========================================================================
    // Construction des boutons
    // =========================================================================

    private void ConstruireUI()
    {
        var canvasGO = new GameObject("MenuBoutonsCanvas");
        canvasGO.transform.SetParent(transform, false);
        var canvas = canvasGO.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = _ordreCanvas;
        canvasGO.AddComponent<CanvasScaler>();
        canvasGO.AddComponent<GraphicRaycaster>();
        _canvasRoot = canvasGO.transform;

        // Niveau 1 : Aventure / Arene
        _panneauRacine = Colonne("PanneauRacine");
        var bAventure = Bouton(_panneauRacine.transform, _labelAventure, 0);
        bAventure.onClick.AddListener(MontrerAventure);
        var bArene = Bouton(_panneauRacine.transform, _labelArene, 1);
        bArene.onClick.AddListener(JouerArene);

        // Niveau 2 : Nouvelle / Charger / Retour
        _panneauAventure = Colonne("PanneauAventure");
        var bNouvelle = Bouton(_panneauAventure.transform, _labelNouvelle, 0);
        bNouvelle.onClick.AddListener(JouerNouvelle);
        var bCharger = Bouton(_panneauAventure.transform, _labelCharger, 1);
        bool aSave = SaveSystem.HasSave(0);
        bCharger.interactable = aSave;
        var imgCharger = bCharger.GetComponent<Image>();
        if (imgCharger != null) imgCharger.color = aSave ? _couleurBouton : _couleurBoutonGrise;
        if (aSave) bCharger.onClick.AddListener(JouerCharger);
        var bRetour = Bouton(_panneauAventure.transform, _labelRetour, 2);
        bRetour.onClick.AddListener(MontrerRacine);
    }

    private GameObject Colonne(string nom)
    {
        var go = new GameObject(nom);
        go.transform.SetParent(_canvasRoot, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = _ancrage;
        rt.anchorMax = _ancrage;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = _decalage;
        rt.sizeDelta = Vector2.zero;
        return go;
    }

    private Button Bouton(Transform parent, string texte, int index)
    {
        var go = new GameObject("Bouton_" + texte);
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = _couleurBouton;
        var bouton = go.AddComponent<Button>();

        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = _tailleBouton;
        // Empilement vertical, centre sur l ancrage, de haut en bas.
        float pas = _tailleBouton.y + _espacement;
        rt.anchoredPosition = new Vector2(0f, -index * pas);

        var labelGO = new GameObject("Label");
        labelGO.transform.SetParent(go.transform, false);
        var label = labelGO.AddComponent<TextMeshProUGUI>();
        label.text = texte;
        label.color = _couleurLabel;
        label.fontSize = _tailleLabel;
        label.alignment = TextAlignmentOptions.Center;
        var rtL = label.rectTransform;
        rtL.anchorMin = Vector2.zero;
        rtL.anchorMax = Vector2.one;
        rtL.offsetMin = Vector2.zero;
        rtL.offsetMax = Vector2.zero;

        return bouton;
    }
}
