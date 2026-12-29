using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeroInputRouter — R1e (refactor pre-alpha), derniere extraction de R1.
///
/// Routage des clics du heros, extrait de HeroController. Il possede Update() —
/// tout le dispatch du clic gauche :
///   - se debattre d'un piege ;
///   - toggle des overlays de visee / de pose (clic sur le heros) ;
///   - tir a distance (arc / javelot) ;
///   - delegation a EnemyInstance quand la cible est un ennemi ;
///   - blocage montagne / eau ;
///   - fuite de combat (rengaine avant de bouger) ;
///   - et, in fine, l'approche-revelation (_revealer) ou le deplacement (_mover).
/// Plus les helpers IsOverUI() et HasEnemyAt().
///
/// HeroController reste le COORDINATEUR : position (GridPosition), piege courant
/// (ActiveTrap), pas de grille (CellStep). Le router resout lui-meme HeroState,
/// HeroPathfinder, HeroMover, HeroRevealer, la camera et la souris.
///
/// IMPORTANT : les coroutines PathfindAndMove / ApproachAndReveal sont demarrees
/// ICI, donc portees par ce composant. HeroController.StopHeroCoroutines() coupe
/// explicitement _inputRouter (sinon une interpolation survivrait a un teleport —
/// le bug « heros disparu » a la sortie d'interieur).
///
/// A placer sur le MEME GameObject que HeroController.
/// </summary>
[RequireComponent(typeof(HeroController))]
public class HeroInputRouter : MonoBehaviour
{
    private HeroController _hero;
    private HeroMover _mover;
    private HeroRevealer _revealer;
    private HeroState _state;
    private HeroPathfinder _pf;
    private Mouse _mouse;
    private Camera _cam;

    // Buffer physique propre au router (HasEnemyAt). CheckAdjacentNPC garde le sien
    // sur HeroController.
    private static readonly Collider2D[] _physicsBuffer = new Collider2D[32];

    private void Start()
    {
        _hero = GetComponent<HeroController>();
        _mover = GetComponent<HeroMover>();
        _revealer = GetComponent<HeroRevealer>();
        _state = HeroState.Instance ?? FindObjectOfType<HeroState>();
        _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
        _mouse = Mouse.current;
        _cam = Camera.main ?? FindObjectOfType<Camera>();

        if (_hero == null) Debug.LogError("[HeroInputRouter] HeroController manquant sur le GO!");
        if (_mover == null) Debug.LogError("[HeroInputRouter] HeroMover manquant sur le GO!");
        if (_revealer == null) Debug.LogError("[HeroInputRouter] HeroRevealer manquant sur le GO!");
    }

    // =========================================================================
    // INPUT
    // =========================================================================

    private void Update()
    {
        if (_state == null || !_state.HasAppeared) return;

        // 6k1c : la barriere est ICI, tout en haut, et pas plus bas sur CanMove.
        //
        // Deux actions de cette methode sont volontairement « independantes de
        // CanMove » et passaient donc avant lui : se debattre dans un piege, et
        // le clic sur le heros qui bascule l overlay de visee ou de pose. Un
        // cadavre pouvait encore faire les deux. Tout le dispatch de clic du
        // heros s arrete donc des la premiere ligne.
        if (_state.IsDead) return;

        // 6m-2 : DORMANCE (sac de couchage / lit). Tant que le héros dort, AUCUN
        // clic ne doit agir — ni déplacement, ni reveal, ni bascule d'overlay
        // visée/pose, ni débat de piège. On réveille UNIQUEMENT en cliquant le sac
        // ou le héros (géré par SleepingBag, composant à part, donc non impacté par
        // cette barrière). Même emplacement et même logique que la mort ci-dessus :
        // on coupe tout le dispatch de clic dès la première ligne.
        //
        // Version simple : la source de vérité est RestController.IsResting — l'état
        // « dormance action-objet ». Le jour où un ennemi endormira le héros
        // (« dormant passif »), il suffira d'ajouter sa condition ici, à côté.
        if (RestController.Instance != null && RestController.Instance.IsResting) return;

        if (_mouse == null) { _mouse = Mouse.current; return; }
        if (!_mouse.leftButton.wasPressedThisFrame) return;
        if (IsOverUI()) return;

        // Piege actif - clics pour se debattre
        if (_hero.ActiveTrap != null)
        {
            bool still = _hero.ActiveTrap.OnHeroStruggle();
            if (!still)
            {
                _hero.ActiveTrap = null;
                _state.IsUILocked = false;
                _state.IsMoving = false;
                _state.IsCalculating = false;
            }
            return;
        }

        // S3 (fatigue) : si un statut bloque les actions (épuisé) et qu on n est PAS dans un piège
        // (géré juste au-dessus par le débattement), AUCUN clic gauche ne doit agir — ni bascule
        // d overlay visée/pose (plus bas, AVANT CanMove), ni déplacement/reveal. Même emplacement
        // et même forme que les barrières Mort / Dormance ci-dessus. Les consommables (à venir)
        // auront leur propre entrée et ne passeront pas par ici.
        if (StatusHolder.HeroActionsBlocked) return;

        // Clic sur le HÉROS = bascule de l'overlay. Autorisé À TOUT MOMENT (même tour ennemi,
        // indépendant de CanMove) :
        //   - catégorie Armes (arc/javelot) -> overlay de visée
        //   - catégorie Objets (déposables) -> overlay de pose
        // L'auto-désactivation au déplacement est gérée dans chaque overlay.
        var hcOverlayTgl = HeroCombat.Instance;
        if (hcOverlayTgl != null)
        {
            bool canAim = hcOverlayTgl.Category == HeroCombat.SelectionCategory.Weapons
                          && hcOverlayTgl.IsRangedEquipped;
            bool canDeploy = hcOverlayTgl.Category == HeroCombat.SelectionCategory.Objects;
            if (canAim || canDeploy)
            {
                if (_cam == null) _cam = Camera.main ?? FindObjectOfType<Camera>();
                var agTgl = ActiveGrid.Current;
                if (_cam != null && agTgl != null)
                {
                    var spTgl = _mouse.position.ReadValue();
                    var wpTgl = _cam.ScreenToWorldPoint(new Vector3(
                        spTgl.x, spTgl.y, Mathf.Abs(_cam.transform.position.z)));
                    if (agTgl.WorldToGrid(wpTgl) == _hero.GridPosition)
                    {
                        if (canDeploy) hcOverlayTgl.ToggleDeployOverlay();
                        else hcOverlayTgl.ToggleAimOverlay();
                        return;
                    }
                }
            }
        }

        if (!_state.CanMove) return;

        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) { Debug.LogError("[Hero] HeroPathfinder null!"); return; }
        }

        if (_cam == null) _cam = Camera.main ?? FindObjectOfType<Camera>();
        if (_cam == null) return;

        float camZ = Mathf.Abs(_cam.transform.position.z);
        var sp = _mouse.position.ReadValue();
        var wp = _cam.ScreenToWorldPoint(new Vector3(sp.x, sp.y, camZ));

        // ── CORRECTION 1 ─────────────────────────────────────────────────────
        // Utiliser la grille ACTIVE pour convertir les coords monde → grille.
        // En cave, ActiveGrid.Current est UndergroundGrid — sa méthode WorldToGrid
        // soustrait _worldOriginY et donne les bonnes coordonnées locales.
        // En surface, ActiveGrid.Current est GridManager — comportement identique à avant.

        var activeGrid = ActiveGrid.Current;
        if (activeGrid == null) return;

        var targetGridPos = activeGrid.WorldToGrid(wp);
        int tx = targetGridPos.x;
        int ty = targetGridPos.y;

        if (!activeGrid.IsInBounds(tx, ty))
        {
            // LOG v13
            Debug.Log($"<color=#88FFFF>[HeroClick]</color> ({tx},{ty}) hors bornes — ignore");
            return;
        }

        var target = new Vector2Int(tx, ty);
        if (target == _hero.GridPosition)
        {
            // Clic sur le héros : en arc/javelot, bascule l'overlay de visée (état mémorisé).
            // En épée, ne fait rien (comme avant).
            var hcOverlay = HeroCombat.Instance;
            if (hcOverlay != null && hcOverlay.IsRangedEquipped
                && hcOverlay.Category == HeroCombat.SelectionCategory.Weapons)
                hcOverlay.ToggleAimOverlay();
            return;
        }

        var cell = activeGrid.GetCell(tx, ty);
        bool isCave = activeGrid is UndergroundGrid;

        // LOG v13 — snapshot du clic
        bool hasEnemyPhys = HasEnemyAt(tx, ty);
        int chebyDist = Mathf.Max(Mathf.Abs(tx - _hero.GridPosition.x), Mathf.Abs(ty - _hero.GridPosition.y));
        Debug.Log($"<color=#88FFFF>[HeroClick]</color> hero={_hero.GridPosition} target=({tx},{ty}) " +
                  $"cheby={chebyDist} cell.IsRevealed={(cell?.IsRevealed ?? false)} " +
                  $"cell.IsEnemy={(cell?.IsEnemy ?? false)} HasEnemyAt={hasEnemyPhys} " +
                  $"grid={activeGrid.GetType().Name} state={TurnManager.Instance?.State}");

        // ── Dispatch unifie (bloc existant) ──
        if (isCave && activeGrid is UndergroundGrid ugCheck && !ugCheck.IsFloor(tx, ty))
        {
            Debug.Log("<color=#88FFFF>[HeroClick]</color> → mur cave, ignore");
            return;
        }

        // ── Categorie OBJETS : pose d'un objet deposable (piege a loup) ──────
        //   - case de pose valide (adjacente/losange) → pose (action gratuite, 1/tour)
        //   - case revelee praticable (non ennemi)    → deplacement normal (fin de tour)
        //   - sinon (cache / ennemi / infranchissable) → rien (pas de reveal/tir en mode objet)
        var hcCat = HeroCombat.Instance;
        if (hcCat != null && hcCat.Category == HeroCombat.SelectionCategory.Objects)
        {
            // Categorie OBJETS :
            //   - overlay AFFICHE = mode POSE : clic sur case valide -> pose (puis overlay off).
            //     TryPlaceDeployable logue la raison d'un echec via [DeployDiag].
            //   - overlay MASQUE = mode DEPLACEMENT : clic sur sol revele praticable non-ennemi
            //     -> deplacement normal (rengaine + marche), piege garde en main. Cache/ennemi -> rien.
            if (hcCat.DeployOverlayEnabled)
            {
                hcCat.TryPlaceDeployable(target, activeGrid.GridToWorld(tx, ty));
                return;
            }
            bool moveOk = cell != null && cell.IsRevealed && !cell.IsEnemy
                          && !HasEnemyAt(tx, ty)
                          && !cell.IsMountainReserved && !cell.IsCoastWater;
            if (!moveOk) return;  // mode objet sans overlay : uniquement le deplacement
            // sinon : on laisse filer vers le deplacement normal plus bas.
        }

        // ── Tir à distance : arme à distance équipée + cible à portée + terrain visable ──
        //   Montagnes non visables ; mur cave déjà filtré ci-dessus ; mer, arbres et
        //   cases cachées visables. Hors portée / montagne → on laisse le clic normal.
        var ranged = HeroCombat.Instance;
        if (ranged != null && ranged.IsRangedEquipped
            && ranged.Category == HeroCombat.SelectionCategory.Weapons)
        {
            // Sous-étape 4 : on TIRE sur une case CACHÉE (brouillard / arbre) OU sur un
            // ENNEMI, à portée (MANHATTAN — losange). Terrain NON visable → clic NORMAL :
            //   - sol RÉVÉLÉ (sans ennemi) / item → déplacement / ramassage
            //   - MONTAGNE → non visable
            //   - MER vide → non visable (un volant au-dessus est un ENNEMI, donc visable)
            //   - HORS PORTÉE → clic normal (approche mêlée possible)
            // Mur cave déjà filtré plus haut.
            bool mountainTgt = cell != null && cell.IsMountainReserved;
            bool enemyTgt = hasEnemyPhys || (cell != null && cell.IsRevealed && cell.IsEnemy);
            bool hiddenTgt = cell != null && !cell.IsRevealed && !cell.IsCoastWater; // brouillard/arbre
            // Portée MANHATTAN (losange) : les diagonales coûtent plus → tirs plus faibles en biais.
            int aimDist = Mathf.Abs(tx - _hero.GridPosition.x) + Mathf.Abs(ty - _hero.GridPosition.y);
            bool inRange = aimDist <= ranged.CurrentWeaponRange;
            if ((enemyTgt || hiddenTgt) && !mountainTgt && inRange)
            {
                Debug.Log("<color=#88FFFF>[HeroClick]</color> → TIR " + ranged.CurrentWeapon
                          + " sur (" + tx + "," + ty + ") dist=" + aimDist
                          + " (enemy=" + enemyTgt + " hidden=" + hiddenTgt + ")");
                EventBus.Publish(new OnHeroActionPerformed());
                ranged.FireRanged(target, activeGrid.GridToWorld(tx, ty));
                return;
            }

            // Arme à distance équipée : une case CACHÉE non tirée (hors portée, montagne,
            // mer vide) ne doit JAMAIS être révélée par approche/saut — le tir est la seule
            // interaction avec le hidden. La révélation par déplacement est réservée à
            // l'ÉPÉE. (La révélation « n'importe où » au clic = confort dev → futur cheat
            // GameModeConfig, épée uniquement.)
            if (cell == null || !cell.IsRevealed)
                return;
            // Case révélée (sol / item) → flux normal : déplacement / ramassage.
        }

        if (cell != null && cell.IsRevealed && cell.IsEnemy)
        {
            Debug.Log("<color=#88FFFF>[HeroClick]</color> → cell.IsEnemy, delegate EnemyInstance");
            return;
        }

        if (HasEnemyAt(tx, ty))
        {
            Debug.Log("<color=#88FFFF>[HeroClick]</color> → HasEnemyAt, delegate EnemyInstance");
            return;
        }

        // 4. Montagne / eau : bloquer sur les cases montagne (surface uniquement)
        if (cell != null && (cell.IsMountainReserved || cell.IsCoastWater)) return;

        // Signaler une action hero au systeme de ronde
        EventBus.Publish(new OnHeroActionPerformed());

        // ── Combat : rengainer avant de bouger ───────────────────────────────
        var combat = HeroCombat.Instance;
        if (combat != null && combat.IsInCombat)
        {
            var gridCapture = activeGrid;
            var isCaveFlee = isCave; // capture pour lambda
            combat.RequestFlee(() =>
            {
                if (cell == null || !cell.IsRevealed)
                {
                    if (isCaveFlee)
                    {
                        // Safe first click dans le flee aussi
                        var ugFlee = gridCapture as UndergroundGrid;
                        var cmFlee = CaveManager.Instance;
                        int ciFlee = cmFlee != null ? cmFlee.ActiveCaveIndex : 0;
                        if (ugFlee != null && !ugFlee.DangersPlacedForCave(ciFlee))
                        {
                            CaveConfig ccFlee = null;
                            var spFlee = cmFlee?.GetSpawner(ciFlee);
                            if (spFlee != null) ccFlee = spFlee.Config;
                            if (ccFlee == null)
                            {
                                var cgFlee = FindObjectOfType<CaveGenerator>(true);
                                ccFlee = cgFlee?._config;
                            }
                            if (ccFlee != null)
                            {
                                var (minY, maxY) = cmFlee != null ? cmFlee.GetCaveYRange(ciFlee) : (0, -1);
                                ugFlee.PlaceDangers(target.x, target.y, ccFlee, minY, maxY);
                                ugFlee.MarkDangersPlaced(ciFlee);
                            }
                        }
                    }
                    // Surface ET cave : approche + reveal depuis adjacent
                    StartCoroutine(_revealer.ApproachAndReveal(_hero.GridPosition, target, gridCapture));
                }
                else
                {
                    _state.CollectOnArrival = HeroInteraction.Instance != null
                        && HeroInteraction.Instance.HasGroundItemAt(target);
                    StartCoroutine(_mover.PathfindAndMove(_hero.GridPosition, target, gridCapture));
                }
            });
            return;
        }

        // ── Clic hors combat ─────────────────────────────────────────────────
        if (cell == null || !cell.IsRevealed)
        {
            _state.CollectOnArrival = false;

            // Cave : safe first click (placer dangers avant tout reveal)
            if (isCave)
            {
                var ugrid = activeGrid as UndergroundGrid;
                var cmgr = CaveManager.Instance;
                int caveIdx = cmgr != null ? cmgr.ActiveCaveIndex : 0;
                if (ugrid != null && !ugrid.DangersPlacedForCave(caveIdx))
                {
                    CaveConfig cconfig = null;
                    var caveSpawner = cmgr?.GetSpawner(caveIdx);
                    if (caveSpawner != null) cconfig = caveSpawner.Config;
                    if (cconfig == null)
                    {
                        var cg = FindObjectOfType<CaveGenerator>(true);
                        cconfig = cg?._config;
                    }
                    if (cconfig != null)
                    {
                        var (minY, maxY) = cmgr != null ? cmgr.GetCaveYRange(caveIdx) : (0, -1);
                        ugrid.PlaceDangers(tx, ty, cconfig, minY, maxY);
                        ugrid.MarkDangersPlaced(caveIdx);
                    }
                }
            }

            // Surface ET cave : approche + reveal depuis adjacent
            StartCoroutine(_revealer.ApproachAndReveal(_hero.GridPosition, target, activeGrid));
            return;
        }

        _state.CollectOnArrival = HeroInteraction.Instance != null
                               && HeroInteraction.Instance.HasGroundItemAt(target);
        StartCoroutine(_mover.PathfindAndMove(_hero.GridPosition, target, activeGrid));
    }

    // =========================================================================
    // HELPERS
    // =========================================================================

    private bool HasEnemyAt(int x, int y)
    {
        // ─── v13 FIX : utiliser GridToWorld pour appliquer l offset grille ───
        var grid = ActiveGrid.Current;
        Vector2 wp;
        if (grid != null)
        {
            var w = grid.GridToWorld(x, y);
            wp = new Vector2(w.x, w.y);
        }
        else
        {
            // Fallback : ancienne logique (sans offset)
            wp = new Vector2(x * _hero.CellStep, y * _hero.CellStep);
        }

        int _hitCount = Physics2D.OverlapCircleNonAlloc(wp, _hero.CellStep * 0.45f, _physicsBuffer);
        foreach (var h in _physicsBuffer)
        {
            if (h == null) break;
            var ei = h.GetComponent<EnemyInstance>();
            if (ei != null && !ei.IsDead)
            {
                // Verifier que l ennemi est LOGIQUEMENT sur cette case
                // (evite les colliders qui debordent sur cases voisines)
                if (ei.GridX == x && ei.GridY == y) return true;
            }
        }
        return false;
    }

    private static readonly List<RaycastResult> _uiRaycastResults = new List<RaycastResult>(8);
    private PointerEventData _cachedPointerData;

    private bool IsOverUI()
    {
        if (EventSystem.current == null
            || !EventSystem.current.IsPointerOverGameObject()) return false;
        if (_cachedPointerData == null)
            _cachedPointerData = new PointerEventData(EventSystem.current);
        _cachedPointerData.position = _mouse.position.ReadValue();
        _uiRaycastResults.Clear();
        EventSystem.current.RaycastAll(_cachedPointerData, _uiRaycastResults);
        foreach (var r in _uiRaycastResults)
        {
            if (r.gameObject.GetComponent<UnityEngine.UI.Button>() != null) return true;
            string n = r.gameObject.name.ToLower();
            if (n.Contains("panel") || n.Contains("shop") || n.Contains("camp")
                || n.Contains("inventory") || n.Contains("equip") || n.Contains("slot"))
                return true;
        }
        return false;
    }
}
