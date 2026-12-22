using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using TMPro;

/// <summary>
/// Chantier ⑥ — 6k4 : l ecran de game over.
///
/// Pose par-dessus la carte du monde des morts (6k3), sur son PROPRE canvas plein
/// ecran : il ne defile pas avec la carte, il reste fixe pendant qu on scrolle les
/// skulls dessous. Il porte pour l instant :
///   • un titre « GAME OVER » ;
///   • un bouton « Continuer » ;
///   • un EMPLACEMENT vide (SlotContenu), reserve au PNJ et a la partie jouable
///     que l on ajoutera plus tard — un futur code n a qu a y parenter son contenu.
///
/// « Continuer » recharge la derniere sauvegarde et rend la main : le chargement
/// retire deja le rideau, restaure le HUD et le plateau, ressuscite le heros
/// (6k2/6k3) ; on repasse ensuite en Playing, car Load ne touche pas l etat du jeu
/// et le laisserait gele a timeScale 0. Sans sauvegarde, « Continuer » demarre une
/// nouvelle partie.
///
/// Auto-heberge : aucun objet a placer. Si tu poses quand meme le composant sur un
/// GameObject, c est LUI qui sert, et ses reglages d inspecteur s appliquent.
/// Apparait quand le rideau a fini de monter (signal RideauEnPlace) ; s il n y a
/// pas de rideau, des la fin de la partie.
/// </summary>
public class GameOverScreen : MonoBehaviour
{
    public static GameOverScreen Instance { get; private set; }

    [Header("═══ Contenu ═══")]
    [SerializeField] private int _slot = 0;
    [SerializeField] private string _titre = "GAME OVER";
    [SerializeField] private string _labelContinuer = "Continuer";

    [Header("═══ Style ═══")]
    [SerializeField] private Color _couleurTitre = new Color(0.90f, 0.12f, 0.20f, 1f);
    [SerializeField] private Color _couleurBouton = new Color(0.12f, 0.12f, 0.16f, 0.95f);
    [SerializeField] private Color _couleurLabel = new Color(0.95f, 0.95f, 0.95f, 1f);
    [SerializeField] private float _tailleTitre = 96f;
    [SerializeField] private float _tailleLabel = 40f;

    [Header("═══ Apparition ═══")]
    [SerializeField, Range(0.1f, 3f)] private float _fadeDuree = 0.6f;
    [Tooltip("Au-dessus de tout. Le rideau est a 100 ; cet ecran, bien plus haut.")]
    [SerializeField] private int _ordreCanvas = 200;

    private CanvasGroup _groupe;
    private RectTransform _slotContenu;
    private Coroutine _fade;
    private bool _construite;

    // Continuer sequence : en attente de la remontee en surface avant de charger.
    private bool _attenteSurfacePourCharger;

    public bool Visible { get; private set; }

    /// <summary>L emplacement reserve au contenu futur (PNJ, partie jouable). Vide pour l instant.</summary>
    public RectTransform SlotContenu => _slotContenu;

    // =========================================================================
    // Hebergement
    // =========================================================================

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureHost()
    {
        if (Instance != null) return;
        var go = new GameObject("GameOverScreen");
        go.AddComponent<GameOverScreen>();

        // 6m-2 BUILD FIX : hote runtime persistant (voir DeathSequence). Sans cela
        // il est detruit au changement de scene dans le .exe, et l ecran de game
        // over (bouton Continuer) n existe plus quand la mort survient. Son canvas
        // est enfant de cet hote, donc il suit. Comme GameManager.
        DontDestroyOnLoad(go);
    }

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    private void OnEnable()
    {
        GameOverCurtain.RideauEnPlace += OnRideauEnPlace;
        EventBus.Subscribe<OnRunEnded>(OnRunEnded);
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
    }

    private void OnDisable()
    {
        GameOverCurtain.RideauEnPlace -= OnRideauEnPlace;
        EventBus.Unsubscribe<OnRunEnded>(OnRunEnded);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);

        // Ne pas laisser trainer l abonnement de la sequence Continuer.
        if (_attenteSurfacePourCharger)
        {
            _attenteSurfacePourCharger = false;
            EventBus.Unsubscribe<OnZoneTransitionComplete>(OnSurfacePreteCharger);
        }
    }

    // =========================================================================
    // Declencheurs
    // =========================================================================

    // Le rideau a fini de monter : on apparait par-dessus.
    private void OnRideauEnPlace() => Afficher();

    // Fin de partie SANS rideau dans la scene : on apparait tout de suite, sinon
    // on attend RideauEnPlace (ne pas apparaitre par-dessus le monde encore visible).
    private void OnRunEnded(OnRunEnded e)
    {
        if (GameOverCurtain.Instance == null) Afficher();
    }

    // Nouvelle partie : l ecran disparait.
    private void OnRunStarted(OnRunStarted e) => Cacher(immediat: true);

    // =========================================================================
    // Afficher / cacher
    // =========================================================================

    public void Afficher()
    {
        if (!_construite) ConstruireUI();
        Visible = true;
        if (_groupe != null)
        {
            _groupe.interactable = true;
            _groupe.blocksRaycasts = true;
            LancerFade(_groupe.alpha, 1f);
        }
        Debug.Log("<color=#FF3366>[GameOver]</color> Ecran affiche.");
    }

    public void Cacher(bool immediat = false)
    {
        Visible = false;
        if (_groupe == null) return;
        _groupe.interactable = false;
        _groupe.blocksRaycasts = false;
        if (immediat) { if (_fade != null) { StopCoroutine(_fade); _fade = null; } _groupe.alpha = 0f; }
        else LancerFade(_groupe.alpha, 0f);
    }

    // =========================================================================
    // Continuer
    // =========================================================================

    public void Continuer()
    {
        // L ecran s en va tout de suite ; le monde revient dessous.
        Cacher(immediat: true);

        // Aucune sauvegarde (jamais repose a un feu de camp, et pas d autosave) :
        // on repart a neuf.
        if (!SaveSystem.HasSave(_slot))
        {
            Debug.Log("<color=#AAFFFF>[GameOver]</color> Continuer -> pas de sauvegarde, nouvelle partie.");
            GameManager.Instance?.StartNewRun();
            return;
        }

        // ─── UNIFICATION : on charge TOUJOURS depuis la surface ──────────────────
        // Si le heros est mort dans une sous-zone (grotte / interieur), on rejoue d
        // abord la VRAIE remontee en surface, puis on charge seulement une fois la
        // surface active. Sinon GridManager (rang 10) redessine la surface et
        // reconstruit le brouillard PENDANT que la grotte est encore la couche active
        // (fog non integre, grille bloquee), et la grotte / ses ennemis ne sont jamais
        // demontes par la vraie transition -> ils restent presents apres le Continuer.
        // Charger depuis la surface rend aussi le cas feu-de-camp plus simple : une
        // seule transition (surface -> interieur) au lieu du cas grotte -> interieur.
        var layer = ActiveGrid.Layer;
        if (layer == GridLayer.Underground)
        {
            _attenteSurfacePourCharger = true;
            EventBus.Subscribe<OnZoneTransitionComplete>(OnSurfacePreteCharger);
            Debug.Log("<color=#AAFFFF>[GameOver]</color> Continuer -> mort en grotte : remontee surface puis chargement.");
            CaveManager.Instance?.ExitToSurface();
            return;
        }
        if (layer == GridLayer.Indoor)
        {
            _attenteSurfacePourCharger = true;
            EventBus.Subscribe<OnZoneTransitionComplete>(OnSurfacePreteCharger);
            Debug.Log("<color=#AAFFFF>[GameOver]</color> Continuer -> mort en interieur : sortie surface puis chargement.");
            IndoorManager.Instance?.ExitBuilding();
            return;
        }

        // Deja en surface : chargement direct.
        ChargerEtReprendre();
    }

    // 2e temps : la surface est prete (fin de la remontee) -> on charge maintenant,
    // dans le bon contexte. On n agit que sur MainGrid et on se desabonne aussitot.
    private void OnSurfacePreteCharger(OnZoneTransitionComplete e)
    {
        if (e.Zone != SceneLoader.ZoneScene.MainGrid) return;
        if (!_attenteSurfacePourCharger)
        {
            EventBus.Unsubscribe<OnZoneTransitionComplete>(OnSurfacePreteCharger);
            return;
        }
        _attenteSurfacePourCharger = false;
        EventBus.Unsubscribe<OnZoneTransitionComplete>(OnSurfacePreteCharger);

        Debug.Log("<color=#AAFFFF>[GameOver]</color> Continuer -> surface prete, chargement.");
        ChargerEtReprendre();
    }

    private void ChargerEtReprendre()
    {
        // Type de save du slot : autosave initiale (avant le 1er clic) vs save repos
        // (feu de camp). firstClickDone est le discriminant fiable (lu sans restaurer).
        bool saveRepos = SaveSystem.PeekFirstClickDone(_slot);

        if (!saveRepos)
        {
            // ─── AUTOSAVE INITIALE -> NOUVELLE PARTIE en gardant les skulls ──────────
            // On ne restaure PAS la grille : la plupart des generateurs de monde
            // (grottes, fermes, campements, marchands, variantes de sol...) ne se
            // reinitialisent qu a OnRunStarted. Reconstruire l ancienne grille sans les
            // vider laisse leurs reservations/objets de la partie morte entrer en
            // conflit (cases vides, cotes/plateaux/grottes superposes). On repart donc
            // d une generation FRAICHE et propre (OnRunStarted reinitialise les 15
            // generateurs), niveau 1, point de depart — on ne conserve QUE le registre
            // des morts (skulls / limbe), qui vit en memoire et n est pas sauvegarde.
            var morts = DeathRegistry.Snapshot();   // AVANT OnRunStarted (qui le vide)
            GameManager.Instance?.StartNewRun();     // OnRunStarted : reset propre + passage en Playing
            DeathRegistry.Restore(morts);            // skulls conserves (cumul roguelite)
            Debug.Log("<color=#AAFFFF>[GameOver]</color> Continuer -> autosave initiale : nouvelle partie, skulls conserves.");
            return;
        }

        // ─── SAVE REPOS -> restauration EXACTE (monde + progression) ────────────────
        if (SaveSystem.Load(_slot))
        {
            // Load ne touche pas l etat : sans ca, le jeu resterait gele (timeScale 0).
            GameManager.Instance?.ChangeState(GameState.Playing);
            Debug.Log("<color=#AAFFFF>[GameOver]</color> Continuer -> save repos rechargee, jeu repris.");
            return;
        }

        Debug.Log("<color=#AAFFFF>[GameOver]</color> Continuer -> echec du chargement, nouvelle partie.");
        GameManager.Instance?.StartNewRun();
    }

    // =========================================================================
    // Fade
    // =========================================================================

    private void LancerFade(float de, float vers)
    {
        if (_fade != null) StopCoroutine(_fade);
        _fade = StartCoroutine(Fade(de, vers));
    }

    private IEnumerator Fade(float de, float vers)
    {
        float t = 0f;
        while (t < _fadeDuree)
        {
            t += Time.unscaledDeltaTime;                 // le jeu est gele au game over
            float k = _fadeDuree <= 0f ? 1f : Mathf.Clamp01(t / _fadeDuree);
            if (_groupe != null) _groupe.alpha = Mathf.Lerp(de, vers, k);
            yield return null;
        }
        if (_groupe != null) _groupe.alpha = vers;
        _fade = null;
    }

    // =========================================================================
    // Construction de l interface (au premier affichage)
    // =========================================================================

    private void ConstruireUI()
    {
        // Canvas plein ecran, bien au-dessus du rideau.
        var canvasGO = new GameObject("GameOverCanvas");
        canvasGO.transform.SetParent(transform, false);
        var canvas = canvasGO.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = _ordreCanvas;
        canvasGO.AddComponent<CanvasScaler>();
        canvasGO.AddComponent<GraphicRaycaster>();
        _groupe = canvasGO.AddComponent<CanvasGroup>();
        _groupe.alpha = 0f;

        // Titre, en haut.
        var titreGO = new GameObject("Titre");
        titreGO.transform.SetParent(canvasGO.transform, false);
        var titre = titreGO.AddComponent<TextMeshProUGUI>();
        titre.text = _titre;
        titre.color = _couleurTitre;
        titre.fontSize = _tailleTitre;
        titre.alignment = TextAlignmentOptions.Center;
        var rtT = titre.rectTransform;
        rtT.anchorMin = new Vector2(0.5f, 1f);
        rtT.anchorMax = new Vector2(0.5f, 1f);
        rtT.pivot = new Vector2(0.5f, 1f);
        rtT.anchoredPosition = new Vector2(0f, -140f);
        rtT.sizeDelta = new Vector2(1200f, 220f);

        // Emplacement reserve au contenu futur (PNJ, partie jouable) : vide.
        var slotGO = new GameObject("SlotContenu");
        slotGO.transform.SetParent(canvasGO.transform, false);
        _slotContenu = slotGO.AddComponent<RectTransform>();
        _slotContenu.anchorMin = new Vector2(0.5f, 0.5f);
        _slotContenu.anchorMax = new Vector2(0.5f, 0.5f);
        _slotContenu.pivot = new Vector2(0.5f, 0.5f);
        _slotContenu.anchoredPosition = Vector2.zero;
        _slotContenu.sizeDelta = new Vector2(900f, 400f);

        // Bouton « Continuer », en bas.
        var btnGO = new GameObject("BoutonContinuer");
        btnGO.transform.SetParent(canvasGO.transform, false);
        var img = btnGO.AddComponent<Image>();
        img.color = _couleurBouton;
        var bouton = btnGO.AddComponent<Button>();
        bouton.onClick.AddListener(Continuer);
        var rtB = btnGO.GetComponent<RectTransform>();
        rtB.anchorMin = new Vector2(0.5f, 0f);
        rtB.anchorMax = new Vector2(0.5f, 0f);
        rtB.pivot = new Vector2(0.5f, 0f);
        rtB.anchoredPosition = new Vector2(0f, 120f);
        rtB.sizeDelta = new Vector2(360f, 96f);

        var labelGO = new GameObject("Label");
        labelGO.transform.SetParent(btnGO.transform, false);
        var label = labelGO.AddComponent<TextMeshProUGUI>();
        label.text = _labelContinuer;
        label.color = _couleurLabel;
        label.fontSize = _tailleLabel;
        label.alignment = TextAlignmentOptions.Center;
        var rtL = label.rectTransform;
        rtL.anchorMin = Vector2.zero;
        rtL.anchorMax = Vector2.one;
        rtL.offsetMin = Vector2.zero;
        rtL.offsetMax = Vector2.zero;

        _construite = true;
    }
}
