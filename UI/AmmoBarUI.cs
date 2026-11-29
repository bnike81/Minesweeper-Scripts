using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Collections;

/// <summary>
/// AmmoBarUI — Barre de munitions CONTEXTUELLE (sous la stamina).
///
/// Affiche l'icône de l'arme à distance équipée (flèche pour l'arc, javelot pour le javelot)
/// + le nombre de munitions COURANTES (current seul). Chaque arme a son propre stock, qui
/// bascule en switchant la sélection. Cachée en épée.
///
/// Piloté par EventBus : OnAmmoChanged (HeroCombat) et OnAmmoEmpty (tir à 0).
///
/// SETUP (voir aussi l'explication fournie) :
///   - Mets ce composant sur un objet UI TOUJOURS ACTIF (ne pas le désactiver).
///   - Root = un ENFANT (conteneur icône+chiffre) à montrer/cacher. Si Root est laissé vide
///     ou pointe sur CE GameObject, on ne désactive pas l'objet (sinon le composant cesserait
///     de recevoir les events) : on masque alors seulement l'icône et le chiffre.
///   - Icon Image = l'Image de l'icône ; Count Text = le TMP_Text du chiffre.
/// </summary>
public class AmmoBarUI : MonoBehaviour
{
    [Header("Références UI")]
    [Tooltip("Conteneur (ENFANT recommandé) affiché/masqué selon l'arme. Vide = ce GameObject (masquage visuel seulement).")]
    [SerializeField] private GameObject _root;
    [Tooltip("Image de l'icône de munition (flèche / javelot).")]
    [SerializeField] private Image _iconImage;
    [Tooltip("Texte TMP du nombre de munitions courantes.")]
    [SerializeField] private TMP_Text _countText;

    [Header("Feedback « plus de munitions »")]
    [SerializeField, Range(0f, 15f)] private float _emptyShake = 6f;
    [SerializeField, Range(0.05f, 0.6f)] private float _emptyDuration = 0.25f;

    public enum AmmoChannel { Weapon, Deployable }

    [Header("Canal")]
    [Tooltip("Arme = munitions épée/arc/javelot. Objet = objets déposables (piège/fumigène). " +
             "Duplique cette barre : une en Arme, une en Objet, côte à côte.")]
    [SerializeField] private AmmoChannel _channel = AmmoChannel.Weapon;

    private bool _selfIsRoot;
    private bool _hideCount;
    private RectTransform _shakeRect;
    private Coroutine _shakeCo;

    private void Awake()
    {
        _selfIsRoot = (_root == null || _root == gameObject);
        var shakeGo = _selfIsRoot ? gameObject : _root;
        _shakeRect = shakeGo.GetComponent<RectTransform>();
        SetVisible(false); // caché au départ (épée), sans désactiver le composant
    }

    private void OnEnable()
    {
        if (_channel == AmmoChannel.Weapon)
        {
            EventBus.Subscribe<OnAmmoChanged>(OnWeaponAmmo);
            EventBus.Subscribe<OnAmmoEmpty>(OnWeaponEmpty);
        }
        else
        {
            EventBus.Subscribe<OnDeployableAmmoChanged>(OnDeployAmmo);
            EventBus.Subscribe<OnDeployableAmmoEmpty>(OnDeployEmpty);
        }
    }

    private void OnDisable()
    {
        if (_channel == AmmoChannel.Weapon)
        {
            EventBus.Unsubscribe<OnAmmoChanged>(OnWeaponAmmo);
            EventBus.Unsubscribe<OnAmmoEmpty>(OnWeaponEmpty);
        }
        else
        {
            EventBus.Unsubscribe<OnDeployableAmmoChanged>(OnDeployAmmo);
            EventBus.Unsubscribe<OnDeployableAmmoEmpty>(OnDeployEmpty);
        }
    }

    private void OnWeaponAmmo(OnAmmoChanged e) => Apply(e.Visible, e.Count, e.Icon, e.Infinite, e.HideCount);
    private void OnWeaponEmpty(OnAmmoEmpty e) => Shake();
    private void OnDeployAmmo(OnDeployableAmmoChanged e) => Apply(e.Visible, e.Count, e.Icon, e.Infinite, e.HideCount);
    private void OnDeployEmpty(OnDeployableAmmoEmpty e) => Shake();

    private void Apply(bool visible, int count, Sprite icon, bool infinite, bool hideCount)
    {
        _hideCount = hideCount;
        if (visible)
        {
            if (_iconImage != null) _iconImage.sprite = icon;
            if (_countText != null) _countText.text = infinite ? "\u221E" : count.ToString();
        }
        SetVisible(visible);
    }

    /// <summary>Montre/masque la barre sans jamais désactiver notre propre GameObject.</summary>
    private void SetVisible(bool visible)
    {
        if (_selfIsRoot)
        {
            // On ne désactive PAS ce GameObject (sinon plus d'events) : on masque les visuels.
            if (_iconImage != null) _iconImage.enabled = visible && _iconImage.sprite != null;
            if (_countText != null) _countText.enabled = visible && !_hideCount;
        }
        else
        {
            _root.SetActive(visible);
            // Épée (HideCount) : logo seul, on masque le chiffre même si le conteneur est actif.
            if (_countText != null) _countText.enabled = visible && !_hideCount;
        }
    }

    private void Shake()
    {
        if (_shakeRect == null) return;
        if (_shakeCo != null) StopCoroutine(_shakeCo);
        _shakeCo = StartCoroutine(ShakeRoutine());
    }

    private IEnumerator ShakeRoutine()
    {
        Vector3 origin = _shakeRect.anchoredPosition3D;
        float t = 0f;
        while (t < _emptyDuration)
        {
            t += Time.unscaledDeltaTime;
            float damp = 1f - (t / _emptyDuration);
            _shakeRect.anchoredPosition3D = origin + new Vector3(
                (Random.value * 2f - 1f) * _emptyShake * damp,
                (Random.value * 2f - 1f) * _emptyShake * damp,
                0f);
            yield return null;
        }
        _shakeRect.anchoredPosition3D = origin;
        _shakeCo = null;
    }
}