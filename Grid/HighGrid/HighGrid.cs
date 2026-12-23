using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// HighGrid — Grille altitude +1 commune à TOUTES les montagnes.
/// Singleton indépendant, pas enfant de MountainSpawner.
///
/// Chaque MountainSpawner enregistre son plateau via RegisterPlateau().
/// HighGrid fusionne tous les plateaux en une seule grille.
///
/// Hiérarchie :
///   MainGrid/HighGrid (GO indépendant)
///     ├── HighGridVisuals
///     └── HighGridFog
/// </summary>
public class HighGrid : MonoBehaviour
{
    public static HighGrid Instance { get; private set; }

    private Dictionary<(int, int), Cell> _cells = new();
    private Dictionary<int, int> _globalLeftAtY = new();
    private Dictionary<int, int> _globalRightAtY = new();
    private int _minY = int.MaxValue, _maxY = int.MinValue;
    private bool _visualsCreated;

    // Références aux sous-systèmes
    private HighGridVisuals _visuals;
    private HighGridFog _fog;

    public bool HasCells => _cells.Count > 0;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    // =========================================================================
    // ENREGISTREMENT DE PLATEAUX
    // =========================================================================

    /// <summary>
    /// Enregistre un plateau montagneux. Peut être appelé plusieurs fois
    /// par différents MountainSpawner.
    /// </summary>
    public void RegisterPlateau(
        Dictionary<int, int> leftAtY,
        Dictionary<int, int> rightAtY,
        int minY, int maxY)
    {
        int newCells = 0;

        // Fusionner les limites
        foreach (var kvp in leftAtY)
        {
            int cy = kvp.Key;
            if (!_globalLeftAtY.ContainsKey(cy) || kvp.Value < _globalLeftAtY[cy])
                _globalLeftAtY[cy] = kvp.Value;
        }
        foreach (var kvp in rightAtY)
        {
            int cy = kvp.Key;
            if (!_globalRightAtY.ContainsKey(cy) || kvp.Value > _globalRightAtY[cy])
                _globalRightAtY[cy] = kvp.Value;
        }

        if (minY < _minY) _minY = minY;
        if (maxY > _maxY) _maxY = maxY;

        // Interpoler les Y manquants
        int lastLeft = -1, lastRight = -1;
        for (int cy = _minY; cy <= _maxY; cy++)
        {
            if (_globalLeftAtY.ContainsKey(cy)) lastLeft = _globalLeftAtY[cy];
            else if (lastLeft >= 0) _globalLeftAtY[cy] = lastLeft;

            if (_globalRightAtY.ContainsKey(cy)) lastRight = _globalRightAtY[cy];
            else if (lastRight >= 0) _globalRightAtY[cy] = lastRight;
        }

        // Créer les cellules UNIQUEMENT sur le plateau intérieur.
        // NOTE : la lecture de la grille de SURFACE est VOULUE ici — le plateau
        // (Grid +1) est défini par le masque IsMountainPlateau posé sur les cases
        // de la surface. Ce n est pas un couplage à retirer, contrairement aux
        // métriques de case (voir CellStep plus bas, chantier ②, phase 2a).
        var gm = GridManager.Instance;
        for (int cy = _minY; cy <= _maxY; cy++)
        {
            if (!_globalLeftAtY.ContainsKey(cy) || !_globalRightAtY.ContainsKey(cy)) continue;
            int lx = _globalLeftAtY[cy] + 1;
            int rx = _globalRightAtY[cy];

            for (int cx = lx; cx < rx; cx++)
            {
                if (_cells.ContainsKey((cx, cy))) continue;

                // Vérifier que c'est bien du plateau intérieur (pas de la silhouette)
                if (gm != null)
                {
                    var mainCell = gm.GetCell(cx, cy);
                    if (mainCell == null) continue;
                    if (!mainCell.IsMountainPlateau) continue;
                }

                _cells[(cx, cy)] = new Cell(cx, cy, BiomeType.Cave);
                newCells++;
            }
        }

        Debug.Log($"[HighGrid] Plateau enregistré : +{newCells} cases (total {_cells.Count})");

        // Recréer les visuels et fog
        RebuildVisuals();
    }

    // =========================================================================
    // VISUELS ET FOG
    // =========================================================================

    /// <summary>
    /// Apres un « Continuer » (repos save, cas B) : le calque et ses cases persistent, mais
    /// le GameObject a pu etre desactive par le rideau de game over et les visuels + fog ne
    /// sont pas reconstruits (RegisterPlateau n est pas rappele quand la montagne persiste).
    /// On force l etat actif et on reconstruit visuels + fog depuis les cases deja
    /// enregistrees — d ou le retour du plateau ET de son fog.
    /// </summary>
    public void RefreshAfterReload()
    {
        if (!HasCells) return;
        RebuildVisuals();
    }

    private void RebuildVisuals()
    {
        // Le calque DOIT etre actif avant de (re)construire : RebuildVisuals n est
        // appele que depuis RegisterPlateau, donc au spawn d une montagne — ce qui a
        // toujours lieu en SURFACE. Si le GameObject etait reste inactif (cache par le
        // rideau du game over, ou par SceneLoader apres un passage en grotte, et pas
        // encore reactive au bon moment), deux choses cassaient : GetComponentInChildren
        // n explore pas les enfants inactifs (-> composants recrees VIDES, sans sprites),
        // et les sprites crees sous un parent inactif restaient invisibles. D ou « la
        // base apparait mais pas le plateau » a la regeneration. On force l etat actif.
        if (!gameObject.activeSelf) gameObject.SetActive(true);

        // Chercher les GOs enfants existants (placés dans la hiérarchie)
        if (_visuals == null) _visuals = GetComponentInChildren<HighGridVisuals>(true);
        if (_fog == null) _fog = GetComponentInChildren<HighGridFog>(true);

        // Si pas trouvés, les créer dynamiquement
        if (_visuals == null)
        {
            var visualsGO = new GameObject("HighGridVisuals");
            visualsGO.transform.SetParent(transform);
            _visuals = visualsGO.AddComponent<HighGridVisuals>();
        }
        if (_fog == null)
        {
            var fogGO = new GameObject("HighGridFog");
            fogGO.transform.SetParent(transform);
            _fog = fogGO.AddComponent<HighGridFog>();
        }

        // Initialiser avec les données actuelles
        _visuals.Initialize(this);
        _fog.Initialize(this, _visuals);
    }

    // =========================================================================
    // ACCÈS
    // =========================================================================

    public Cell GetCell(int worldX, int worldY)
    {
        _cells.TryGetValue((worldX, worldY), out var cell);
        return cell;
    }

    public bool IsInPlateau(int worldX, int worldY)
    {
        return _cells.ContainsKey((worldX, worldY));
    }

    public Dictionary<(int, int), Cell> GetAllCells() => _cells;

    /// <summary>
    /// Efface tout le plateau (cases, limites, visuels, fog). Appele au rechargement
    /// quand l etat charge est ANTERIEUR a l apparition de la montagne (niveau charge
    /// sous le niveau d apparition) : le plateau d avant le game over n a plus lieu
    /// d etre, il sera reconstruit par le MountainSpawner a la prochaine montee. Sans
    /// ca, l ancien plateau reste flottant au-dessus de la grille revenue au niveau 1.
    /// </summary>
    public void Clear()
    {
        _cells.Clear();
        _globalLeftAtY.Clear();
        _globalRightAtY.Clear();
        _minY = int.MaxValue;
        _maxY = int.MinValue;
        _visualsCreated = false;

        // NE PAS detruire _visuals / _fog : ce sont les composants CONFIGURES dans
        // l Inspector (sprites sol et arbres du plateau). Les detruire forcerait
        // RebuildVisuals a en recreer via AddComponent au prochain RegisterPlateau —
        // des composants VIDES, sans sprites -> plateau invisible (seul le fog, qui
        // genere son sprite par code, reapparaissait). On GARDE les composants et on
        // les reinitialise sur des cases vides : ils effacent leurs sprites enfants et
        // il n y a plus rien a dessiner. A la remontee, RegisterPlateau -> Initialize
        // les reconstruit AVEC leurs sprites, identique au premier spawn.
        if (_visuals != null) _visuals.Initialize(this);
        if (_fog != null) _fog.Initialize(this, _visuals);

        Debug.Log("[HighGrid] Plateau efface (composants conserves, cases videes).");
    }

    /// <summary>
    /// Pas de case, lu dans GridGeometry (source de vérité du projet) et non plus
    /// sur la grille de surface avec un repli codé en dur. Voir chantier ②, 2a.
    /// </summary>
    public float CellStep => GridGeometry.CellStep;
}
