using System.Collections;
using UnityEngine;

/// <summary>
/// EnemyHealthBar — visuel de vie d'un ennemi : rangée de cœurs (si les sprites sont
/// assignés dans EnemyDatabase) ou barre verte legacy en fallback.
///
/// Extrait d'EnemyInstance (refactor Tier 2, étape 1). Vit sur le MÊME GameObject que
/// l'ennemi (ajouté dans EnemyInstance.Awake), donc son transform est celui de l'ennemi.
///
/// Ce composant ne détient AUCUNE donnée de jeu : les points de vie (en demi-cœurs) lui
/// sont passés en paramètres à chaque appel — il ne fait qu'afficher. La visibilité est
/// pilotée par le survol (SetHovered) et par un flash bref à chaque dégât (ShowFlash).
/// </summary>
public class EnemyHealthBar : MonoBehaviour
{
    private SpriteRenderer _healthBarBgRenderer;
    private SpriteRenderer _healthBarFillRenderer;
    private SpriteRenderer[] _heartRenderers;
    private bool _useHearts;
    private Sprite _hFull, _hHalf, _hEmpty;
    private float _barFullWidth = 1f;

    private bool _hovered;
    private Coroutine _healthFlashCo;

    // =========================================================================
    // Construction
    // =========================================================================

    public void Setup(int maxHalves)
    {
        // Mode cœurs si les sprites globaux sont assignés (EnemyDatabase), sinon barre legacy.
        var db = EnemyDatabase.Instance;
        _hFull = db != null ? db.heartFull : null;
        _hHalf = db != null ? db.heartHalf : null;
        _hEmpty = db != null ? db.heartEmpty : null;
        _useHearts = (_hFull != null && _hEmpty != null);

        if (_useHearts) SetupHeartBar(db, maxHalves);
        else SetupFillBar();

        SetVisible(false);
    }

    /// Rangée de petits cœurs au-dessus de l ennemi (mêmes sprites que la HP bar du héros).
    private void SetupHeartBar(EnemyDatabase db, int maxHalves)
    {
        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        float barY = cs * (db != null ? db.enemyHeartHeight : 0.52f);
        int hearts = Mathf.Max(1, maxHalves / 2);
        float size = cs * (db != null ? db.enemyHeartSize : 0.16f);
        float spacing = size * 1.02f;                   // légèrement espacés
        float totalW = spacing * (hearts - 1);
        float startX = -totalW * 0.5f;                  // rangée centrée

        _heartRenderers = new SpriteRenderer[hearts];
        for (int i = 0; i < hearts; i++)
        {
            var go = new GameObject("Heart_" + i);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(startX + spacing * i, barY, -0.03f);
            go.transform.localScale = new Vector3(size, size, 1f);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = _hFull;
            sr.sortingLayerName = "CellContent";
            sr.sortingOrder = 12;
            _heartRenderers[i] = sr;
        }
    }

    /// Barre verte legacy (fallback si les sprites cœur ne sont pas assignés).
    private void SetupFillBar()
    {
        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        float barY = cs * (EnemyDatabase.Instance != null ? EnemyDatabase.Instance.enemyHeartHeight : 0.52f);
        float barW = cs * 0.85f;
        float barH = cs * 0.08f;

        var bgGO = new GameObject("HealthBarBG");
        bgGO.transform.SetParent(transform, false);
        bgGO.transform.localPosition = new Vector3(0f, barY, -0.02f);
        bgGO.transform.localScale = new Vector3(barW, barH, 1f);
        _healthBarBgRenderer = bgGO.AddComponent<SpriteRenderer>();
        _healthBarBgRenderer.sprite = GetWhiteSprite();
        _healthBarBgRenderer.color = new Color(0.15f, 0.15f, 0.15f, 0.9f);
        _healthBarBgRenderer.sortingLayerName = "CellContent";
        _healthBarBgRenderer.sortingOrder = 11;

        var fillGO = new GameObject("HealthBarFill");
        fillGO.transform.SetParent(transform, false);
        fillGO.transform.localPosition = new Vector3(0f, barY, -0.03f);
        fillGO.transform.localScale = new Vector3(barW, barH * 0.75f, 1f);
        _healthBarFillRenderer = fillGO.AddComponent<SpriteRenderer>();
        _healthBarFillRenderer.sprite = GetWhiteSprite();
        _healthBarFillRenderer.color = Color.green;
        _healthBarFillRenderer.sortingLayerName = "CellContent";
        _healthBarFillRenderer.sortingOrder = 12;

        _barFullWidth = barW;
    }

    // =========================================================================
    // Rafraîchissement
    // =========================================================================

    // Met à jour les SPRITES/remplissage sans toucher la VISIBILITÉ (pilotée par hover/flash).
    public void Refresh(int currentHalves, int maxHalves)
    {
        if (_useHearts)
        {
            if (_heartRenderers == null) return;
            // Cœur n°i : reste = demis − 2i → ≥2 plein, ==1 demi, ≤0 vide.
            for (int i = 0; i < _heartRenderers.Length; i++)
            {
                if (_heartRenderers[i] == null) continue;
                int reste = currentHalves - (2 * i);
                _heartRenderers[i].sprite =
                    reste >= 2 ? _hFull
                  : reste == 1 ? (_hHalf != null ? _hHalf : _hFull)
                  : _hEmpty;
            }
            return;
        }

        // Fallback barre legacy
        if (_healthBarFillRenderer == null) return;
        float ratio = maxHalves > 0 ? (float)currentHalves / maxHalves : 0f;
        var s = _healthBarFillRenderer.transform.localScale;
        _healthBarFillRenderer.transform.localScale =
            new Vector3(_barFullWidth * ratio, s.y, s.z);
        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        float barY = cs * (EnemyDatabase.Instance != null ? EnemyDatabase.Instance.enemyHeartHeight : 0.52f);
        _healthBarFillRenderer.transform.localPosition = new Vector3(
            _barFullWidth * (ratio - 1f) * 0.5f, barY, -0.03f);
        _healthBarFillRenderer.color = Color.Lerp(Color.red, Color.green, ratio);
    }

    // =========================================================================
    // Flash au dégât
    // =========================================================================

    public void ShowFlash(int currentHalves, int maxHalves)
    {
        Refresh(currentHalves, maxHalves);
        SetVisible(true);
        if (_healthFlashCo != null) StopCoroutine(_healthFlashCo);
        _healthFlashCo = StartCoroutine(HealthFlashRoutine());
    }

    private IEnumerator HealthFlashRoutine()
    {
        float dur = EnemyDatabase.Instance != null
            ? EnemyDatabase.Instance.enemyHeartDamageFlash : 1.2f;
        yield return WaitCache.Get(dur);
        _healthFlashCo = null;
        if (!_hovered) SetVisible(false); // on garde affiché tant qu on survole
    }

    // =========================================================================
    // Survol
    // =========================================================================

    /// <summary>
    /// Informe la barre du survol de l'ennemi. En survol : rafraîchit + montre. Hors
    /// survol : cache, sauf si un flash de dégât est encore en cours (il se recachera
    /// de lui-même à sa fin). Regroupe l'ancien couplage _hovered + _healthFlashCo que
    /// le bloc Hover d'EnemyInstance portait auparavant.
    /// </summary>
    public void SetHovered(bool hovered, int currentHalves, int maxHalves)
    {
        _hovered = hovered;
        if (hovered)
        {
            Refresh(currentHalves, maxHalves);
            SetVisible(true);
        }
        else if (_healthFlashCo == null)
        {
            SetVisible(false);
        }
    }

    // =========================================================================
    // Visibilité
    // =========================================================================

    public void SetVisible(bool v)
    {
        if (_healthBarBgRenderer != null) _healthBarBgRenderer.enabled = v;
        if (_healthBarFillRenderer != null) _healthBarFillRenderer.enabled = v;
        if (_heartRenderers != null)
            foreach (var h in _heartRenderers)
                if (h != null) h.enabled = v;
    }

    // =========================================================================
    // Sprite blanc partagé — créé une seule fois pour TOUS les ennemis
    // =========================================================================

    private static Sprite _sharedWhiteSprite;
    private static Sprite GetWhiteSprite()
    {
        if (_sharedWhiteSprite != null) return _sharedWhiteSprite;
        var tex = new Texture2D(2, 2);
        tex.SetPixels(new[] { Color.white, Color.white, Color.white, Color.white });
        tex.Apply();
        _sharedWhiteSprite = Sprite.Create(tex,
            new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 2f);
        return _sharedWhiteSprite;
    }
}
