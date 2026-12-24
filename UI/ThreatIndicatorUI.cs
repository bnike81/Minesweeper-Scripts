using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// ThreatIndicatorUI — jauge de menace de combat, ancrée en BAS AU CENTRE.
///
/// Lit le CombatThreatLevel exposé par le TurnManager (via l'event OnThreatLevelChanged)
/// et anime la LARGEUR + la COULEUR de la barre. Ordre STRICT des largeurs
/// (la barre grandit quand le danger baisse, rétrécit quand il monte) :
///
///   Sûr        → blanc, LE PLUS LARGE + trait FIN (hauteur réduite)  : safe / combat terminé
///   Tour joueur→ bleu, large
///   Repéré     → orange, moyen (plus étroit que bleu)
///   Tour ennemi→ rouge, LE PLUS ÉTROIT
///
/// Largeur : Sûr > Tour joueur > Repéré > Tour ennemi.
/// Pur affichage : aucune logique de combat ici.
///
/// Mise en place Unity :
///   - Canvas (Screen Space - Overlay) → enfant "ThreatBar" (Image).
///   - RectTransform de l'Image : ancre bas-centre (anchorMin=anchorMax=(0.5,0),
///     pivot=(0.5,0)), posé un peu au-dessus du bord bas.
///   - Glisser l'Image dans _barImage (son RectTransform est récupéré auto).
/// </summary>
public class ThreatIndicatorUI : MonoBehaviour
{
    [Header("Référence")]
    [Tooltip("L'Image de la barre (ancrée bas-centre). Son RectTransform sert pour la largeur/hauteur.")]
    [SerializeField] private Image _barImage;

    [Header("Largeurs cibles par mode (px) — Sûr > Joueur > Repéré > Ennemi")]
    [SerializeField] private float _widthSur = 440f;        // blanc : LE PLUS LARGE
    [SerializeField] private float _widthTourJoueur = 340f; // bleu : large
    [SerializeField] private float _widthRepere = 240f;     // orange : moyen
    [SerializeField] private float _widthTourEnnemi = 140f; // rouge : LE PLUS ÉTROIT

    [Header("Épaisseurs cibles par mode (px)")]
    [Tooltip("Mode Sûr : trait fin conseillé.")]
    [SerializeField] private float _heightSur = 4f;
    [SerializeField] private float _heightTourJoueur = 12f;
    [SerializeField] private float _heightRepere = 12f;
    [SerializeField] private float _heightTourEnnemi = 12f;

    [Header("Couleurs par mode")]
    [SerializeField] private Color _colorSur = new Color(1f, 1f, 1f, 0.9f);
    [SerializeField] private Color _colorTourJoueur = new Color(0.25f, 0.55f, 1f, 0.95f);
    [SerializeField] private Color _colorRepere = new Color(1f, 0.6f, 0.1f, 0.95f);
    [SerializeField] private Color _colorTourEnnemi = new Color(0.9f, 0.2f, 0.2f, 0.95f);

    [Header("Animation")]
    [Tooltip("Vitesse d'interpolation largeur + hauteur + couleur.")]
    [SerializeField] private float _lerpSpeed = 8f;

    private RectTransform _rt;
    private float _targetWidth;
    private float _targetHeight;
    private Color _targetColor;

    private void Awake()
    {
        if (_barImage != null) _rt = _barImage.rectTransform;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnThreatLevelChanged>(OnThreatChanged);

        // État initial : lit le TurnManager s'il existe, sinon Sûr.
        var tm = TurnManager.Instance;
        ApplyTargets(tm != null ? tm.ThreatLevel : CombatThreatLevel.Sur, snap: true);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnThreatLevelChanged>(OnThreatChanged);
    }

    private void OnThreatChanged(OnThreatLevelChanged e)
    {
        ApplyTargets(e.Level, snap: false);
    }

    private void ApplyTargets(CombatThreatLevel lvl, bool snap)
    {
        switch (lvl)
        {
            case CombatThreatLevel.TourJoueur:
                _targetWidth = _widthTourJoueur; _targetHeight = _heightTourJoueur; _targetColor = _colorTourJoueur; break;
            case CombatThreatLevel.Repere:
                _targetWidth = _widthRepere; _targetHeight = _heightRepere; _targetColor = _colorRepere; break;
            case CombatThreatLevel.TourEnnemi:
                _targetWidth = _widthTourEnnemi; _targetHeight = _heightTourEnnemi; _targetColor = _colorTourEnnemi; break;
            default: // Sur
                _targetWidth = _widthSur; _targetHeight = _heightSur; _targetColor = _colorSur; break;
        }

        if (snap)
        {
            SetSize(_targetWidth, _targetHeight);
            if (_barImage != null) _barImage.color = _targetColor;
        }
    }

    private void Update()
    {
        if (_rt == null || _barImage == null) return;

        float t = 1f - Mathf.Exp(-_lerpSpeed * Time.unscaledDeltaTime); // lissage indépendant du framerate
        float w = Mathf.Lerp(_rt.sizeDelta.x, _targetWidth, t);
        float h = Mathf.Lerp(_rt.sizeDelta.y, _targetHeight, t);
        SetSize(w, h);
        _barImage.color = Color.Lerp(_barImage.color, _targetColor, t);
    }

    private void SetSize(float w, float h)
    {
        if (_rt == null) return;
        _rt.sizeDelta = new Vector2(w, h);
    }
}
