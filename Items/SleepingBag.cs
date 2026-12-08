using UnityEngine;

/// <summary>
/// SleepingBag — rend une case « reposable » : survol = tooltip, clic (héros à
/// côté) = dormir, reclic (sur le sac ou le héros endormi) = réveil.
///
/// Chantier 6m-2 (révision diag). Posé sur un GameObject de l'intérieur (tente).
/// La case de couchage est réglée DANS L'INSPECTEUR (_restCell), en coordonnées
/// de case du tilemap intérieur — même repère que la porte.
///
/// Détection identique à la porte (IndoorTilemapGrid) : souris via le nouvel
/// Input System → WorldToGrid → comparaison de case. Aucun collider à aligner.
///
/// DIAGNOSTIC : active « Debug Cases ». Au survol, le tooltip apparaît sur la
/// vraie case du sac — s'il n'apparaît nulle part, le composant ne tourne pas
/// (mauvais GO / intérieur inactif). À chaque clic, un log donne l'état complet
/// (indoor, grille, caméra, RestController, RestPanel, case cliquée, héros, dist).
/// </summary>
public class SleepingBag : MonoBehaviour
{
    [Header("=== Point de couchage ===")]
    [Tooltip("Case EXACTE où dormir, en coordonnées du tilemap intérieur.\n" +
             "Survole le sac (Debug Cases activé) : le tooltip apparaît sur la " +
             "bonne case, et chaque clic logue la case sous la souris.")]
    [SerializeField] private Vector2Int _restCell;

    [Tooltip("Nom montré au joueur / au point de sauvegarde.")]
    [SerializeField] private string _spotName = "sac de couchage";

    [Header("=== Réglage ===")]
    [Tooltip("Distance max entre le héros et le sac pour pouvoir se reposer.")]
    [SerializeField, Range(1, 4)] private int _maxDistToRest = 1;

    [Tooltip("Logue l'état complet à chaque clic (pour trouver la case et le blocage).")]
    [SerializeField] private bool _debugCases = false;

    public Vector2Int RestCell => _restCell;
    public string SpotName =>
        string.IsNullOrWhiteSpace(_spotName) ? "sac de couchage" : _spotName;

    private bool _tooltipShown;
    private Camera _cam;

    /// <summary>
    /// Caméra du jeu. Camera.main est NULL dans ce projet (la caméra de Core n'est
    /// pas taggée MainCamera), donc on reprend le repli maison déjà utilisé ailleurs
    /// (GameOverCurtain) : FindObjectOfType en secours. Mis en cache.
    /// </summary>
    private Camera Cam()
    {
        if (_cam != null) return _cam;
        _cam = Camera.main != null ? Camera.main : FindObjectOfType<Camera>();
        return _cam;
    }

    private void Update()
    {
        var mouse = UnityEngine.InputSystem.Mouse.current;
        bool clicked = mouse != null && mouse.leftButton.wasPressedThisFrame;

        var im = IndoorManager.Instance;
        bool indoor = im != null && im.IsIndoor;
        var grid = im != null ? im.ActiveIndoor : null;
        var cam = Cam();
        var rc = RestController.Instance;

        // Un clic logue TOUJOURS l'état, même si une garde va couper juste après :
        // si tu cliques et que RIEN ne s'affiche, le composant ne tourne pas.
        if (clicked && _debugCases)
            Debug.Log($"[SleepingBag] CLIC — indoor={indoor} grid={(grid != null)} " +
                      $"cam={(cam != null)} rc={(rc != null)} panel={(RestPanel.Instance != null)}");

        if (!indoor || grid == null || cam == null || mouse == null) { HideTip(); return; }

        // Case sous la souris (même conversion que la porte).
        Vector3 screen = mouse.position.ReadValue();
        float camDist = Mathf.Abs(cam.transform.position.z);
        Vector3 world = cam.ScreenToWorldPoint(new Vector3(screen.x, screen.y, camDist));
        Vector2Int mouseCell = grid.WorldToGrid(world);

        var hero = HeroController.Instance;
        bool onBag = mouseCell == _restCell;
        bool resting = rc != null && rc.IsResting;

        // ── Tooltip au survol ───────────────────────────────────────────────
        if (onBag)
        {
            if (!_tooltipShown)
            {
                TooltipUI.Show(resting ? "Réveiller" : $"Se reposer — {SpotName}");
                _tooltipShown = true;
            }
        }
        else HideTip();

        if (!clicked) return;

        if (_debugCases)
            Debug.Log($"[SleepingBag] case cliquée={mouseCell} sac={_restCell} onBag={onBag} " +
                      $"héros={(hero != null ? hero.GridPosition.ToString() : "null")} resting={resting}");

        if (rc == null)
        {
            if (_debugCases)
                Debug.LogWarning("[SleepingBag] RestController.Instance NULL — pose un GO " +
                                 "avec RestController dans la scène Hero.");
            return;
        }

        // ── Réveil : clic sur le sac OU sur le héros endormi ────────────────
        if (resting)
        {
            if (onBag || (hero != null && mouseCell == hero.GridPosition)) rc.Wake();
            return;
        }

        // ── Repos : clic sur la case du sac, héros assez proche ─────────────
        if (!onBag || hero == null) return;

        int dist = Mathf.Max(
            Mathf.Abs(hero.GridPosition.x - _restCell.x),
            Mathf.Abs(hero.GridPosition.y - _restCell.y));
        if (dist > _maxDistToRest)
        {
            if (_debugCases)
                Debug.Log($"[SleepingBag] trop loin : dist={dist} > {_maxDistToRest} — " +
                          $"approche le héros du sac (ou augmente Max Dist To Rest).");
            return;
        }

        rc.RequestRest(this);
    }

    private void HideTip()
    {
        if (_tooltipShown) { TooltipUI.Hide(); _tooltipShown = false; }
    }
}
