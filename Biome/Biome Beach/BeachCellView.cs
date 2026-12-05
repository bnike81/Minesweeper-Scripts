using UnityEngine;

/// <summary>
/// BeachCellView — case du biome Plage.
/// Hérite de CellViewBase (OnPointerClick, Refresh, ICellView inclus).
/// Même architecture que ForestCellView.
/// </summary>
public class BeachCellView : CellViewBase, ITreeLayer
{
    [Header("=== Sol Plage ===")]
    [SerializeField] private Sprite _beachGroundHidden;
    [SerializeField] private Sprite _beachGroundRevealed;

    [Header("=== Palmiers ===")]
    [SerializeField] private SpriteRenderer _treeLayerRenderer;
    public SpriteRenderer TreeLayerRenderer => _treeLayerRenderer;
    [SerializeField] private Sprite _palmTrunkSprite;
    [SerializeField] private Sprite _palmCanopySprite;
    [SerializeField] private Sprite _palmCimeSprite;
    [SerializeField] private Sprite _palmBuissonSprite;

    [Header("=== Canopée Transition ===")]
    [SerializeField] private Sprite _palmCanopyConnectTreeAbove;
    [SerializeField] private Sprite _palmCanopyConnectTreeBelow;

    [Header("=== Spéciaux ===")]
    [SerializeField] private Sprite _trapSprite;

    private ForestCellView.TreeLayerType _treeLayer = ForestCellView.TreeLayerType.Canopy;
    private EnemyInstance _enemyInstance;
    private bool _isCanopyTransition;
    private bool _canopyTransitionAbove;

    // =========================================================================
    // Init — même pattern que ForestCellView
    // =========================================================================

    public override void Initialize(Cell cell)
    {
        if (_beachGroundHidden != null) _hiddenGroundSprite = _beachGroundHidden;
        if (_beachGroundRevealed != null) _groundRevealedSprite = _beachGroundRevealed;
        base.Initialize(cell);
    }

    public void SetTreeLayer(ForestCellView.TreeLayerType layer)
    {
        if (_treeLayer == layer) return;
        _treeLayer = layer;
        if (_cell != null && _cell.State == CellState.Hidden) RefreshTreeLayer();
    }

    public void SetCanopyTransition(bool isTransition, bool isAbove)
    {
        _isCanopyTransition = isTransition;
        _canopyTransitionAbove = isAbove;
        if (_cell != null && _cell.State == CellState.Hidden) RefreshTreeLayer();
    }

    // =========================================================================
    // HIDDEN — sol sable sombre + palmier selon tree layer
    // =========================================================================

    protected override void ShowHidden()
    {
        if (_cell != null && (_cell.IsMountainReserved || _cell.IsCoastWater))
        {
            SetBg(null); HideTreeLayer(); HideIcon(); HideNumber(); return;
        }
        SetBg(_hiddenGroundSprite);
        HideIcon();
        HideNumber();
        RefreshTreeLayer();
    }

    // =========================================================================
    // FLAGGED
    // =========================================================================

    protected override void ShowFlagged()
    {
        SetBg(_hiddenGroundSprite);
        HideNumber();
        SetIcon(_flagSprite);
        HideTreeLayer();
    }

    // =========================================================================
    // REVEALED — sol procédural plage + ennemis + chiffres
    // =========================================================================

    protected override void ShowRevealed()
    {
        if (_cell != null && (_cell.IsMountainReserved || _cell.IsCoastWater))
        {
            SetBg(null); HideTreeLayer(); HideIcon(); HideNumber(); return;
        }

        HideTreeLayer();

        // Sol procédural plage
        var gvs = GroundVariantSystem.Instance;
        var ground = (gvs != null)
            ? gvs.GetBeachGroundSprite(_cell.X, _cell.Y) ?? _groundRevealedSprite
            : _groundRevealedSprite;
        SetBg(ground);

        switch (_cell.Content)
        {
            case CellContent.Empty:
                HideIcon();
                HideNumber();
                break;

            case CellContent.Number:
                HideIcon();
                ShowNumber(_cell.AdjacentDangerCount);
                break;

            case CellContent.Trap:
                HideNumber();
                SetIcon(_trapSprite);
                break;

            default:
                HideNumber();
                HideIcon();
                SpawnEnemyInstance(_cell.Enemy);   // 6f : Enemy, pas Content
                break;
        }
    }

    // =========================================================================
    // ENEMY SPAWN — identique à ForestCellView
    // =========================================================================

    /// <summary>
    /// Copie fidele de ForestCellView.SpawnEnemyInstance — y compris les deux
    /// corrections de la 6f : la reference peut etre perimee (Destroy est differe,
    /// et un ennemi peut avoir roame), et l identifiant de la case doit suivre
    /// jusqu a Initialize. Voir ForestCellView pour le raisonnement complet.
    /// </summary>
    private void SpawnEnemyInstance(EnemyRef enemyRef)
    {
        if (_enemyInstance != null)
        {
            if (!_enemyInstance.IsDespawned) return;   // 6g : vivant = ne rien faire
            _enemyInstance = null;
        }

        // Anti-doublon : ne pas créer d ennemi si un ennemi vivant occupe déjà
        // cette case. En arène, SyncEnemyContents re-marque la case d un ennemi qui
        // vient de s y déplacer (ou en attente de destruction lors d un changement
        // de stage/config) puis rafraîchit les vues ; sans cette garde, ShowRevealed
        // ferait apparaître un clone. En aventure, la garde ne change rien.
        //
        // 6g2 : arbitre unique, cf. ForestCellView.
        if (_cell != null && EnemyInstance.AliveAt(_cell.X, _cell.Y, GridLayer.Surface) != null) return;   // 6h1

        var data = EnemyStats.DataOf(enemyRef);   // 6f : identifiant d abord

        GameObject go;
        if (data != null && data.prefab != null)
        {
            go = Instantiate(data.prefab, null);
            go.transform.position = transform.position + new Vector3(0f, 0f, -0.15f);
        }
        else
        {
            go = new GameObject("E");
            go.transform.position = transform.position + new Vector3(0f, 0f, -0.15f);
            var sr2 = go.AddComponent<SpriteRenderer>();
            sr2.sortingLayerName = "CellContent";
            sr2.sortingOrder = 7;
            var col2 = go.AddComponent<BoxCollider2D>();
            col2.size = Vector2.one * 0.9f;
        }

        _enemyInstance = go.GetComponent<EnemyInstance>();
        if (_enemyInstance == null) _enemyInstance = go.AddComponent<EnemyInstance>();
        _enemyInstance.Initialize(enemyRef, _cell.X, _cell.Y, GridLayer.Surface);   // 6f : l identifiant suit
    }

    // =========================================================================
    // TREE LAYER — palmiers avec transition canopée
    // =========================================================================

    private void RefreshTreeLayer()
    {
        if (_treeLayerRenderer == null) return;
        if (_cell?.Biome == BiomeType.Beach)
        {
            _treeLayerRenderer.enabled = true;
            if (_isCanopyTransition && _treeLayer == ForestCellView.TreeLayerType.Canopy)
            {
                _treeLayerRenderer.sprite = _canopyTransitionAbove
                    ? _palmCanopyConnectTreeAbove
                    : _palmCanopyConnectTreeBelow;
            }
            else
            {
                _treeLayerRenderer.sprite = GetPalmSprite(_treeLayer);
            }
        }
        else
            HideTreeLayer();
    }

    private void HideTreeLayer()
    {
        if (_treeLayerRenderer != null) _treeLayerRenderer.enabled = false;
    }

    private Sprite GetPalmSprite(ForestCellView.TreeLayerType t) => t switch
    {
        ForestCellView.TreeLayerType.Trunk => _palmTrunkSprite,
        ForestCellView.TreeLayerType.Canopy => _palmCanopySprite,
        ForestCellView.TreeLayerType.Cime => _palmCimeSprite,
        ForestCellView.TreeLayerType.Buisson => _palmBuissonSprite,
        _ => null
    };

    public Sprite GetCanopyConnectAbove() => _palmCanopyConnectTreeAbove;
    public Sprite GetCanopyConnectBelow() => _palmCanopyConnectTreeBelow;
}
