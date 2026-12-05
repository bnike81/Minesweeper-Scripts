using UnityEngine;

/// <summary>
/// WorldObject - Cache l'objet sur les cases non revelees.
/// Visible seulement quand le joueur decouvre la case correspondante.
/// </summary>
public class WorldObject : MonoBehaviour
{
    [SerializeField, ReadOnly] private int _gridX;
    [SerializeField, ReadOnly] private int _gridY;
    [SerializeField] private bool _alwaysVisible = false;

    private SpriteRenderer[] _renderers;
    private Collider2D[] _colliders;
    private bool _initialized = false;
    private bool _revealed = false;

    // Calque sur lequel cet objet s est enregistré. On le MÉMORISE au lieu de
    // relire ActiveGrid.Layer au moment de se désenregistrer : un décor détruit
    // alors que le héros est descendu en grotte effacerait sinon une entrée de la
    // couche grotte, et laisserait la sienne en surface à jamais occupée.
    // Chantier ②, sous-étape 2d.
    private GridLayer _layer;
    private bool _registered = false;

    // -------------------------------------------------------------------------

    public void Initialize(int gridX, int gridY)
    {
        _gridX = gridX;
        _gridY = gridY;
        // S'enregistrer dans le registre d occupation (évite FindObjectsOfType).
        // Celui-ci est indexé par calque — voir World/CellOccupancy.cs.
        _layer = ActiveGrid.Layer;
        CellOccupancy.RegisterBlocking(_layer, _gridX, _gridY);
        _registered = true;
        _initialized = true;

        _renderers = GetComponentsInChildren<SpriteRenderer>(true);
        _colliders = GetComponents<Collider2D>();

        if (_alwaysVisible) return;

        // Cache immediatement
        ApplyVisibility(false);

        // Abonne apres initialisation pour avoir les bonnes coordonnees
        EventBus.Subscribe<OnCellsRevealed>(OnCellsRevealed);

        // Verifie si la case est deja revelee (relance de partie)
        var cell = ActiveGrid.Current?.GetCell(_gridX, _gridY);
        if (cell != null && cell.IsRevealed)
        {
            _revealed = true;
            ApplyVisibility(true);
        }
    }

    private void OnDestroy()
    {
        if (_registered) CellOccupancy.UnregisterBlocking(_layer, _gridX, _gridY);
        if (_initialized && !_alwaysVisible)
            EventBus.Unsubscribe<OnCellsRevealed>(OnCellsRevealed);
    }

    // -------------------------------------------------------------------------

    private void OnCellsRevealed(OnCellsRevealed evt)
    {
        if (_revealed) return;
        if (evt.IsSummary) return; // déjà traité batch par batch
        foreach (var c in evt.Cells)
        {
            if (c.X == _gridX && c.Y == _gridY)
            {
                _revealed = true;
                ApplyVisibility(true);
                return;
            }
        }
    }

    // -------------------------------------------------------------------------

    // =========================================================================
    // Resynchronisation apres un chargement (chantier 6c)
    // =========================================================================
    //
    // ─── LE BUG QUE CECI CORRIGE ───
    //
    // _revealed est un verrou A SENS UNIQUE : il passe de faux a vrai quand la case
    // est revelee, et RIEN ne le remet a faux. Logique en jeu — on ne « re-cache »
    // pas une case decouverte — mais faux apres un chargement : un objet decouvert
    // ENTRE la sauvegarde et le chargement restait visible sur une case redevenue
    // cachee. Maisons, campements, marchands et fermes passent tous par ce
    // composant, donc tous etaient concernes.
    //
    // La restauration appelle donc ResyncAll, qui relit la case et applique la
    // visibilite DANS LES DEUX SENS.

    /// <summary>
    /// Relit l etat de la case et aligne la visibilite dessus, re-masquage compris.
    /// A n appeler qu apres une restauration : en jeu normal, le verrou a sens unique
    /// est le comportement voulu.
    /// </summary>
    public void ResyncVisibility()
    {
        if (_alwaysVisible) return;
        if (!_initialized) return;

        var cell = ActiveGrid.Current?.GetCell(_gridX, _gridY);
        bool shouldShow = cell != null && cell.IsRevealed;

        _revealed = shouldShow;
        ApplyVisibility(shouldShow);
    }

    /// <summary>
    /// Realigne TOUS les objets de monde sur l etat des cases. Appele une fois par
    /// chargement, d ou le FindObjectsOfType : ces objets n ont pas de registre, et
    /// un balayage par chargement est sans consequence.
    /// </summary>
    public static int ResyncAll()
    {
        var all = Object.FindObjectsOfType<WorldObject>(true);
        int n = 0;
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] == null) continue;
            all[i].ResyncVisibility();
            n++;
        }
        return n;
    }

    private void ApplyVisibility(bool visible)
    {
        foreach (var sr in _renderers)
            if (sr != null) sr.enabled = visible;

        foreach (var col in _colliders)
            if (col != null) col.enabled = visible;
    }
}
