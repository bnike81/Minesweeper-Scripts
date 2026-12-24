using System.Collections;
using UnityEngine;

/// <summary>
/// EnemyIndicators — indicateurs visuels de perception au-dessus d'un ennemi : le "!"
/// (détection) et le "?" (perte de vue / surprise fumée), avec leur animation de rebond.
/// Extrait d'EnemyBehaviour (refactor Tier 2). Vit sur le MÊME GameObject que l'ennemi.
///
/// Séparation nette : EnemyBehaviour (le cerveau) décide QUAND montrer un indicateur et
/// appelle ShowIndicator(...) ; ce composant décide COMMENT le rendre. Il ne lit ni l'IA
/// ni l'EnemyInstance — seulement transform + ActiveGrid + EnemyDatabase. Le seul état de
/// jeu partagé est passé explicitement (investigating) ou exposé (SmokeSurpriseShown).
///
/// NOTE : les poses d'alerte (PlayAlertPose / GenericAlertShake) restent côté EnemyBehaviour
/// car elles pilotent l'animation de sprite (EnemyAnimator), pas un indicateur.
/// </summary>
public class EnemyIndicators : MonoBehaviour
{
    // Provisoire : TMPro texte — sera remplace par sprites pixel art
    private GameObject _indicatorGO;

    [Header("Fumigene")]
    [Tooltip("Couleur de l'interrogation-surprise quand l'ennemi est pris dans le brouillard (violet par defaut).")]
    [SerializeField] private Color _smokeSurpriseColor = new Color(0.6f, 0.2f, 0.9f, 1f);
    private bool _smokeSurpriseShown = false;

    /// <summary>Couleur de la surprise-fumée (lue par EnemyBehaviour pour ses propres tours).</summary>
    public Color SmokeSurpriseColor => _smokeSurpriseColor;

    /// <summary>Drapeau « surprise fumée déjà montrée » — partagé avec le cœur du tour.</summary>
    public bool SmokeSurpriseShown { get => _smokeSurpriseShown; set => _smokeSurpriseShown = value; }

    // =========================================================================
    // Indicateurs "!" (détection) et "?" (perte de vue)
    // =========================================================================

    /// Affiche un "!" bondissant au-dessus de l ennemi (detection). Fire-and-forget.
    public void ShowAlert()
    {
        StartCoroutine(ShowIndicator("!", new Color(1f, 0.2f, 0.2f)));
    }

    /// Coroutine "!" — peut etre yieldee pour attendre la fin.
    public IEnumerator ShowAlertAndWait()
    {
        yield return StartCoroutine(
            ShowIndicator("!", new Color(1f, 0.2f, 0.2f)));
    }

    /// Indicateur d INTRODUCTION au combat : "!" ROUGE normal, SAUF si l ennemi joue un tour
    /// d ENQUÊTE (touché hors perception) → "!" couleur enquête (orange réglable). Affiché UNE
    /// fois à l intro (pendant le shake) ; le tour d enquête ne remontre donc pas de "!".
    public IEnumerator ShowIntroAndWait(bool investigating)
    {
        Color c = investigating ? StartledColor() : new Color(1f, 0.2f, 0.2f);
        yield return StartCoroutine(ShowIndicator("!", c));
    }

    /// Affiche un "?" au-dessus de l ennemi (perte de vue). Fire-and-forget.
    public void ShowLost()
    {
        StartCoroutine(ShowIndicator("?", new Color(0.4f, 0.7f, 1f)));
    }

    /// Coroutine "?" — peut etre yieldee pour attendre la fin.
    public IEnumerator ShowLostAndWait()
    {
        yield return StartCoroutine(
            ShowIndicator("?", new Color(0.4f, 0.7f, 1f)));
    }

    /// <summary>Affiche la surprise "?" violette UNE SEULE FOIS. Appele par SmokeEffect des que la
    /// fumee apparait sur un ennemi deja present (sans attendre son tour).</summary>
    public void ShowSmokeSurprise()
    {
        if (_smokeSurpriseShown) return;
        _smokeSurpriseShown = true;
        StartCoroutine(ShowIndicator("?", _smokeSurpriseColor));
    }

    /// <summary>
    /// Rend un indicateur (symbole + couleur) au-dessus de l'ennemi, avec l'animation de
    /// rebond + fade. Point de rendu unique : EnemyBehaviour appelle ceci pour tous ses "?"
    /// de perte de vue en cours de tour.
    /// </summary>
    public IEnumerator ShowIndicator(string symbol, Color color)
    {
        // Detruire l ancien si encore visible (un indicateur plus recent remplace l ancien).
        if (_indicatorGO != null) Destroy(_indicatorGO);

        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;

        // IMPORTANT (robustesse concurrence) : on travaille sur une reference LOCALE 'go'.
        // Si un AUTRE appel a ShowIndicator demarre pendant cette animation (ex. "?" temps reel
        // de la vigilance + "?" du tour sur le meme ennemi), il detruira CE 'go' via le Destroy
        // ci-dessus ; on le detecte alors dans la boucle et on sort PROPREMENT au lieu de lever
        // une NullReferenceException (qui tuait la coroutine appelante — le tour ennemi).
        var go = new GameObject("PerceptionIndicator");
        _indicatorGO = go;
        go.transform.SetParent(transform, false);

        var tmp = go.AddComponent<TMPro.TextMeshPro>();
        tmp.text = symbol;
        tmp.fontSize = 8f;
        tmp.alignment = TMPro.TextAlignmentOptions.Center;
        tmp.color = color;
        tmp.fontStyle = TMPro.FontStyles.Bold;
        tmp.enableWordWrapping = false;

        // Sorting au dessus de tout
        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.sortingLayerName = "CellContent";
            mr.sortingOrder = 20;
        }

        // Animation : bondit vers le haut puis fade
        float startY = cs * 0.8f;
        float peakY = cs * 1.6f;
        float duration = 0.7f;
        float t = 0f;

        while (t < duration)
        {
            // Detruit par un indicateur concurrent → on arrete cette animation sans crasher.
            if (go == null || tmp == null) yield break;

            t += Time.deltaTime;
            float progress = t / duration;

            // Courbe de rebond : monte vite, petit rebond, stabilise
            float bounce;
            if (progress < 0.3f)
            {
                // Montee rapide
                bounce = Mathf.Lerp(startY, peakY, progress / 0.3f);
            }
            else if (progress < 0.5f)
            {
                // Petit retour
                float sub = (progress - 0.3f) / 0.2f;
                bounce = Mathf.Lerp(peakY, peakY - cs * 0.15f, sub);
            }
            else
            {
                // Stabilise + fade
                float sub = (progress - 0.5f) / 0.5f;
                bounce = Mathf.Lerp(peakY - cs * 0.15f, peakY - cs * 0.1f, sub);
                tmp.color = new Color(color.r, color.g, color.b, 1f - sub);
            }

            go.transform.localPosition = new Vector3(0f, bounce, -0.1f);

            // Scale pop
            float scale = progress < 0.15f
                ? Mathf.Lerp(0f, 1.3f, progress / 0.15f)
                : progress < 0.3f
                    ? Mathf.Lerp(1.3f, 1f, (progress - 0.15f) / 0.15f)
                    : 1f;
            go.transform.localScale = Vector3.one * scale;

            yield return null;
        }

        if (go != null) Destroy(go);
        if (_indicatorGO == go) _indicatorGO = null;
    }

    private Color StartledColor()
    {
        var db = EnemyDatabase.Instance;
        return db != null ? db.investigationStartledColor : new Color(1f, 0.2f, 0.2f);
    }
}
