using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// EnemyHoverUI — visuel de survol d'un ennemi : teinte jaune du sprite, label de nom,
/// et overlays de perception (le rayon rouge). Extrait d'EnemyInstance (refactor Tier 2,
/// étape 2). Vit sur le MÊME GameObject que l'ennemi.
///
/// Les événements pointer (OnPointerEnter/OnPointerExit) restent sur EnemyInstance — c'est
/// elle qui implémente les interfaces IPointer* — et délèguent ici. Ce composant lit les
/// données vivantes de l'ennemi (nom, perception, sprite, couleur d'origine, état) via son
/// owner, posé une fois dans EnemyInstance.Awake.
/// </summary>
public class EnemyHoverUI : MonoBehaviour
{
    [Header("=== Label nom ===")]
    [SerializeField] private float _labelOffsetY = 0.6f;
    [SerializeField] private float _labelFontSize = 2f;

    private EnemyInstance _owner;
    private TMPro.TextMeshPro _nameLabel;
    private readonly List<GameObject> _perceptionOverlays = new List<GameObject>();
    private static Sprite _sharedOverlaySprite;

    public void Init(EnemyInstance owner) { _owner = owner; }

    // =========================================================================
    // Survol — appelé par EnemyInstance.OnPointerEnter / ResetHoverVisuals
    // =========================================================================

    public void OnHoverEnter()
    {
        var sr = _owner != null ? _owner.Sprite : null;
        if (sr != null) sr.color = Color.Lerp(_owner.OriginalColor, Color.yellow, 0.3f);
        ShowLabel();
        ShowPerception();
    }

    public void ResetVisuals()
    {
        var sr = _owner != null ? _owner.Sprite : null;
        if (_owner != null && !_owner.IsDead && sr != null)
            sr.color = _owner.OriginalColor;
        HideLabel();
        HidePerception();
    }

    // =========================================================================
    // Label de nom
    // =========================================================================

    public void CreateLabel()
    {
        var go = new GameObject("NameLabel");
        go.transform.SetParent(transform, false);
        // Hauteur globale (EnemyDatabase) si dispo, sinon l offset par instance.
        float labelY = EnemyDatabase.Instance != null
            ? EnemyDatabase.Instance.enemyLabelHeight : _labelOffsetY;
        go.transform.localPosition = new Vector3(0f, labelY, -0.1f);

        _nameLabel = go.AddComponent<TMPro.TextMeshPro>();
        _nameLabel.text = EnemyName();
        _nameLabel.fontSize = _labelFontSize;
        _nameLabel.alignment = TMPro.TextAlignmentOptions.Center;
        _nameLabel.color = Color.white;
        _nameLabel.fontStyle = TMPro.FontStyles.Bold;

        // Sorting au dessus des ennemis
        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.sortingLayerName = "CellContent";
            mr.sortingOrder = 15;
        }
    }

    public void ShowLabel()
    {
        if (_nameLabel == null) return;
        _nameLabel.text = EnemyName();
        // Hauteur globale (EnemyDatabase) si dispo, sinon l offset par instance.
        float labelY = EnemyDatabase.Instance != null
            ? EnemyDatabase.Instance.enemyLabelHeight : _labelOffsetY;
        _nameLabel.transform.localPosition = new Vector3(0f, labelY, -0.1f);
        _nameLabel.gameObject.SetActive(true);
    }

    public void HideLabel()
    {
        if (_nameLabel == null) return;
        _nameLabel.gameObject.SetActive(false);
    }

    private string EnemyName() =>
        _owner != null ? EnemyStats.DisplayName(_owner.Enemy) : string.Empty;

    // =========================================================================
    // Overlays de perception
    // =========================================================================

    /// Affiche un overlay rouge semi-transparent sur les cases dans le rayon de perception
    /// de l ennemi. La FORME depend du comportement (meme regle que l IA, via
    /// EnemyBehaviour.InPerception) : losange Manhattan pour melee/ranged, carre Chebyshev
    /// a coins coupes pour FlyingMelee. Utilise perceptionFogColor de EnemyDatabase.
    public void ShowPerception()
    {
        HidePerception();
        if (_owner == null) return;

        var data = EnemyStats.DataOf(_owner.Enemy);   // 4d : resolution identifiant d abord
        int radius = data?.perceptionRadius ?? 3;
        EnemyBehaviorType behavior = data?.behavior ?? EnemyBehaviorType.Melee;
        Color overlayColor = data?.perceptionFogColor
            ?? new Color(1f, 0f, 0f, 0.15f);

        // Creer le sprite partage si necessaire
        if (_sharedOverlaySprite == null)
        {
            var tex = new Texture2D(4, 4);
            var px = new Color[16];
            for (int i = 0; i < 16; i++) px[i] = Color.white;
            tex.SetPixels(px);
            tex.Apply();
            _sharedOverlaySprite = Sprite.Create(
                tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
        }

        float cellSize = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;

        // ─── v13 FIX FINAL : utiliser WorldToGrid pour obtenir la case
        // reellement sous le sprite, en tenant compte de l offset grille ───
        var activeGrid = ActiveGrid.Current;

        int centerX, centerY;
        if (activeGrid != null)
        {
            var centerGrid = activeGrid.WorldToGrid(transform.position);
            centerX = centerGrid.x;
            centerY = centerGrid.y;

            // Securite : si hors bornes, retomber sur les coords logiques
            if (!activeGrid.IsInBounds(centerX, centerY))
            {
                centerX = _owner.GridX;
                centerY = _owner.GridY;
            }
        }
        else
        {
            centerX = _owner.GridX;
            centerY = _owner.GridY;
        }
        // ─── fin FIX ───

        for (int dx = -radius; dx <= radius; dx++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                if (dx == 0 && dy == 0) continue;
                // Meme forme que l IA : losange (melee/ranged) ou carre a coins coupes (flying).
                if (!EnemyBehaviour.InPerception(behavior, dx, dy, radius)) continue;

                int cx = centerX + dx;
                int cy = centerY + dy;

                if (activeGrid == null) continue;
                if (!activeGrid.IsInBounds(cx, cy)) continue;

                var cell = activeGrid.GetCell(cx, cy);
                if (cell == null) continue;

                // Montagne et mer/plage CACHENT le rayon (comme les murs de grotte). Les arbres
                // et les cases NON REVELEES ne le cachent plus : le rayon de danger de l ennemi
                // visible s affiche toujours en entier (surface comme cave).
                if (cell.IsMountainReserved || cell.IsCoastWater) continue;

                // Ne pas overlay les murs cave
                if (activeGrid is UndergroundGrid ug && !ug.IsFloor(cx, cy)) continue;

                // ─── v13 FIX : utiliser GridToWorld pour appliquer l offset ───
                Vector3 worldPos = activeGrid.GridToWorld(cx, cy, -0.04f);

                var go = new GameObject("PerceptionOverlay");
                // FIX multi-scenes : l'overlay vit dans la scene de SON ennemi (grotte / indoor
                // / surface), pas dans un conteneur partage unique. Un conteneur cree en surface
                // restait dans la scene surface MASQUEE pendant une grotte -> overlays grotte
                // invisibles apres un aller-retour. Ici l'overlay est toujours dans la bonne scene,
                // visible quand l'ennemi l'est et detruit avec sa scene.
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, gameObject.scene);
                go.transform.position = worldPos;
                go.transform.localScale = new Vector3(cellSize, cellSize, 1f);

                var overlaysr = go.AddComponent<SpriteRenderer>();
                overlaysr.sprite = _sharedOverlaySprite;
                overlaysr.color = overlayColor;
                overlaysr.sortingLayerName = "CellContent";
                overlaysr.sortingOrder = 5;

                _perceptionOverlays.Add(go);
            }
        }
    }

    public void HidePerception()
    {
        for (int i = _perceptionOverlays.Count - 1; i >= 0; i--)
        {
            if (_perceptionOverlays[i] != null)
                Destroy(_perceptionOverlays[i]);
        }
        _perceptionOverlays.Clear();
    }

    // =========================================================================
    // Nettoyage global des overlays
    // =========================================================================
    //
    // Plus de conteneur partage (incompatible avec le multi-scenes surface/grotte/indoor) :
    // chaque overlay vit dans la scene de son ennemi et meurt avec elle. Le nettoyage de masse
    // (filet au chargement d une save / transition de zone) parcourt donc les ennemis vivants
    // et detruit leurs overlays via HidePerception ; ceux d un ennemi deja detruit sont partis
    // avec lui (EnemyInstance.OnDestroy -> HidePerception).

    /// <summary>
    /// Retire TOUS les overlays de perception des ennemis vivants.
    /// Appele par EnemyInstance.ResetAllHoverVisuals (chargement d une save / transition).
    /// </summary>
    public static int DestroyAllPerceptionOverlays()
    {
        int n = 0;
        for (int i = 0; i < EnemyInstance.All.Count; i++)
        {
            var e = EnemyInstance.All[i];
            if (e == null || e.HoverUI == null) continue;
            n += e.HoverUI._perceptionOverlays.Count;
            e.HoverUI.HidePerception();
        }
        return n;
    }
}
