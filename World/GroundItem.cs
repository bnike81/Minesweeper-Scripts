using UnityEngine;
using UnityEngine.EventSystems;
using System.Collections;

/// <summary>
/// GroundItem - Objet pose au sol, cliquable pour ramasser.
/// </summary>
public class GroundItem : MonoBehaviour
{
    private ItemData _itemData;
    private int _quantity;

    // Proprietes publiques pour HeroController
    public ItemData ItemData => _itemData;
    public int Quantity => _quantity;

    // ─── Expose pour la sauvegarde (chantier 6d) ─────────────────────────────
    //
    // Lecture seule. La sauvegarde a besoin de savoir OU est l objet et s il vient
    // du butin ou de la generation :
    //
    //   - la CASE, pas la position monde : l objet oscille (GroundItemBobManager),
    //     donc sa position a l instant de la sauvegarde est une frame d animation,
    //     pas une donnee. On recalcule la position au chargement.
    //
    //   - IsFixed : un objet FIXE est pose par la generation ou un secteur, pas par
    //     le butin. Le sauvegarder le dupliquerait, puisque son createur le reposera.

    /// <summary>Colonne de la case qui porte cet objet.</summary>
    public int GridX => _gridX;

    /// <summary>Ligne de la case qui porte cet objet.</summary>
    public int GridY => _gridY;

    /// <summary>Calque de grille sur lequel cet objet se trouve.</summary>
    public GridLayer Layer => _layer;

    /// <summary>Pose par la generation (vrai) ou lache en butin (faux) ?</summary>
    public bool IsFixed => _fixed;
    private bool _collected = false;

    [SerializeField] private float _bobAmplitude = 0.05f;
    [SerializeField] private float _bobSpeed = 2f;

    private Vector3 _startPos;
    private SpriteRenderer _sr;

    // -------------------------------------------------------------------------

    private int _gridX, _gridY;
    private bool _fixed;

    // Calque sur lequel cet objet s est enregistré, mémorisé pour que le
    // désenregistrement au ramassage vise la bonne couche même si le héros a
    // changé d étage entre-temps. Chantier ②, sous-étape 2d.
    private GridLayer _layer;
    private bool _registered = false;

    public void Initialize(ItemData data, int quantity, bool isFixed = false)
    {
        _fixed = isFixed;
        _itemData = data;
        _quantity = quantity;
        _startPos = transform.position;
        _sr = GetComponent<SpriteRenderer>();

        // rendre le collider invisible a l EventSystem ───
        // isTrigger = true → Physics2DRaycaster l ignore (les clics passent
        // a travers vers l EnemyInstance en dessous).
        // OverlapCircleAll le detecte toujours → TryCollect fonctionne.

        var col = GetComponent<Collider2D>();
        if (col != null) col.isTrigger = true;
        // ─── fin v13 FIX ───

        // Coordonnées de grille + enregistrement dans le registre d occupation.
        //
        // Il y avait ici un repli « sinon, lire GridManager et diviser à la main »
        // que la phase 2c a rendu inatteignable en remplaçant mécaniquement
        // GridManager.Instance par ActiveGrid.Current : les deux branches
        // testaient alors la même référence. Branche morte supprimée en 2d.
        var grid = ActiveGrid.Current;
        if (grid != null)
        {
            var gp = grid.WorldToGrid(transform.position);
            _gridX = gp.x;
            _gridY = gp.y;
            _layer = ActiveGrid.Layer;
            CellOccupancy.RegisterGroundItem(_layer, _gridX, _gridY);
            _registered = true;
        }

        if (!_fixed) StartCoroutine(BobRoutine()); // item fixe = pas de flottement
    }

    /// <summary>Relance le bob quand l'objet est réactivé (retour de indoor).</summary>
    private void OnEnable()
    {
        if (_startPos != Vector3.zero) // déjà initialisé
        {
            _startPos = new Vector3(transform.position.x, _startPos.y, transform.position.z);
            if (!_fixed) StartCoroutine(BobRoutine());
        }
    }

    private void OnDisable()
    {
        StopAllCoroutines();
    }

    // -------------------------------------------------------------------------
    // Clic -> ramassage
    // -------------------------------------------------------------------------

    // Desactive - la collecte est geree par HeroController.CheckInteraction
    // public void OnPointerClick(PointerEventData eventData)
    private void OnPointerClick_DISABLED(PointerEventData eventData)
    {
        // Protection stricte : ignore tout si deja collecte
        if (_collected) return;
        if (eventData.button != PointerEventData.InputButton.Left) return;

        Collect();
    }

    /// <summary>Cache l objet immediatement, supprime apres animation</summary>
    public void HideImmediate()
    {
        StopAllCoroutines();
        if (_sr != null) _sr.enabled = false;
        var col = GetComponent<Collider2D>();
        if (col != null) col.enabled = false;
    }

    public void Collect()
    {
        if (_collected) return;
        _collected = true;
        // Se désenregistrer du registre d occupation, sur le calque où l objet
        // s était enregistré (voir World/CellOccupancy.cs).
        if (_registered) CellOccupancy.UnregisterGroundItem(_layer, _gridX, _gridY);
        HideImmediate();

        // Desactive immediatement le collider ET le composant IPointerClick
        var col = GetComponent<Collider2D>();
        if (col != null) col.enabled = false;

        // Ajoute a l'inventaire MAINTENANT (une seule fois, ici)
        bool added = true; // AddItem gere par HeroController.CheckInteraction
        if (!added) return;

        // Publie l'event pour l'animation UI uniquement (pas d'ajout dans InventoryUI)
        EventBus.Publish(new OnItemPickedUp
        {
            ItemID = _itemData.itemID,
            Quantity = _quantity,
            WorldPos = _startPos
        });

        StopAllCoroutines();
        StartCoroutine(FlyAnimation());
    }

    // -------------------------------------------------------------------------
    // Animation bob
    // -------------------------------------------------------------------------

    private IEnumerator BobRoutine()
    {
        float t = Random.Range(0f, Mathf.PI * 2f);
        while (!_collected)
        {
            t += Time.deltaTime * _bobSpeed;
            transform.position = _startPos
                + new Vector3(0f, Mathf.Sin(t) * _bobAmplitude, 0f);
            yield return null;
        }
    }

    // -------------------------------------------------------------------------
    // Animation vol (visuel uniquement, l'ajout est deja fait)
    // -------------------------------------------------------------------------

    private IEnumerator FlyAnimation()
    {
        Vector3 startPos = transform.position;
        float duration = 0.3f;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = elapsed / duration;

            transform.position = Vector3.Lerp(startPos, startPos + Vector3.up * 1.5f, t);
            transform.localScale = Vector3.one * Mathf.Lerp(0.6f, 0f, t);
            yield return null;
        }

        Destroy(gameObject);
    }
}
