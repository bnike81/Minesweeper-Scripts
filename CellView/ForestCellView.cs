using UnityEngine;

/// <summary>
/// ForestCellView — case du biome Forêt.
/// Gère : sol procédural, arbres, chiffres, flag, spawn ennemis.
/// </summary>
public class ForestCellView : CellViewBase, ITreeLayer
{
    [Header("=== Sol Forêt ===")]
    [SerializeField] private Sprite _forestGroundHidden;
    [SerializeField] private Sprite _forestGroundRevealed;

    [Header("=== Arbres ===")]
    [SerializeField] private SpriteRenderer _treeLayerRenderer;
    public SpriteRenderer TreeLayerRenderer => _treeLayerRenderer;
    [SerializeField] private Sprite _treeTrunkSprite;
    [SerializeField] private Sprite _treeCanopySprite;
    [SerializeField] private Sprite _treeCimeSprite;
    [SerializeField] private Sprite _treeBuissonSprite;

    [Header("=== Spéciaux ===")]
    [SerializeField] private Sprite _trapSprite;
    [SerializeField] private GameObject _trapPrefab;

    [Header("=== Canopée Transition Plage ===")]
    [Tooltip("Canopée arbre connectée à palmier AU-DESSUS")]
    [SerializeField] private Sprite _treeCanopyConnectPalmAbove;
    [Tooltip("Canopée arbre connectée à palmier EN-DESSOUS")]
    [SerializeField] private Sprite _treeCanopyConnectPalmBelow;
    public enum TreeLayerType { Canopy, Trunk, Cime, Buisson }
    private TreeLayerType _treeLayer = TreeLayerType.Canopy;
    private EnemyInstance _enemyInstance;

    // =========================================================================
    // Init
    // =========================================================================

    public override void Initialize(Cell cell)
    {
        if (_forestGroundHidden != null) _hiddenGroundSprite = _forestGroundHidden;
        if (_forestGroundRevealed != null) _groundRevealedSprite = _forestGroundRevealed;
        base.Initialize(cell);
    }

    public void SetTreeLayer(TreeLayerType layer)
    {
        if (_treeLayer == layer) return;
        _treeLayer = layer;
        if (_cell?.State == CellState.Hidden) RefreshTreeLayer();
    }
    private bool _isCanopyTransition;
    private bool _canopyTransitionAbove;

    public void SetCanopyTransition(bool isTransition, bool isAbove)
    {
        _isCanopyTransition = isTransition;
        _canopyTransitionAbove = isAbove;
        if (_cell != null && _cell.State == CellState.Hidden)
            RefreshTreeLayer();
    }

    // =========================================================================
    // États
    // =========================================================================

    protected override void ShowHidden()
    {
        // Plateau montagne → rien
        if (_cell != null && (_cell.IsMountainReserved || _cell.IsCoastWater))
        {
            SetBg(null);
            HideTreeLayer();
            HideIcon();
            HideNumber();
            return;
        }
        SetBg(_hiddenGroundSprite);
        HideIcon();
        HideNumber();
        RefreshTreeLayer();
    }


    protected override void ShowFlagged()
    {
        SetBg(_hiddenGroundSprite);
        HideNumber();
        SetIcon(_flagSprite);
        HideTreeLayer();
    }

    protected override void ShowRevealed()

    {
        if (_cell != null && (_cell.IsMountainReserved || _cell.IsCoastWater))
        {
            SetBg(null);
            HideTreeLayer();
            HideIcon();
            HideNumber();
            return;
        }

        HideTreeLayer();

        // Sol procédural
        var gvs = GroundVariantSystem.Instance;
        var ground = (gvs != null)
            ? gvs.GetGroundSprite(_cell.X, _cell.Y) ?? _groundRevealedSprite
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
    // Spawn Ennemi
    // =========================================================================

    /// <summary>
    /// Fait apparaitre l ennemi de cette case, s il n y est pas deja.
    ///
    /// ─── 6f : LE PARAMETRE EST UN EnemyRef, PLUS UN CellContent ───
    ///
    /// La signature prenait une valeur d enum, donc l IDENTIFIANT de la case etait
    /// perdu en route : l ennemi en scene naissait avec un identifiant null quelle
    /// que soit sa case. Inoffensif tant que tous les ennemis avaient une valeur
    /// d enum — et c est tout l objet du chantier ④ que ce ne soit plus vrai.
    ///
    /// La conversion depuis CellContent reste implicite, donc tout appel ecrit
    /// avant continue de compiler.
    /// </summary>
    private void SpawnEnemyInstance(EnemyRef enemyRef)
    {
        // ─── 6f, CORRIGE EN 6g : UNE REFERENCE PEUT ETRE PERIMEE ───
        //
        // « J ai deja un ennemi » etait teste par « != null ». C est faux quand
        // l objet vient d etre detruit : Unity differe Destroy a la fin de l image,
        // donc la reference n est pas encore nulle, la vue refusait de recreer, et
        // la case restait reclamee par la donnee sans personne dessus. C est le bug
        // du chargement de sauvegarde.
        //
        // La 6f relachait AUSSI la reference quand l ennemi n etait plus sur cette
        // case. C etait une erreur : un ennemi qui s est deplace existe toujours, et
        // le recreer ici en fait un CLONE — c est ce qui est arrive en combat, ou un
        // ennemi reapparaissait sur sa case de revelation. Un ennemi vivant, meme
        // parti ailleurs, est donc une raison de ne rien faire, comme avant la 6f.
        //
        // Seule une reference DEPEUPLEE est relachee.
        if (_enemyInstance != null)
        {
            if (!_enemyInstance.IsDespawned) return;
            _enemyInstance = null;
        }

        // Anti-doublon : ne pas créer d ennemi si un ennemi vivant occupe déjà
        // cette case. En arène, SyncEnemyContents re-marque la case d un ennemi qui
        // vient de s y déplacer (ou en attente de destruction lors d un changement
        // de stage/config) puis rafraîchit les vues ; sans cette garde, ShowRevealed
        // ferait apparaître un clone à chaque fois. En aventure, aucun ennemi n est
        // déjà là au premier dévoilement : la garde n y change rien.
        //
        // 6g2 : la question est posee a EnemyInstance.AliveAt, seul arbitre — ce
        // balayage existait en quatre copies qui ne disaient pas tout a fait la meme
        // chose. Les ennemis morts ET depeuples y sont ignores : un ennemi detruit
        // reste dans la liste jusqu a la fin de l image, et le compter bloquait la
        // recreation legitime au chargement d une sauvegarde.
        // 6h1 : la couche de CETTE grille, pas la couche active — cette vue peut se
        // rafraichir alors que le joueur est en grotte.
        if (_cell != null && EnemyInstance.AliveAt(_cell.X, _cell.Y, GridLayer.Surface) != null) return;

        //Debug.Log("[ForestCellView] SpawnEnemy: " + enemyRef);

        // 6f : resolution par EnemyStats — identifiant d abord, valeur d enum
        // ensuite — et non plus par la seule valeur d enum.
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
        _enemyInstance.Initialize(enemyRef, _cell.X, _cell.Y, GridLayer.Surface);   // 6f : l identifiant suit
    }

    // =========================================================================
    // Arbres
    // =========================================================================

    private void RefreshTreeLayer()
    {
        if (_treeLayerRenderer == null) return;
        if (_cell?.Biome == BiomeType.Forest)
        {
            _treeLayerRenderer.enabled = true;
            // Transition canopée forêt → plage
            if (_isCanopyTransition && _treeLayer == TreeLayerType.Canopy)
            {
                _treeLayerRenderer.sprite = _canopyTransitionAbove
                    ? _treeCanopyConnectPalmAbove
                    : _treeCanopyConnectPalmBelow;
            }
            else
            {
                _treeLayerRenderer.sprite = GetTreeSprite(_treeLayer);
            }
        }
        else
        {
            _treeLayerRenderer.enabled = false;
        }
    }

    private void HideTreeLayer()
    {
        if (_treeLayerRenderer != null)
            _treeLayerRenderer.enabled = false;
    }

    private Sprite GetTreeSprite(TreeLayerType t) => t switch
    {
        TreeLayerType.Trunk => _treeTrunkSprite,
        TreeLayerType.Canopy => _treeCanopySprite,
        TreeLayerType.Cime => _treeCimeSprite,
        TreeLayerType.Buisson => _treeBuissonSprite,
        _ => null
    };
    /// <summary>Canopée arbre connectée à un palmier au-dessus.</summary>
    public Sprite GetCanopyConnectAbove() => _treeCanopyConnectPalmAbove;
    /// <summary>Canopée arbre connectée à un palmier en-dessous.</summary>
    public Sprite GetCanopyConnectBelow() => _treeCanopyConnectPalmBelow;
}
