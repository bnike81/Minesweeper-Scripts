using UnityEngine;
using UnityEngine.EventSystems;
using TMPro;

/// <summary>
/// CellView — Rendu visuel d'une case.
/// Gère : 4 types d'arbres forêt, chiffres en sprites, icônes ennemis/trésors.
/// </summary>
[RequireComponent(typeof(SpriteRenderer))]
public class CellView : MonoBehaviour, IPointerClickHandler, ICellView
{
    // ─── Composants ───────────────────────────────────────────────────────────
    [Header("═══ Composants ═══")]
    [Tooltip("SpriteRenderer fond de case — glisse le ROOT Cell_Prefab ici")]
    [SerializeField] private SpriteRenderer _bgRenderer;

    [Tooltip("SpriteRenderer couche arbre — glisse l'enfant TreeLayer ici")]
    [SerializeField] private SpriteRenderer _treeLayerRenderer;

    [Tooltip("SpriteRenderer icône ennemi/trésor/flag — glisse l'enfant Icon ici")]
    [SerializeField] private SpriteRenderer _iconRenderer;

    [Tooltip("SpriteRenderer chiffre adjacence — glisse l'enfant NumberSprite ici")]
    [SerializeField] private SpriteRenderer _numberRenderer;

    // ─── Sprites Sol ──────────────────────────────────────────────────────────
    [Header("═══ Sprites — Sol ═══")]
    [Tooltip("Sol herbe découvert (case révélée vide ou chiffre)")]
    [SerializeField] private Sprite _groundRevealedSprite;

    [Tooltip("Sol sombre sous les arbres (case cachée forêt)")]
    [SerializeField] private Sprite _hiddenGroundSprite;

    [Tooltip("Drapeau")]
    [SerializeField] private Sprite _flagSprite;

    // ─── Sprites Arbres ───────────────────────────────────────────────────────
    [Header("═══ Sprites — Arbres Forêt ═══")]
    [Tooltip("TRONC — case cachée, case en dessous révélée, canopée au-dessus")]
    [SerializeField] private Sprite _treeTrunkSprite;

    [Tooltip("CANOPÉE — case cachée standard, tronc en dessous, autre canopée au-dessus")]
    [SerializeField] private Sprite _treeCanopySprite;

    [Tooltip("CIME — canopée du sommet (case au-dessus = révélée ou bord de grille)")]
    [SerializeField] private Sprite _treeCimeSprite;

    [Tooltip("BUISSON — tronc isolé (case en dessous ET au-dessus révélées)")]
    [SerializeField] private Sprite _treeBuissonSprite;

    // ─── Sprites Palmiers Plage ───────────────────────────────────────────
    [Header("═══ Sprites — Palmiers Plage ═══")]
    [Tooltip("TRONC PALMIER — case cachée, case en dessous révélée")]
    [SerializeField] private Sprite _palmTrunkSprite;

    [Tooltip("CANOPÉE PALMIER — case cachée standard")]
    [SerializeField] private Sprite _palmCanopySprite;

    [Tooltip("CIME PALMIER — sommet du palmier")]
    [SerializeField] private Sprite _palmCimeSprite;

    [Tooltip("BUISSON PALMIER — buisson palmier (1 case)")]
    [SerializeField] private Sprite _palmBushSprite;

    // ─── Sprites Chiffres ─────────────────────────────────────────────────────
    [Header("═══ Sprites — Chiffres Adjacence ═══")]
    [Tooltip("Sprite du chiffre 1 (sans fond, par-dessus le biome)")]
    [SerializeField] private Sprite _number1Sprite;
    [SerializeField] private Sprite _number2Sprite;
    [SerializeField] private Sprite _number3Sprite;
    [SerializeField] private Sprite _number4Sprite;
    [SerializeField] private Sprite _number5Sprite;
    [SerializeField] private Sprite _number6Sprite;
    [SerializeField] private Sprite _number7Sprite;
    [SerializeField] private Sprite _number8Sprite;

    // ─── Sprites Ennemis ──────────────────────────────────────────────────────
    [Header("═══ Sprites — Ennemis (REPLI, chantier ④ 4c) ═══")]
    [Tooltip("REPLI SEULEMENT depuis le chantier ④ 4c. L icone de case vient " +
             "maintenant d EnemyData.gridIcon, qui fait autorite ; ces champs ne " +
             "servent plus que si gridIcon est vide pour cet ennemi, et la console " +
             "le signale alors une fois.\n\n" +
             "Ils ne couvrent que 6 des 11 ennemis — Crabe, Araignee, Chauve-souris " +
             "et les deux Gobelins n ont jamais eu d icone de case ici. Renseigne " +
             "leur gridIcon dans EnemyDatabase plutot que d ajouter un champ ici.")]
    [SerializeField] private Sprite _wolfSprite;
    [SerializeField] private Sprite _bearSprite;
    [SerializeField] private Sprite _mercenarySprite;
    [SerializeField] private Sprite _banditSprite;
    [SerializeField] private Sprite _archerSprite;
    [SerializeField] private Sprite _bossSprite;

    // ─── Sprites Trésors ──────────────────────────────────────────────────────
    [Header("═══ Sprites — Trésors ═══")]
    [SerializeField] private Sprite _campfireSprite;
    [SerializeField] private Sprite _flowerSprite;
    [SerializeField] private Sprite _chestSprite;
    [SerializeField] private Sprite _fountainSprite;
    [SerializeField] private Sprite _scrollSprite;
    [SerializeField] private Sprite _trapSprite;
    [SerializeField] private GameObject _trapPrefab;

    // ─── Animation ────────────────────────────────────────────────────────────
    [Header("═══ Animation ═══")]
    [SerializeField] private float _revealAnimDuration = 0.12f;

    [Header("═══ Debug ═══")]
    [SerializeField] private bool _showDebugOnHover = false;

    // ─── Données internes ─────────────────────────────────────────────────────
    // ICellView implementation
    public int X => _cell?.X ?? 0;
    public int Y => _cell?.Y ?? 0;
    public void Refresh()
    {
        if (!_isInitialized || _cell == null) return;
        switch (_cell.State)
        {
            case CellState.Hidden: ShowHidden(); break;
            case CellState.Flagged: ShowFlagged(); break;
            case CellState.Revealed: ShowRevealed(); break;
        }
    }
    public void Initialize(Cell cell)
    {
        _cell = cell;
        _isInitialized = true;
        Refresh();
    }

    private Cell _cell;
    private bool _isInitialized;
    private Vector3 _originalScale;

    // ─── 4 types de rendu arbre ───────────────────────────────────────────────
    public enum TreeLayerType
    {
        Trunk,      // Tronc standard : canopée au-dessus, révélé en dessous
        Canopy,     // Canopée standard : au milieu d'un arbre
        Cime,       // Sommet d'arbre : rien de caché au-dessus
        Buisson     // Isolé : révélé en dessous ET au-dessus
    }
    private TreeLayerType _treeLayer = TreeLayerType.Canopy;

    // ─── API publique pour GridManager ────────────────────────────────────────
    public void SetTreeLayer(TreeLayerType newLayer)
    {
        if (_treeLayer == newLayer) return;
        _treeLayer = newLayer;
        if (_cell != null && _cell.State == CellState.Hidden)
            ShowHidden();
    }

    // ─── Archer auto-reveal ───────────────────────────────────────────────────

    private void OnEnable()
    {
    }

    private void OnDisable()
    {
    }


    private void ShowHidden()
    {
        SetBg(_hiddenGroundSprite);
        HideIcon();
        HideNumber();

        if (_treeLayerRenderer == null) return;

        if (_cell.Biome == BiomeType.Forest)
        {
            _treeLayerRenderer.enabled = true;
            _treeLayerRenderer.sprite = GetTreeSprite(_treeLayer);
        }
        else if (_cell.Biome == BiomeType.Beach)
        {
            _treeLayerRenderer.enabled = true;
            _treeLayerRenderer.sprite = GetPalmSprite(_treeLayer);
        }
        else
        {
            _treeLayerRenderer.enabled = false;
        }
    }

    // ─── FLAGGÉ ───────────────────────────────────────────────────────────────
    private void ShowFlagged()
    {
        SetBg(_hiddenGroundSprite);
        HideTreeLayer();
        HideNumber();
        SetIcon(_flagSprite);
    }

    // ─── RÉVÉLÉ ───────────────────────────────────────────────────────────────
    // ─── Sprite de sol procédural ─────────────────────────────────────────────
    /// <summary>
    /// Retourne le sprite de sol pour cette case.
    /// Si GroundVariantSystem existe, utilise la logique procédurale.
    /// Sinon, fallback sur _groundRevealedSprite.
    /// </summary>
    private Sprite GetGroundSprite()
    {
        var gvs = GroundVariantSystem.Instance;
        if (gvs == null) return _groundRevealedSprite;

        if (_cell.Biome == BiomeType.Beach)
            return gvs.GetBeachGroundSprite(_cell.X, _cell.Y) ?? _groundRevealedSprite;

        return gvs.GetGroundSprite(_cell.X, _cell.Y) ?? _groundRevealedSprite;
    }

    private void ShowRevealed()
    {
        HideTreeLayer();

        // ─── ENNEMIS : traites AVANT le switch (chantier ④ 4a) ────────────────
        //
        // C'etait une liste de 7 « case » dans le switch ci-dessous, qui ne
        // mentionnait que Loup, Ours, Mercenaire, Bandit, Archer, Crabe et Boss.
        // Araignee, Chauve-souris, Gobelin Lance et Gobelin Masse n'y etaient PAS :
        // sur la surface, ces quatre-la tombaient dans le « default » — pas de
        // sprite, pas d'EnemyInstance. Latent aujourd'hui (seul UndergroundGrid les
        // place, et la grotte a sa propre vue), mais c'est exactement le genre
        // d'oubli qu'une liste recopiee produit.
        //
        // La question se pose maintenant a la definition unique, donc les onze
        // valeurs sont couvertes et un ennemi ajoute plus tard l'est aussi.
        if (CellContentRules.IsEnemy(_cell.Content))
        {
            SetBg(_groundRevealedSprite); HideNumber();
            SetIcon(GetEnemySprite(_cell.Enemy));
            SpawnEnemyInstance(_cell.Enemy);
            return;
        }

        switch (_cell.Content)
        {
            case CellContent.Empty:
                SetBg(GetGroundSprite()); HideIcon(); HideNumber();
                break;

            case CellContent.Number:
                // Fond biome procédural visible, chiffre sprite par-dessus
                SetBg(GetGroundSprite());
                HideIcon();
                ShowNumberSprite(_cell.AdjacentDangerCount);
                break;

            case CellContent.Treasure_Campfire:
            case CellContent.Treasure_Flower:
            case CellContent.Treasure_Chest:
            case CellContent.Treasure_Fountain:
            case CellContent.Treasure_Scroll:
                SetBg(_groundRevealedSprite); HideNumber();
                SetIcon(GetTreasureSprite(_cell.Content));
                break;

            case CellContent.Trap:
                SetBg(_groundRevealedSprite); HideNumber();
                SetIcon(_trapSprite);
                SpawnTrapInstance();
                break;

            default:
                SetBg(_groundRevealedSprite); HideIcon(); HideNumber();
                break;
        }
    }

    // ─── Affichage chiffre en sprite ──────────────────────────────────────────
    private void ShowNumberSprite(int count)
    {
        if (_numberRenderer == null) return;

        var sprite = GetNumberSprite(count);
        if (sprite != null)
        {
            _numberRenderer.enabled = true;
            _numberRenderer.sprite = sprite;
        }
        else
        {
            // Fallback : pas de sprite assigné pour ce chiffre, on cache
            _numberRenderer.enabled = false;
        }
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────
    private void SetBg(Sprite sprite)
    {
        if (_bgRenderer == null) return;
        _bgRenderer.sprite = sprite;
        var c = _bgRenderer.color; c.a = 1f;
        _bgRenderer.color = c;
    }

    private void SetIcon(Sprite sprite)
    {
        if (_iconRenderer == null) return;
        _iconRenderer.enabled = sprite != null;
        _iconRenderer.sprite = sprite;
    }

    private void HideIcon() { if (_iconRenderer != null) _iconRenderer.enabled = false; }
    private void HideNumber() { if (_numberRenderer != null) _numberRenderer.enabled = false; }
    private void HideTreeLayer() { if (_treeLayerRenderer != null) _treeLayerRenderer.enabled = false; }

    // ─── Clics ────────────────────────────────────────────────────────────────
    public void OnPointerClick(PointerEventData eventData)
    {
        if (HeroState.HeroIsDead) return;   // 6k1c : un mort ne reagit a rien
        if (_cell == null || !_isInitialized) return;
        var gm = GameManager.Instance;
        if (gm == null || !gm.IsPlaying) return;

        // Apres apparition du heros, bloquer ouverture directe des cases non revelees
        // Seul le heros peut les decouvrir (en s approchant ou en sautant)
        if (HeroController.Instance != null
            && HeroController.Instance.HasAppeared
            && !_cell.IsRevealed)
        {
            // Bloquer dans tous les cas - HeroController gere la logique
            return;
        }

        if (eventData.button == PointerEventData.InputButton.Left)
        {
            if (_cell.IsRevealed) GridManager.Instance?.TryChordClick(_cell.X, _cell.Y);
            else { GridManager.Instance?.RevealCell(_cell.X, _cell.Y); PlayRevealAnimation(); }
        }
        else if (eventData.button == PointerEventData.InputButton.Right)
        {
            GridManager.Instance?.ToggleFlag(_cell.X, _cell.Y);
        }
    }

    // ─── Animation révélation ─────────────────────────────────────────────────
    private void PlayRevealAnimation()
    {
        // Pas d'animation pendant un gros flood fill — évite 500 coroutines simultanées
        var gm = GridManager.Instance;
        if (gm != null && gm.IsPublishingBatch)
        {
            transform.localScale = _originalScale;
            return;
        }
        StopAllCoroutines();
        StartCoroutine(RevealAnimRoutine());
    }

    private System.Collections.IEnumerator RevealAnimRoutine()
    {
        float elapsed = 0f;
        Vector3 start = _originalScale * 0.75f;
        transform.localScale = start;
        while (elapsed < _revealAnimDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, elapsed / _revealAnimDuration);
            transform.localScale = Vector3.Lerp(start, _originalScale, t);
            yield return null;
        }
        transform.localScale = _originalScale;
    }

    private void OnMouseEnter()
    {
        if (_showDebugOnHover && _cell != null) { }
    }

    // ─── Lookups sprites ──────────────────────────────────────────────────────
    private Sprite GetTreeSprite(TreeLayerType t) => t switch
    {
        TreeLayerType.Trunk => _treeTrunkSprite,
        TreeLayerType.Canopy => _treeCanopySprite,
        TreeLayerType.Cime => _treeCimeSprite,
        TreeLayerType.Buisson => _treeBuissonSprite,
        _ => _treeCanopySprite
    };
    private Sprite GetPalmSprite(TreeLayerType t) => t switch
    {
        TreeLayerType.Trunk => _palmTrunkSprite,
        TreeLayerType.Canopy => _palmCanopySprite,
        TreeLayerType.Cime => _palmCimeSprite,
        TreeLayerType.Buisson => _palmBushSprite,
        _ => null
    };
    private Sprite GetNumberSprite(int n) => n switch
    {
        1 => _number1Sprite,
        2 => _number2Sprite,
        3 => _number3Sprite,
        4 => _number4Sprite,
        5 => _number5Sprite,
        6 => _number6Sprite,
        7 => _number7Sprite,
        8 => _number8Sprite,
        _ => null
    };

    // =========================================================================
    // Icone de case d un ennemi — vient des DONNEES (chantier ④ 4c)
    // =========================================================================
    //
    // ─── CE QUI A CHANGE ───
    //
    // EnemyData.gridIcon existait DEJA, avec pour description exacte « sprite
    // affiche sur la case avant que l ennemi apparaisse ». Il n etait lu par
    // PERSONNE : seul AssetPreLoader le prechargeait. Pendant ce temps, les six
    // champs serialises ci-dessous disaient la meme chose.
    //
    // L asset fait maintenant autorite ; ces six champs ne servent plus que de repli
    // quand gridIcon est vide.
    //
    // ─── CE QUE LE DOUBLON COUTAIT ───
    //
    // La table ne couvrait que six ennemis sur onze : le Crabe, l Araignee, la
    // Chauve-souris et les deux Gobelins n avaient AUCUNE icone de case en surface.
    // Le Crabe figurait meme dans la liste des « case » traites comme ennemis, sans
    // avoir de sprite ici — donc une case de crabe revelee en surface n affichait
    // rien. Il suffit maintenant de renseigner leur gridIcon, sans ligne de code.
    //
    // ─── POURQUOI GARDER LE REPLI ───
    //
    // Si un gridIcon n est pas renseigne, supprimer ces champs ferait disparaitre
    // l icone de cet ennemi. Le repli evite ca, et EnemyStats le signale en console
    // une fois par ennemi pour que tu saches quoi completer.
    private Sprite GetEnemySprite(EnemyRef c)
    {
        // 1) L asset d abord.
        var fromData = EnemyStats.GridIcon(c);
        if (fromData != null) return fromData;

        // 2) Repli : les six sprites historiques de cette vue.
        var legacy = c.Type switch
        {
            CellContent.Enemy_Wolf => _wolfSprite,
            CellContent.Enemy_Bear => _bearSprite,
            CellContent.Enemy_Mercenary => _mercenarySprite,
            CellContent.Enemy_BanditSword => _banditSprite,
            CellContent.Enemy_BanditArcher => _archerSprite,
            CellContent.Enemy_Boss => _bossSprite,
            _ => null
        };

        // Ne prevenir que si on a vraiment servi un repli : inutile de signaler un
        // ennemi qui n a ni l un ni l autre, le vide se voit a l ecran.
        if (legacy != null) EnemyStats.WarnMissingGridIcon(c);

        return legacy;
    }

    private Sprite GetTreasureSprite(CellContent c) => c switch
    {
        CellContent.Treasure_Campfire => _campfireSprite,
        CellContent.Treasure_Flower => _flowerSprite,
        CellContent.Treasure_Chest => _chestSprite,
        CellContent.Treasure_Fountain => _fountainSprite,
        CellContent.Treasure_Scroll => _scrollSprite,
        _ => null
    };
    // -------------------------------------------------------------------------
    // Spawn EnemyInstance sur la case revelee
    // -------------------------------------------------------------------------

    private EnemyInstance _enemyInstance;

    private void SpawnTrapInstance()
    {
        if (_trapPrefab == null) return;
        if (_cell == null) return;

        var gm = GridManager.Instance;
        float cs = gm?.CellStep ?? GridGeometry.CellStep;
        var pos = new UnityEngine.Vector2Int(_cell.X, _cell.Y);

        // Spawner a la RACINE (pas enfant de CellView)
        // pour que le collider soit en world space et detectable
        var go = Instantiate(_trapPrefab, null);
        var trap = go.GetComponent<TrapInstance>();
        if (trap != null)
            trap.Initialize(pos, cs);
    }

    // Chantier ④ 4e : EnemyRef et non CellContent, pour transporter l identifiant
    // texte des ennemis qui n ont pas de valeur d enum propre. La conversion
    // implicite depuis CellContent garde les anciens appels valides.
    private void SpawnEnemyInstance(EnemyRef enemyType)
    {
        // 6f, corrige en 6g : une reference peut etre perimee quand l objet vient
        // d etre detruit — Unity differe Destroy a la fin de l image — et elle
        // empechait alors la recreation. Un ennemi VIVANT, meme parti ailleurs, est
        // au contraire une raison de ne rien faire : le recreer ici en ferait un
        // clone. Voir ForestCellView pour le detail.
        if (_enemyInstance != null)
        {
            if (!_enemyInstance.IsDespawned) return;
            _enemyInstance = null;
        }

        // 6g2 : cette vue n avait AUCUNE garde anti-doublon, contrairement aux vues
        // foret et plage — elle pouvait donc creer un second ennemi sur une case
        // deja tenue. Meme arbitre unique que les autres.
        if (_cell != null && EnemyInstance.AliveAt(_cell.X, _cell.Y, GridLayer.Surface) != null) return;   // 6h1

        HideIcon();
        if (_iconRenderer != null) _iconRenderer.enabled = false;

        var data = EnemyStats.DataOf(enemyType);   // 4e : identifiant d abord

        GameObject go;

        if (data != null && data.prefab != null)
        {
            // Spawner le prefab configure avec tous ses sprites
            go = Instantiate(data.prefab, null);
            go.transform.position = transform.position + new Vector3(0f, 0f, -0.15f);
        }
        else
        {
            // Fallback : creation dynamique
            go = new GameObject("E");
            go.transform.position = transform.position + new Vector3(0f, 0f, -0.15f);

            var sr2 = go.AddComponent<SpriteRenderer>();
            sr2.sprite = GetEnemySprite(enemyType);
            sr2.sortingLayerName = "CellContent";
            sr2.sortingOrder = 7;

            var col2 = go.AddComponent<BoxCollider2D>();
            col2.size = Vector2.one * 0.9f;
        }

        _enemyInstance = go.GetComponent<EnemyInstance>();
        if (_enemyInstance == null) _enemyInstance = go.AddComponent<EnemyInstance>();
        _enemyInstance.Initialize(enemyType, _cell.X, _cell.Y, GridLayer.Surface);
    }
}
