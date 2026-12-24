using UnityEngine;

/// <summary>
/// FirCellView — case du biome Forêt de Sapin (îlot sapin).
/// Hérite de CellViewBase (OnPointerClick, Refresh, ICellView inclus).
/// Clone de BeachCellView : même architecture, sprites sapin + sol via GroundVariantSystem.
/// </summary>
public class FirCellView : CellViewBase, ITreeLayer
{
    [Header("=== Sol Sapin (caché / fallback révélé) ===")]
    [SerializeField] private Sprite _firGroundHidden;
    [SerializeField] private Sprite _firGroundRevealed;

    [Header("=== Sapins ===")]
    [SerializeField] private SpriteRenderer _treeLayerRenderer;
    public SpriteRenderer TreeLayerRenderer => _treeLayerRenderer;
    [SerializeField] private Sprite _firTrunkSprite;
    [SerializeField] private Sprite _firCanopySprite;
    [SerializeField] private Sprite _firCimeSprite;
    [SerializeField] private Sprite _firBuissonSprite;

    [Header("=== Canopée Transition ===")]
    [SerializeField] private Sprite _firCanopyConnectTreeAbove;
    [SerializeField] private Sprite _firCanopyConnectTreeBelow;

    [Header("=== Spéciaux ===")]
    [SerializeField] private Sprite _trapSprite;

    private ForestCellView.TreeLayerType _treeLayer = ForestCellView.TreeLayerType.Canopy;
    private EnemyInstance _enemyInstance;
    private bool _isCanopyTransition;
    private bool _canopyTransitionAbove;

    // =========================================================================
    // Init — même pattern que BeachCellView
    // =========================================================================

    public override void Initialize(Cell cell)
    {
        if (_firGroundHidden != null) _hiddenGroundSprite = _firGroundHidden;
        if (_firGroundRevealed != null) _groundRevealedSprite = _firGroundRevealed;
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
    // HIDDEN — sol sombre + sapin selon tree layer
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
    // REVEALED — sol procédural sapin + ennemis + chiffres
    // =========================================================================

    protected override void ShowRevealed()
    {
        if (_cell != null && (_cell.IsMountainReserved || _cell.IsCoastWater))
        {
            SetBg(null); HideTreeLayer(); HideIcon(); HideNumber(); return;
        }

        HideTreeLayer();

        // Sol procédural sapin (gradient distance aux sapins)
        var gvs = GroundVariantSystem.Instance;
        var ground = (gvs != null)
            ? gvs.GetFirGroundSprite(_cell.X, _cell.Y) ?? _groundRevealedSprite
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
                SpawnEnemyInstance(_cell.Enemy);
                break;
        }
    }

    // =========================================================================
    // ENEMY SPAWN — identique à BeachCellView / ForestCellView
    // =========================================================================

    private void SpawnEnemyInstance(EnemyRef enemyRef)
    {
        if (_enemyInstance != null)
        {
            if (!_enemyInstance.IsDespawned) return;
            _enemyInstance = null;
        }

        if (_cell != null && EnemyInstance.AliveAt(_cell.X, _cell.Y, GridLayer.Surface) != null) return;

        var data = EnemyStats.DataOf(enemyRef);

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
        _enemyInstance.Initialize(enemyRef, _cell.X, _cell.Y, GridLayer.Surface);
    }

    // =========================================================================
    // TREE LAYER — sapins avec transition canopée
    // =========================================================================

    private void RefreshTreeLayer()
    {
        if (_treeLayerRenderer == null) return;
        if (_cell?.Biome == BiomeType.FirForest)
        {
            _treeLayerRenderer.enabled = true;
            if (_isCanopyTransition && _treeLayer == ForestCellView.TreeLayerType.Canopy)
            {
                _treeLayerRenderer.sprite = _canopyTransitionAbove
                    ? _firCanopyConnectTreeAbove
                    : _firCanopyConnectTreeBelow;
            }
            else
            {
                _treeLayerRenderer.sprite = GetFirSprite(_treeLayer);
            }
        }
        else
            HideTreeLayer();
    }

    private void HideTreeLayer()
    {
        if (_treeLayerRenderer != null) _treeLayerRenderer.enabled = false;
    }

    private Sprite GetFirSprite(ForestCellView.TreeLayerType t) => t switch
    {
        ForestCellView.TreeLayerType.Trunk => _firTrunkSprite,
        ForestCellView.TreeLayerType.Canopy => _firCanopySprite,
        ForestCellView.TreeLayerType.Cime => _firCimeSprite,
        ForestCellView.TreeLayerType.Buisson => _firBuissonSprite,
        _ => null
    };

    public Sprite GetCanopyConnectAbove() => _firCanopyConnectTreeAbove;
    public Sprite GetCanopyConnectBelow() => _firCanopyConnectTreeBelow;
}
