using UnityEngine;
using UnityEngine.UI;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeartBarUI - Barre de vie en coeurs style RPG.
/// 1 coeur = 1 PV. Anime au gain et a la perte.
/// Placer dans le Canvas en haut a gauche.
/// </summary>
public class HeartBarUI : MonoBehaviour
{
    public static HeartBarUI Instance { get; private set; }

    [Header("=== Sprites ===")]
    [SerializeField] private Sprite _heartFull;
    [Tooltip("Sprite demi-cœur : affiché quand il reste exactement un demi sur ce cœur")]
    [SerializeField] private Sprite _heartHalf;
    [SerializeField] private Sprite _heartEmpty;

    [Header("=== Prefab Coeur ===")]
    [Tooltip("Prefab d'un coeur : Image UI 16x16")]
    [SerializeField] private GameObject _heartPrefab;

    [Header("=== Layout ===")]
    [Tooltip("Espacement entre les coeurs")]
    [SerializeField, Range(0f, 8f)] private float _spacing = 2f;
    [Tooltip("Taille d'un coeur en pixels UI")]
    [SerializeField] private Vector2 _heartSize = new Vector2(16f, 16f);

    [Header("=== Animation Gain de coeur ===")]
    [Tooltip("Scale max au moment du gain")]
    [SerializeField, Range(1.1f, 2f)] private float _gainScaleMax = 1.5f;
    [Tooltip("Duree de l'animation de gain")]
    [SerializeField, Range(0.1f, 0.5f)] private float _gainDuration = 0.25f;

    [Header("=== Animation Perte de coeur ===")]
    [Tooltip("Intensite du shake a la perte")]
    [SerializeField, Range(2f, 15f)] private float _lossShakeIntensity = 6f;
    [Tooltip("Duree du shake a la perte")]
    [SerializeField, Range(0.1f, 0.5f)] private float _lossDuration = 0.3f;

    // -------------------------------------------------------------------------

    private List<Image> _hearts = new List<Image>();
    private int _displayedHalves = 0;   // demi-cœurs actuellement affichés (vérité = PlayerStats)
    private int _displayedMax = 0;      // nombre de cœurs (images instanciées)
    private RectTransform _barRect;

    // -------------------------------------------------------------------------
    // Lifecycle
    // -------------------------------------------------------------------------

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        _barRect = GetComponent<RectTransform>();
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnHUDRefreshRequest>(OnHUDRefresh);
        EventBus.Subscribe<OnPlayerDamaged>(OnDamaged);
        EventBus.Subscribe<OnPlayerHealed>(OnHealed);
        EventBus.Subscribe<OnLevelUp>(OnLevelUp);
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
        EventBus.Subscribe<OnPlayerDied>(OnHeroDied);        // 6k1
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnHUDRefreshRequest>(OnHUDRefresh);
        EventBus.Unsubscribe<OnPlayerDamaged>(OnDamaged);
        EventBus.Unsubscribe<OnPlayerDied>(OnHeroDied);      // 6k1
        EventBus.Unsubscribe<OnPlayerHealed>(OnHealed);
        EventBus.Unsubscribe<OnLevelUp>(OnLevelUp);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
    }

    private void Start()
    {
        // Force le refresh au demarrage meme si OnRunStarted est deja passe
        StartCoroutine(InitNextFrame());
    }

    private void OnRunStarted(OnRunStarted evt)
    {
        StartCoroutine(InitNextFrame());
    }

    private IEnumerator InitNextFrame()
    {
        yield return null;
        yield return null; // deux frames pour etre sur
        RefreshFromStats(false);
    }

    // -------------------------------------------------------------------------
    // Handlers
    // -------------------------------------------------------------------------

    private void OnHUDRefresh(OnHUDRefreshRequest evt) => RefreshFromStats(false);

    private void OnDamaged(OnPlayerDamaged evt)
    {
        var ps = PlayerStats.Instance;
        if (ps == null) return;

        // Source unique de verite : PlayerStats (en demi-cœurs)
        _displayedHalves = ps.CurrentHalves;

        UpdateHearts();

        // ─── 6k1 : PAS DE TREMBLEMENT SUR LE COUP FATAL ───
        //
        // Le tremblement dit « tu as pris un coup, fais attention ». Sur le coup qui
        // tue, il n y a plus d avertissement a donner, et il entrerait en
        // concurrence avec la chute du heros — deux mouvements pour un seul moment.
        // C est l animation de mort qui porte l instant, desormais.
        if (ps.CurrentHalves <= 0) return;

        // Un event de degats = un coup recu (meme bloque) → on secoue la barre pour le feedback.
        // (LossAnimation secoue toute la barre ; le parametre n influe pas sur le shake.)
        StartLoss();
    }

    // -------------------------------------------------------------------------
    // Tremblement : poignee et annulation (chantier ⑥ 6k1)
    // -------------------------------------------------------------------------
    //
    // La condition ci-dessus suffit... si PlayerStats a bien applique les degats
    // avant nous. C est le cas — ce fichier lit deja ps.CurrentHalves pour compter
    // ses coeurs, donc il en depend depuis toujours — mais l ordre des abonnes d un
    // EventBus n est garanti par rien.
    //
    // D ou la ceinture : on retient la coroutine et la position de repos, et la mort
    // annule le tremblement meme s il avait commence. Deux chemins pour un seul
    // resultat, parce que celui-ci se verrait.

    private Coroutine _lossCo;
    private Vector3 _barHome;
    private bool _barHomeSet;

    private void StartLoss()
    {
        if (_barRect == null) return;

        if (!_barHomeSet) { _barHome = _barRect.anchoredPosition3D; _barHomeSet = true; }
        if (_lossCo != null) StopCoroutine(_lossCo);

        _lossCo = StartCoroutine(LossAnimation(1));
    }

    private void OnHeroDied(OnPlayerDied evt)
    {
        if (_lossCo != null) { StopCoroutine(_lossCo); _lossCo = null; }

        // Arreter une coroutine la laisse ou elle en etait : la barre resterait
        // decalee. On la repose.
        if (_barRect != null && _barHomeSet) _barRect.anchoredPosition3D = _barHome;
    }

    private void OnHealed(OnPlayerHealed evt)
    {
        var ps = PlayerStats.Instance;
        if (ps == null) return;

        int oldHalves = _displayedHalves;
        _displayedHalves = ps.CurrentHalves;
        UpdateHearts();

        // Pulse sur les cœurs regagnes (approx : nombre de cœurs entiers gagnes, au moins 1).
        int gainedHalves = _displayedHalves - oldHalves;
        if (gainedHalves > 0)
            StartCoroutine(GainAnimation(Mathf.Max(1, gainedHalves / 2)));
    }

    private void OnLevelUp(OnLevelUp evt)
    {
        RefreshFromStats(false);
    }

    // -------------------------------------------------------------------------
    // Refresh
    // -------------------------------------------------------------------------

    private void RefreshFromStats(bool animate)
    {
        var ps = PlayerStats.Instance;
        if (ps == null) return;

        int newMax = ps.MaxHP;            // nombre de cœurs (le max est toujours entier)
        int newHalves = ps.CurrentHalves; // demi-cœurs actuels

        bool needRebuild = newMax != _displayedMax;
        _displayedMax = newMax;
        _displayedHalves = newHalves;  // Synchronise toujours

        if (needRebuild) RebuildHearts();
        else UpdateHearts();
    }

    // -------------------------------------------------------------------------
    // Construction des coeurs
    // -------------------------------------------------------------------------

    private void RebuildHearts()
    {
        // Supprimer anciens coeurs
        foreach (var h in _hearts)
            if (h != null) Destroy(h.gameObject);
        _hearts.Clear();

        if (_heartPrefab == null || _heartFull == null) return;

        for (int i = 0; i < _displayedMax; i++)
        {
            var go = Instantiate(_heartPrefab, transform);
            go.name = "Heart_" + i;
            var img = go.GetComponent<Image>();
            var rect = go.GetComponent<RectTransform>();

            if (rect != null)
            {
                rect.sizeDelta = _heartSize;
                rect.anchoredPosition = new Vector2(
                    i * (_heartSize.x + _spacing), 0f);
            }

            if (img != null)
            {
                img.sprite = _heartFull;
                img.preserveAspect = true;
            }

            _hearts.Add(img);
        }
    }

    private void UpdateHearts()
    {
        // Pour le cœur n°i (de gauche), demi-cœurs qui lui restent = clamp(halves - 2i, 0..2).
        //   2 → plein · 1 → demi (sprite demi-cœur) · 0 → vide.
        // Reproduit la règle demandée : perdre un demi vide le demi courant puis entame le
        // cœur suivant ; au dernier demi, tout coup amène la jauge à 0 → mort (gérée côté stats).
        for (int i = 0; i < _hearts.Count; i++)
        {
            if (_hearts[i] == null) continue;

            int reste = _displayedHalves - (2 * i);
            Sprite s = reste >= 2 ? _heartFull
                     : reste == 1 ? (_heartHalf != null ? _heartHalf : _heartFull)
                     : _heartEmpty;
            _hearts[i].sprite = s;
        }
    }

    // -------------------------------------------------------------------------
    // Animations
    // -------------------------------------------------------------------------

    /// <summary>Anime les coeurs regagnes (agrandissement)</summary>
    private IEnumerator GainAnimation(int count)
    {
        // Cœurs non vides actuellement (dernier cœur partiel inclus).
        int nonEmpty = Mathf.CeilToInt(_displayedHalves / 2f);
        int startIdx = nonEmpty - count;
        for (int i = startIdx; i < Mathf.Min(nonEmpty, _hearts.Count); i++)
        {
            if (i >= 0 && i < _hearts.Count && _hearts[i] != null)
                StartCoroutine(HeartGainPulse(_hearts[i].rectTransform));
        }
        yield break;
    }

    private IEnumerator HeartGainPulse(RectTransform rt)
    {
        if (rt == null) yield break;
        Vector3 original = rt.localScale;
        float elapsed = 0f;
        float half = _gainDuration * 0.5f;

        // Agrandir
        while (elapsed < half)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, elapsed / half);
            rt.localScale = Vector3.Lerp(original, original * _gainScaleMax, t);
            yield return null;
        }
        // Retour
        elapsed = 0f;
        while (elapsed < half)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, elapsed / half);
            rt.localScale = Vector3.Lerp(original * _gainScaleMax, original, t);
            yield return null;
        }
        rt.localScale = original;
    }

    /// <summary>Shake de toute la barre a la perte de coeurs</summary>
    private IEnumerator LossAnimation(int count)
    {
        if (_barRect == null) yield break;

        Vector3 originalPos = _barRect.anchoredPosition3D;
        float elapsed = 0f;

        while (elapsed < _lossDuration)
        {
            elapsed += Time.deltaTime;
            float t = elapsed / _lossDuration;
            float intensity = _lossShakeIntensity * (1f - t);
            _barRect.anchoredPosition3D = originalPos + new Vector3(
                Random.Range(-intensity, intensity),
                Random.Range(-intensity, intensity),
                0f);
            yield return null;
        }

        _barRect.anchoredPosition3D = originalPos;
        _lossCo = null;                                        // 6k1
    }
}
