using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// UndergroundFog — Fog dense avec 3 niveaux.
/// Supporte le mode additif via Extend() : ajoute du fog pour une nouvelle cave
/// sans effacer le fog existant.
/// </summary>
public class UndergroundFog : MonoBehaviour, ISaveable
{
    [Header("Apparence")]
    [SerializeField] private Color _fogColor = Color.black;
    [SerializeField, Range(0.8f, 1f)] private float _fogFull = 0.95f;
    [SerializeField, Range(0.3f, 0.8f)] private float _fogVisited = 0.60f;
    [SerializeField] private string _sortingLayer = "CellContent";
    [SerializeField] private int _sortingOrder = 8;

    [Header("Vision")]
    [SerializeField, Range(1, 5)] private int _visionRadius = 3;
    [SerializeField, Range(0, 3)] private int _partialRadius = 1;

    private readonly Dictionary<(int, int), SpriteRenderer> _overlays = new();
    private readonly HashSet<(int, int)> _visited = new();
    private readonly HashSet<(int, int)> _caveCells = new();
    private Sprite _whiteSprite;
    private Material _fogMaterial;

    // =========================================================================
    // GÉNÉRATION — première cave (efface tout et recrée)
    // =========================================================================

    public void Generate(UndergroundGrid grid)
    {
        Clear();
        if (grid == null || !grid.IsGenerated) return;

        CreateSprite();

        float cs = grid.CellSize;
        Color full = new Color(_fogColor.r, _fogColor.g, _fogColor.b, _fogFull);

        // Couvrir toute la zone
        for (int x = 0; x < grid.Width; x++)
            for (int y = 0; y < grid.Height; y++)
            {
                if (_overlays.ContainsKey((x, y))) continue;

                Vector3 pos = grid.GridToWorld(x, y, -0.05f);
                var go = new GameObject("UF");
                go.transform.position = pos;
                go.transform.localScale = new Vector3(cs, cs, 1f);
                go.transform.SetParent(transform);

                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = _whiteSprite;
                sr.sharedMaterial = _fogMaterial;
                sr.color = full;
                sr.sortingLayerName = _sortingLayer;
                sr.sortingOrder = _sortingOrder;

                _overlays[(x, y)] = sr;
            }

        // Identifier les cave cells via le GRID (pas le layout)
        _visited.Clear();
        _caveCells.Clear();
        CollectCaveCells(grid);

        Debug.Log($"[UndergroundFog] ✅ {_overlays.Count} fog, {_caveCells.Count} cave cells");
    }

    // =========================================================================
    // EXTEND — ajouter du fog pour une cave additionnelle
    // Ne détruit PAS le fog existant. Ajoute des overlays si la grille a grandi.
    // Ajoute les cave cells du nouveau layout.
    // =========================================================================

    public void Extend(UndergroundGrid grid, CaveLayout newLayout)
    {
        if (grid == null) return;

        CreateSprite();

        float cs = grid.CellSize;
        Color full = new Color(_fogColor.r, _fogColor.g, _fogColor.b, _fogFull);

        // Ajouter des overlays pour les nouvelles cases (grille agrandie)
        for (int x = 0; x < grid.Width; x++)
            for (int y = 0; y < grid.Height; y++)
            {
                if (_overlays.ContainsKey((x, y))) continue;

                Vector3 pos = grid.GridToWorld(x, y, -0.05f);
                var go = new GameObject("UF");
                go.transform.position = pos;
                go.transform.localScale = new Vector3(cs, cs, 1f);
                go.transform.SetParent(transform);

                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = _whiteSprite;
                sr.sharedMaterial = _fogMaterial;
                sr.color = full;
                sr.sortingLayerName = _sortingLayer;
                sr.sortingOrder = _sortingOrder;

                _overlays[(x, y)] = sr;
            }

        // Ajouter les cave cells du nouveau layout
        for (int x = 0; x < newLayout.Width; x++)
            for (int y = 0; y < newLayout.Height; y++)
            {
                if (newLayout.IsFloor(x, y) || CaveAutoTiler.IsWallContour(newLayout, x, y))
                    _caveCells.Add((x, y));
            }

        Debug.Log($"[UndergroundFog] ✅ Extend : {_overlays.Count} fog, {_caveCells.Count} cave cells");
    }

    // =========================================================================
    // COLLECTE — identifie les cave cells via le grid (sol + contour)
    // =========================================================================

    private void CollectCaveCells(UndergroundGrid grid)
    {
        // Utiliser le grid directement — fonctionne pour toutes les caves
        for (int x = 0; x < grid.Width; x++)
            for (int y = 0; y < grid.Height; y++)
            {
                if (grid.IsFloor(x, y))
                { _caveCells.Add((x, y)); continue; }

                // Mur de contour : mur avec au moins un voisin sol
                if (!grid.IsFloor(x, y))
                {
                    bool adjFloor = false;
                    if (grid.IsFloor(x - 1, y) || grid.IsFloor(x + 1, y) ||
                        grid.IsFloor(x, y - 1) || grid.IsFloor(x, y + 1) ||
                        grid.IsFloor(x - 1, y - 1) || grid.IsFloor(x + 1, y - 1) ||
                        grid.IsFloor(x - 1, y + 1) || grid.IsFloor(x + 1, y + 1))
                        adjFloor = true;
                    if (adjFloor) _caveCells.Add((x, y));
                }
            }
    }

    // =========================================================================
    // MISE À JOUR VISION
    // =========================================================================

    public void UpdateVision(int heroX, int heroY)
    {
        int fullR = _visionRadius;
        int fadeR = _visionRadius + _partialRadius;

        for (int dx = -fullR; dx <= fullR; dx++)
            for (int dy = -fullR; dy <= fullR; dy++)
            {
                if (Mathf.Abs(dx) + Mathf.Abs(dy) <= fullR)
                    _visited.Add((heroX + dx, heroY + dy));
            }

        Color fullColor = new Color(_fogColor.r, _fogColor.g, _fogColor.b, _fogFull);
        Color visitedColor = new Color(_fogColor.r, _fogColor.g, _fogColor.b, _fogVisited);

        foreach (var kvp in _overlays)
        {
            int x = kvp.Key.Item1, y = kvp.Key.Item2;
            var sr = kvp.Value;
            if (sr == null) continue;

            if (!_caveCells.Contains((x, y)))
            {
                sr.gameObject.SetActive(true);
                sr.color = fullColor;
                continue;
            }

            int dist = Mathf.Abs(x - heroX) + Mathf.Abs(y - heroY);

            if (dist <= fullR)
            {
                sr.gameObject.SetActive(false);
            }
            else if (dist <= fadeR)
            {
                sr.gameObject.SetActive(true);
                float t = (float)(dist - fullR) / Mathf.Max(1, _partialRadius);
                float alpha = Mathf.Lerp(0f, _fogVisited, t);
                sr.color = new Color(_fogColor.r, _fogColor.g, _fogColor.b, alpha);
            }
            else if (_visited.Contains((x, y)))
            {
                sr.gameObject.SetActive(true);
                sr.color = visitedColor;
            }
            else
            {
                sr.gameObject.SetActive(true);
                sr.color = fullColor;
            }
        }
    }

    // =========================================================================
    // UTILITAIRES
    // =========================================================================

    public void HideAll()
    {
        foreach (var sr in _overlays.Values)
            if (sr != null) sr.gameObject.SetActive(false);
    }

    public void ShowAll()
    {
        foreach (var sr in _overlays.Values)
            if (sr != null) sr.gameObject.SetActive(true);
    }

    public void Clear()
    {
        foreach (var sr in _overlays.Values)
        {
            if (sr == null) continue;
            if (Application.isPlaying) Destroy(sr.gameObject);
            else DestroyImmediate(sr.gameObject);
        }
        _overlays.Clear();
        _visited.Clear();
        _caveCells.Clear();

        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            var child = transform.GetChild(i).gameObject;
            if (Application.isPlaying) Destroy(child);
            else DestroyImmediate(child);
        }
    }

    private void CreateSprite()
    {
        if (_whiteSprite != null) return;
        var tex = new Texture2D(4, 4);
        var px = new Color[16];
        for (int i = 0; i < 16; i++) px[i] = Color.white;
        tex.SetPixels(px);
        tex.Apply();
        _whiteSprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
        _fogMaterial = new Material(Shader.Find("Sprites/Default"));
        _fogMaterial.mainTexture = _whiteSprite.texture;
    }

    private void OnDestroy()
    {
        SaveSystem.Unregister(this);
        Clear();
        if (_fogMaterial != null) Destroy(_fogMaterial);
        if (_whiteSprite != null) { Destroy(_whiteSprite.texture); Destroy(_whiteSprite); }
    }

    // =========================================================================
    // Sauvegarde (chantier ⑥ 6h2)
    // =========================================================================
    //
    // ─── CE QUI EST SAUVEGARDE, ET CE QUI NE L EST PAS ───
    //
    // Seul _visited l est : les cases que le heros a deja vues. Tout le reste se
    // recalcule — _overlays sont les objets d affichage, _caveCells vient de la
    // grille, et le halo autour du heros est recalcule a chaque pas par
    // UpdateVision.
    //
    // C est la meme distinction que partout dans ce chantier : on ecrit ce que le
    // JOUEUR a fait, pas ce que le jeu peut reconstruire.
    //
    // ─── POURQUOI ON NE RAPPELLE PAS UpdateVision ICI ───
    //
    // Parce qu il faudrait la position du heros, qui ne sera restauree qu au rang 20.
    // Ce n est pas un manque : si on charge depuis la surface, le brouillard de
    // grotte n est pas affiche, et il le sera correctement a la premiere entree ;
    // et si on charge en etant deja en grotte, le premier pas du heros rappelle
    // UpdateVision de lui-meme. L etat restaure ici est la seule chose qui ne
    // pouvait pas etre devinee.

    private void OnEnable()
    {
        SaveSystem.Register(this);
        EventBus.Subscribe<OnZoneTransitionComplete>(OnZoneChanged);
        ApplyZoneVisibility();
    }

    private void OnDisable()
    {
        SaveSystem.Unregister(this);
        EventBus.Unsubscribe<OnZoneTransitionComplete>(OnZoneChanged);
    }

    // =========================================================================
    // Visible seulement sous terre (chantier ⑥ 6h3, correctif)
    // =========================================================================
    //
    // ─── LE PROBLEME ───
    //
    // Apres un chargement qui ramene en surface depuis une grotte, le brouillard de
    // grotte restait affiche PAR-DESSUS la surface. Il n a de sens qu au sous-sol :
    // en surface c est FogOfWar qui regne.
    //
    // ─── POURQUOI IL POUVAIT RESTER ───
    //
    // Personne, dans tout le projet, n appelle Clear() a la sortie d une grotte.
    // L extinction reposait entierement sur la desactivation de la racine du contenu
    // souterrain — un masquage fait par quelqu un d autre, a un instant donne, et
    // dont rien ne garantit qu il couvre CE composant. C est exactement le defaut
    // des ennemis crees a la racine de la scene (6h1 correctif).
    //
    // Donc meme remede : ce brouillard repond lui-meme de sa visibilite, a chaque
    // fin de transition de zone. SceneLoader publie cet evenement APRES avoir
    // restaure ses propres objets masques — cette passe a donc le dernier mot, meme
    // si un masquage anterieur avait reactive les overlays par erreur.
    //
    // ─── ON ETEINT LES RENDUS, ON NE DETRUIT RIEN ───
    //
    // Clear() detruirait les overlays, qu il faudrait recreer a chaque descente. On
    // coupe seulement les rendus : la donnee reste, et UpdateVision recalcule les
    // alphas a l entree suivante.

    private void OnZoneChanged(OnZoneTransitionComplete e) => ApplyZoneVisibility();

    private void ApplyZoneVisibility()
    {
        var sl = SceneLoader.Instance;
        bool show = sl == null || sl.CurrentZone == SceneLoader.ZoneScene.Underground;

        foreach (var kvp in _overlays)
        {
            var sr = kvp.Value;
            if (sr != null) sr.enabled = show;
        }
    }

    /// <summary>Etat du brouillard de grotte, tel qu il est ecrit dans le fichier.</summary>
    [System.Serializable]
    public class CaveFogSave
    {
        // Tableaux paralleles : une case vue = un index dans les deux.
        public int[] visitedX;
        public int[] visitedY;
    }

    public string SaveId => "world.cavefog";

    /// <summary>
    /// 12 : apres la grille de grotte (11), qui porte les cases auxquelles ces
    /// coordonnees se rapportent.
    /// </summary>
    public int RestoreOrder => 12;

    public object CaptureState()
    {
        if (_visited.Count == 0) return null;   // jamais descendu : rien a dire

        var xs = new int[_visited.Count];
        var ys = new int[_visited.Count];
        int i = 0;
        foreach (var (x, y) in _visited) { xs[i] = x; ys[i] = y; i++; }

        return new CaveFogSave { visitedX = xs, visitedY = ys };
    }

    public void RestoreState(SaveState state)
    {
        if (state.IsEmpty) return;

        var d = state.As<CaveFogSave>();
        if (d.visitedX == null || d.visitedY == null) return;

        int n = Mathf.Min(d.visitedX.Length, d.visitedY.Length);

        _visited.Clear();
        for (int i = 0; i < n; i++) _visited.Add((d.visitedX[i], d.visitedY[i]));

        // 6h3 correctif : si le chargement n entraine aucune transition de zone — on
        // etait deja sur la bonne couche — aucun evenement ne viendra remettre les
        // rendus d accord. On le fait donc ici aussi.
        ApplyZoneVisibility();

        Debug.Log($"[Save] world.cavefog restaure : {_visited.Count} case(s) deja vue(s).");
    }
}
