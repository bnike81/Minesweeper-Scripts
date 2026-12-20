using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// UndergroundCellView — Vue complète d'une case de grotte.
///
/// Gère : sprites sol/mur, nombres adjacents, spawn ennemis,
///        drapeaux, portail sortie, révélation cascade.
///
/// Crée dynamiquement les SpriteRenderers enfants nécessaires
/// (pas besoin de prefab — tout est configuré par code).
///
/// PORTAILS (nouvelle logique) :
///   Les cases portail sont des MURS qui portent le sprite bordBasCave.
///   _isEntryPortal et _isExitPortal sont détectés via CaveAutoTiler,
///   qui est la source de vérité unique pour ces positions.
///   Plus de référence à UndergroundGrid.IsExitPortal().
/// </summary>
public class UndergroundCellView : MonoBehaviour, IPointerClickHandler
{
    // ── Renderers (créés dynamiquement) ───────────────────────────────────────
    private SpriteRenderer _bgRenderer;      // fond (sol/mur)
    private SpriteRenderer _numberRenderer;  // indicateur chiffre adjacent
    private SpriteRenderer _iconRenderer;    // icône contenu (ennemi/trésor/piège)

    // ── Données ───────────────────────────────────────────────────────────────
    private Cell _cell;
    private CaveSpriteSet _spriteSet;
    private CaveLayout _layout;

    /// <summary>Y grille de cette cell view — utilisé par CaveManager pour isoler les caves.</summary>
    public int GetCellY() => _cell?.Y ?? -1;
    private Sprite _autoTiledSprite;
    private Sprite _hiddenSprite;
    private bool _isFloor;
    private bool _isWallContour;
    private bool _isEntryPortal;   // case mur portail entrée (y=0)
    private bool _isExitPortal;    // case mur portail sortie (y=H-1)
    private bool _initialized;
    private EnemyInstance _enemyInstance;
    private bool _enemySpawned;    // true = ennemi déjà créé, ne PAS respawn

    // =========================================================================
    // INITIALISATION
    // =========================================================================

    public void InitializeCave(Cell cell, CaveLayout layout, CaveSpriteSet spriteSet)
    {
        _cell = cell;
        _layout = layout;
        _spriteSet = spriteSet;

        SetupRenderers();

        _isFloor = layout.IsFloor(cell.X, cell.Y);
        _isWallContour = CaveAutoTiler.IsWallContour(layout, cell.X, cell.Y);
        _autoTiledSprite = CaveAutoTiler.GetSprite(layout, cell.X, cell.Y, spriteSet);
        // Garantir un sprite fallback pour les murs de contour — évite les cases vides
        if (_autoTiledSprite == null && (_isWallContour || _isEntryPortal || _isExitPortal))
            _autoTiledSprite = spriteSet?.wallFull;
        _hiddenSprite = spriteSet?.hiddenRock ?? spriteSet?.wallFull;

        // ── Détection portails via CaveAutoTiler (source unique de vérité) ────
        _isEntryPortal = CaveAutoTiler.IsEntryPortal(layout, cell.X, cell.Y);
        _isExitPortal = CaveAutoTiler.IsExitPortal(layout, cell.X, cell.Y);

        // Murs de contour + portails → toujours révélés (toujours visibles)
        // Les roches profondes (!_isWallContour && !_isFloor) ne sont pas révélées
        // — elles n'ont pas de cell view (SpawnViews les filtre) et sont couvertes par le fog
        if (_isWallContour || _isEntryPortal || _isExitPortal)
            cell.ForceReveal();

        ApplySprite();
        _initialized = true;
    }

    private void SetupRenderers()
    {
        // Background (principal)
        _bgRenderer = GetComponent<SpriteRenderer>();
        if (_bgRenderer == null)
            _bgRenderer = gameObject.AddComponent<SpriteRenderer>();

        // Nombre (enfant)
        var numGO = new GameObject("Num");
        numGO.transform.SetParent(transform);
        numGO.transform.localPosition = new Vector3(0, 0, -0.01f);
        numGO.transform.localScale = Vector3.one;
        _numberRenderer = numGO.AddComponent<SpriteRenderer>();
        _numberRenderer.sortingLayerName = "CellContent";
        _numberRenderer.sortingOrder = _bgRenderer.sortingOrder + 2;
        _numberRenderer.enabled = false;

        // Icône contenu (enfant)
        var iconGO = new GameObject("Icon");
        iconGO.transform.SetParent(transform);
        iconGO.transform.localPosition = new Vector3(0, 0, -0.02f);
        iconGO.transform.localScale = Vector3.one;
        _iconRenderer = iconGO.AddComponent<SpriteRenderer>();
        _iconRenderer.sortingLayerName = "CellContent";
        _iconRenderer.sortingOrder = _bgRenderer.sortingOrder + 3;
        _iconRenderer.enabled = false;
    }

    // =========================================================================
    // AFFICHAGE
    // =========================================================================

    public void ApplySprite()
    {
        if (_bgRenderer == null || _cell == null) return;

        HideNumber();
        HideIcon();

        if (_cell.IsRevealed)
            ShowRevealed();
        else
            ShowHidden();
    }

    private void ShowHidden()
    {
        _bgRenderer.enabled = true;
        if (_isWallContour || _isEntryPortal || _isExitPortal)
            _bgRenderer.sprite = _autoTiledSprite ?? _hiddenSprite;
        else
            _bgRenderer.sprite = _hiddenSprite;
    }

    private void ShowRevealed()
    {
        _bgRenderer.enabled = true;
        if (!_isFloor || _isEntryPortal || _isExitPortal)
        {
            _bgRenderer.sprite = _autoTiledSprite ?? _spriteSet?.wallFull ?? _hiddenSprite;
            return;
        }

        // Sol révélé — fond procédural
        Sprite ground = null;
        var gvs = GroundVariantSystem.Instance;
        if (gvs != null && _layout != null)
            ground = gvs.GetCaveGroundSprite(_cell.X, _cell.Y, _layout.Width, _layout.Height);
        _bgRenderer.sprite = ground ?? _spriteSet?.floor;

        // Contenu de la case
        //
        // Chantier ④ 4a : etait « contentInt >= 10 && contentInt < 20 » recopie en
        // ligne, plus un test de boss separe parce que Enemy_Boss = 99 sort de la
        // plage. Une seule definition maintenant, qui inclut le boss — d'ou la
        // disparition du « || isBoss ».
        bool isEnemy = CellContentRules.IsEnemy(_cell.Content);

        if (isEnemy && !_enemySpawned)
        {
            SpawnEnemyInstance(_cell.Enemy);
        }
        else if (_cell.Content == CellContent.Empty && _enemyInstance != null)
        {
            _enemyInstance = null; // ennemi battu — ne pas respawn
        }

        if (_cell.AdjacentDangerCount > 0 && !isEnemy)
            ShowNumber(_cell.AdjacentDangerCount);
    }

    // ── Nombres ───────────────────────────────────────────────────────────────

    private void ShowNumber(int count)
    {
        if (count <= 0 || count > 8 || _numberRenderer == null || _spriteSet == null)
        { HideNumber(); return; }

        Sprite numSprite = _spriteSet.GetNumberSprite(count);
        if (numSprite != null)
        {
            _numberRenderer.sprite = numSprite;
            _numberRenderer.enabled = true;
        }
    }

    private void HideNumber()
    {
        if (_numberRenderer != null) _numberRenderer.enabled = false;
    }

    private void HideIcon()
    {
        if (_iconRenderer != null) _iconRenderer.enabled = false;
    }

    // ── Spawn ennemi ──────────────────────────────────────────────────────────

    // Chantier ④ 4e : EnemyRef et non CellContent, pour transporter l identifiant
    // texte des ennemis qui n ont pas de valeur d enum propre. La conversion
    // implicite depuis CellContent garde les anciens appels valides.
    private void SpawnEnemyInstance(EnemyRef enemyType)
    {
        // ─── 6g2 : CETTE VUE N AVAIT AUCUNE GARDE ANTI-DOUBLON ───
        //
        // Elle ne tenait que sur le verrou _enemySpawned, qui est propre a CETTE
        // case et vaut false sur une case qui n a jamais porte d ennemi. Un ennemi
        // qui s y DEPLACE y faisait donc naitre un clone. Les vues de surface
        // avaient la garde, celle-ci non.
        // 6h1 : GridLayer.Underground — sans cette precision, un ennemi de surface
        // DESACTIVE (SceneLoader ne les detruit pas) aux memes coordonnees faisait
        // croire que la case etait occupee, et l ennemi de grotte etait refuse.
        if (_cell != null && EnemyInstance.AliveAt(_cell.X, _cell.Y, GridLayer.Underground) != null) return;

        var db = EnemyDatabase.Instance;
        var data = EnemyStats.DataOf(enemyType);   // 4e : identifiant d abord
        if (data?.prefab == null) return;

        var ug = UndergroundGrid.Instance;
        if (ug == null) return;

        Vector3 worldPos = ug.GridToWorld(_cell.X, _cell.Y);
        var go = Object.Instantiate(data.prefab, worldPos, Quaternion.identity);

        // Parent dans CaveSpawner.EnemiesContainer si disponible, SINON sous la
        // racine du contenu souterrain.
        //
        // Le repli compte : un ennemi de grotte non parenté sous le sous-sol est un
        // objet libre, que la bascule de visibilité des zones ne gère pas. Il
        // restait actif à la sortie et s affichait en SURFACE — avec sa perception
        // qui continuait de tourner, donc ses indicateurs « ! » et « ? ». Parenté
        // sous le sous-sol, il est montré et masqué avec lui sans que personne ait
        // à y penser.
        var cm = CaveManager.Instance;
        if (cm != null)
        {
            var spawner = cm.GetSpawner(cm.ActiveCaveIndex);
            if (spawner != null)
            {
                spawner.EnsureContainers();
                go.transform.SetParent(spawner.EnemiesContainer);
            }
            else
            {
                go.transform.SetParent(cm.UndergroundContentRoot, true);
            }
        }

        Sprite prefabSprite = data.prefab.GetComponent<SpriteRenderer>()?.sprite;

        var enemy = go.GetComponent<EnemyInstance>();
        if (enemy != null)
            enemy.Initialize(enemyType, _cell.X, _cell.Y, GridLayer.Underground);   // 6h1

        var sr = go.GetComponent<SpriteRenderer>()
              ?? go.GetComponentInChildren<SpriteRenderer>();
        if (sr != null)
        {
            sr.sortingLayerName = "CellContent";
            sr.sortingOrder = 5;
            sr.enabled = true;
            if (prefabSprite != null) sr.sprite = prefabSprite;
        }

        _enemySpawned = true;

        string spName = (sr != null && sr.sprite != null) ? sr.sprite.name : "NULL";
        Debug.Log($"[UCV] Ennemi spawné : {enemyType} ({_cell.X},{_cell.Y}) " +
                  $"cave={cm?.ActiveCaveIndex ?? -1}");
    }

    // =========================================================================
    // CLIC
    // =========================================================================

    public void OnPointerClick(PointerEventData eventData)
    {
        if (HeroState.HeroIsDead) return;   // 6k1c : un mort ne reagit a rien
        if (_cell == null || !_initialized) return;
        if (eventData.button != PointerEventData.InputButton.Left) return;

        // ── Portail (entree OU sortie) → sortir de la grotte ─────────────────
        // Les deux portails sont bidirectionnels — on peut sortir par les deux.
        // CaveManager.ExitCave determine quel portail surface correspond.
        if (_isExitPortal || _isEntryPortal)
        {
            // A (portails) : marcher jusqu'au portail PUIS remonter (au lieu de transiter au clic).
            HeroController.Instance?.ApproachThenExitCave(_cell.X, _cell.Y);
            return;
        }

        // ── v13 ETAPE 1 : tout le reste est delegue a HeroController.Update ──
        //
        // On ne fait PLUS :
        //   - RevealCell direct (causait "reveal + walk onto enemy")
        //   - MoveOnGrid direct (duplication de HeroController)
        //   - RequestFlee + MoveOnGrid (duplication)
        //   - Safe first click (deja gere par HeroController.Update)
        //
        // HeroController.Update lit la souris en raw et dispatch :
        //   - case non revelee → ApproachAndReveal (marche adjacent + reveal)
        //   - case revelee + ennemi → bloque + EnemyInstance.OnPointerClick
        //   - case revelee vide → PathfindAndMove
        //   - combat actif → RequestFlee
        //
        // Comportement identique a la surface : un seul point d entree pour
        // le dispatch clic → un seul comportement coherent.
    }

    // ── Force sprite après 1 frame (après Awake/Start de EnemyAnimator) ──────

    private System.Collections.IEnumerator ForceSpriteLate(GameObject go, Sprite sprite)
    {
        yield return null;
        if (go == null) yield break;
        var sr = go.GetComponent<SpriteRenderer>()
              ?? go.GetComponentInChildren<SpriteRenderer>();
        if (sr != null && sprite != null)
        {
            sr.sprite = sprite;
            sr.enabled = true;
        }
    }

    // =========================================================================
    // TOOLTIP PORTAIL
    // =========================================================================

    private void OnMouseEnter()
    {
        if (_isExitPortal && CaveManager.Instance?.IsInCave == true)
            TooltipUI.Show("Sortir de la grotte");
        else if (_isEntryPortal)
            TooltipUI.Show("Entrer dans la grotte");
    }

    private void OnMouseExit()
    {
        if (_isExitPortal || _isEntryPortal) TooltipUI.Hide();
    }

    // =========================================================================
    // REFRESH GLOBAL
    // =========================================================================

    public void Refresh()
    {
        if (!_initialized || _layout == null || _spriteSet == null) return;
        _isFloor = _layout.IsFloor(_cell.X, _cell.Y);
        _isWallContour = CaveAutoTiler.IsWallContour(_layout, _cell.X, _cell.Y);
        _autoTiledSprite = CaveAutoTiler.GetSprite(_layout, _cell.X, _cell.Y, _spriteSet);
        if (_autoTiledSprite == null && (_isWallContour || _isEntryPortal || _isExitPortal))
            _autoTiledSprite = _spriteSet?.wallFull;
        ApplySprite();
    }

    /// <summary>
    /// Rafraîchit uniquement les cases sol — chiffres et contenu.
    /// Ne recalcule PAS les bitmasks des murs.
    /// Utilisé après révélation et mort d'ennemi.
    /// </summary>
    public static void RefreshFloorNumbers()
    {
        foreach (var view in FindObjectsOfType<UndergroundCellView>())
            if (view._isFloor) view.ApplySprite();
    }

    public static void RefreshAllViews()
    {
        foreach (var view in FindObjectsOfType<UndergroundCellView>())
            view.Refresh();
    }

    /// <summary>
    /// Oublie, sur toutes les vues de grotte, le souvenir d avoir deja cree un
    /// ennemi. A appeler APRES avoir reecrit les cases et AVANT de rafraichir.
    ///
    /// ─── POURQUOI C EST INDISPENSABLE A LA RESTAURATION (chantier ⑥ 6h2) ───
    ///
    /// _enemySpawned est un verrou A SENS UNIQUE : une fois pose, la vue ne recreera
    /// plus jamais d ennemi sur sa case. C est voulu en jeu — un ennemi tue ne doit
    /// pas repousser — mais c est exactement le piege de WorldObject._revealed, que
    /// la 6c a du defaire pour les memes raisons : une restauration remet la case
    /// dans un etat anterieur, et le verrou, lui, ne revient pas en arriere.
    ///
    /// Sans cet oubli, charger une sauvegarde faite avant de tuer un ennemi de grotte
    /// rendrait sa case a nouveau « ennemi » dans la donnee, infranchissable, et
    /// personne dessus. C est le bug que la 6e a connu en surface.
    ///
    /// Le verrou n est PAS retire pour toujours : chaque vue se repose son propre
    /// verrou des qu elle recree son ennemi, un rafraichissement plus tard.
    /// </summary>
    public static int ReleaseEnemyLatches()
    {
        int n = 0;
        foreach (var view in FindObjectsOfType<UndergroundCellView>())
        {
            if (!view._enemySpawned) continue;
            view._enemySpawned = false;
            n++;
        }
        return n;
    }
}
