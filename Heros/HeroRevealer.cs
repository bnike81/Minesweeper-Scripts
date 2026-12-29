using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeroRevealer — R1c (refactor pre-alpha).
///
/// Responsabilite « decouvrir » du heros, extraite de HeroController. Il possede
/// ApproachAndReveal : la coroutine composite de revelation en SURFACE —
///   - voyage-revelation « n'importe ou » (CHEAT epee, surface seulement) ;
///   - revelation de la case adjacente (RevealCell + detection ennemi + stamina) ;
///   - le pas d'approche anime d'une case jusqu'a la case revelee ;
///   - pieges / collecte a l'arrivee ;
///   - dispatch du saut quand la cible est hors de portee melee.
///
/// HeroController reste le COORDINATEUR : il garde la position
/// (GridPosition / SetGridPosition / GridToWorld), la vitesse (MoveSpeed) et deux
/// etats partages exposes en proprietes — SuppressActionComplete (pose pendant le
/// voyage-cheat, lu par NotifyArrivalAfterMove) et ActiveTrap (piege a l'arrivee,
/// aussi lu/ecrit par Update et TeleportToCave). Le deplacement passe par HeroMover.
///
/// NOTE perimetre : la variante cave (ApproachAndRevealGrid) reste sur
/// HeroController tant que son A* inline (RunAStarGrid/FindAdjacentFreeGrid) n'a pas
/// rejoint HeroPathfinder en R2.
///
/// A placer sur le MEME GameObject que HeroController.
/// </summary>
[RequireComponent(typeof(HeroController))]
public class HeroRevealer : MonoBehaviour
{
    [Header("=== Approche avant revelation / saut ===")]
    [Tooltip("#4 — nombre MAX de cases que le heros marche pour atteindre le bord revele le " +
             "plus proche de la cible AVANT de reveler ou sauter (au lieu de sauter depuis sa " +
             "position). 0 = desactive (saut direct, comportement d'avant). Petit = reste pres " +
             "de la regle de portee d'epee ; grand = s'approche librement. Defaut 8.")]
    [SerializeField] private int _approachMaxSteps = 8;

    private HeroController _hero;
    private HeroMover _mover;
    private HeroSpriteAnimator _anim;
    private HeroState _state;
    private HeroPathfinder _pf;

    private void Start()
    {
        _hero = GetComponent<HeroController>();
        _mover = GetComponent<HeroMover>();
        _anim = GetComponent<HeroSpriteAnimator>();
        _state = HeroState.Instance ?? FindObjectOfType<HeroState>();
        _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();

        if (_hero == null) Debug.LogError("[HeroRevealer] HeroController manquant sur le GO!");
        if (_mover == null) Debug.LogError("[HeroRevealer] HeroMover manquant sur le GO!");
    }

    // =========================================================================
    // APPROCHE + DECOUVERTE (case non revelee) — surface
    // IGridContext au lieu de GridManager
    // =========================================================================

    public IEnumerator ApproachAndReveal(Vector2Int start, Vector2Int target, IGridContext gm)
    {
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) yield break;
        }

        // ─── v13 Jour 5 : phase composite Revealing englobe tout le flow ───
        var hs = HeroState.Instance;
        hs?.TryTransition(HeroPhase.Revealing, "ApproachAndReveal start");

        _pf.BuildBlockedCache();

        // ── Voyage-révélation « n'importe où » = CHEAT dev (ÉPÉE uniquement). ──
        // Jeu réel (cheat OFF) : pas de marche automatique vers un launch pad lointain ;
        // l'épée ne révèle que ce qui est à portée de saut + adjacent depuis la position
        // ACTUELLE (distToTarget calculé ci-dessous sans déplacement). Arc/javelot ne
        // passent jamais ici (bloqués au clic), mais on garde la garde explicite.
        bool rangedEquipped = HeroCombat.Instance != null && HeroCombat.Instance.IsRangedEquipped;

        // Le cheat de voyage-révélation est désormais limité à la SURFACE.
        //
        // Pourquoi : sur la grille d aventure, cliquer loin fait traverser un
        // terrain largement ouvert — c est pratique en développement. Dans une
        // grotte, le décor est un labyrinthe : le héros partait faire le tour de
        // tout le réseau révélé pour atteindre une case de lancement adjacente à
        // la case cliquée. Le chemin était légal — UndergroundGrid.IsBlocked
        // interdit bien les murs, les cases non révélées et les ennemis — mais le
        // résultat était un énorme détour que personne ne voulait.
        //
        // Hors surface on retombe donc sur le comportement du JEU RÉEL : l épée ne
        // révèle que ce qui est à portée de saut + adjacent depuis la position
        // ACTUELLE, et une case trop lointaine est simplement inaccessible.
        //
        // Pour désactiver ce cheat PARTOUT, décoche « Cheat Sword Reveal Anywhere »
        // sur GameModeConfig dans la scène Core.
        bool onSurface = ActiveGrid.Layer == GridLayer.Surface;

        bool cheatTravel = !rangedEquipped
                           && onSurface
                           && GameModeConfig.Instance != null
                           && GameModeConfig.Instance.CheatSwordRevealAnywhere;

        if (cheatTravel)
        {
            var launchPad = _pf.FindBestLaunchPad(start, target, gm);

            if (!launchPad.HasValue)
            {
                EventBus.Publish(new OnNotification
                {
                    Message = "Inaccessible depuis ici !",
                    Type = NotificationType.Warning
                });
                hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (inaccessible)");
                yield break;
            }

            var lp = launchPad.Value;

            _hero.SuppressActionComplete = true;

            if (lp != start)
            {
                var path = _pf.RunAStar(start, lp, gm, _hero.GridPosition);
                if (path != null && path.Count > 0)
                    yield return StartCoroutine(_mover.MoveAlongSegments(_mover.BuildSegments(start, path)));
            }

            _hero.SuppressActionComplete = false;

            yield return WaitCache.Get(0.06f);
        }

        // #4 — SE RAPPROCHER DU BORD avant de reveler/sauter. Au lieu de sauter depuis la
        // position actuelle, le heros marche jusqu'a la case revelee-marchable la plus proche
        // de la cible (A* a pied), dans la limite _approachMaxSteps. La distance est ensuite
        // reevaluee depuis la NOUVELLE position : adjacent -> revele + pas ; sinon -> saut.
        // Le voyage lointain reste reserve au cheat ci-dessus (cheatTravel).
        if (!cheatTravel && _approachMaxSteps > 0)
        {
            int dNow = Mathf.Max(Mathf.Abs(target.x - _hero.GridPosition.x),
                                 Mathf.Abs(target.y - _hero.GridPosition.y));
            if (dNow > 1)
            {
                // R-1 : bord ALIGNE sur la ligne héros→cible (approche + saut DROITS). Si rien
                // sur la ligne, on retombe sur l'ancien FindNearestFree (pas de régression).
                var aligned = _pf.FindAlignedLaunchPad(_hero.GridPosition, target, gm);
                var border = aligned ?? _pf.FindNearestFree(target, _hero.GridPosition, gm);
                if (border != _hero.GridPosition && _pf.IsRevealed(border, gm))
                {
                    var bpath = _pf.RunAStar(_hero.GridPosition, border, gm, _hero.GridPosition);
                    if (bpath != null && bpath.Count > 0 && bpath.Count <= _approachMaxSteps)
                    {
                        _hero.SuppressActionComplete = true;
                        yield return StartCoroutine(_mover.MoveAlongSegments(
                            _mover.BuildSegments(_hero.GridPosition, bpath)));
                        _hero.SuppressActionComplete = false;
                        _pf.BuildBlockedCache();
                    }
                }
            }
        }

        int distToTarget = Mathf.Max(
            Mathf.Abs(target.x - _hero.GridPosition.x),
            Mathf.Abs(target.y - _hero.GridPosition.y));

        if (distToTarget <= 1)
        {
            var result = gm.RevealCell(target.x, target.y);

            if (gm is UndergroundGrid)
                UndergroundCellView.RefreshAllViews();

            var cell = gm.GetCell(target.x, target.y);
            bool hasEnemy = cell != null && (cell.IsEnemy || cell.IsBoss);

            if (hasEnemy)
            {
                _anim?.SetIdle();
                hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (ennemi revele)");
                // Reveler un ennemi EST une action de tour : on publie OnHeroActionComplete
                // pour que, si le combat est deja actif, le tour ennemi se declenche et que
                // l ennemi revele rejoigne la reaction (sinon il restait sans reagir). Hors
                // combat, OnHeroActionDone est bloque par le garde _pendingActivation (DAC).
                if (TurnManager.Instance != null)
                    EventBus.Publish(new OnHeroActionComplete());
                yield break;
            }

            if (TurnManager.Instance != null && TurnManager.Instance.IsActive)
            {
                var stam = StaminaManager.Instance;
                if (stam != null && stam.MaxAffordableSteps() <= 0)
                {
                    _anim?.SetIdle();
                    hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (stamina)");
                    yield break;
                }
                stam?.ConsumeMove(1);
            }

            _hero.SuppressActionComplete = true;

            // Note : pendant Revealing (phase composite), le setter IsMoving ne
            // declenche pas de transition FSM — seul le flag legacy est maj
            // pour l anim de sprite. On garde le setter direct ici.
            _state.IsMoving = true;
            var from = _hero.GridToWorld(_hero.GridPosition);
            var to = _hero.GridToWorld(target);
            float dur = Vector3.Distance(from, to) / _hero.MoveSpeed;
            float elapsed = 0f;
            var mvDir = target - _hero.GridPosition;
            _anim?.SetFacing(mvDir);                      // oriente (sert au sprite idle a l'arret)

            while (elapsed < dur)
            {
                elapsed += Time.deltaTime;
                transform.position = Vector3.Lerp(from, to, Mathf.Clamp01(elapsed / dur));
                _anim?.TickRun(mvDir, Time.deltaTime);    // cadence + boucle sur la Size du tableau
                yield return null;
            }

            transform.position = to;
            _hero.SetGridPosition(target);               // 3c : etait _gridPos = ...
            _state.IsMoving = false;
            _anim?.ResetRun();
            _anim?.SetIdle();

            if (HeroInteraction.Instance != null)
            {
                var trap = HeroInteraction.Instance.CheckTrap(_hero.GridPosition);
                if (trap != null) _hero.ActiveTrap = trap;
            }
            if (_hero.ActiveTrap == null)
                HeroInteraction.Instance?.TryCollect(_hero.GridPosition);

            _hero.SuppressActionComplete = false;

            // ─── v13 Jour 5 : sortir de Revealing AVANT de publier action complete ───
            hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (case vide)");

            if (TurnManager.Instance != null)
                EventBus.Publish(new OnHeroActionComplete());
        }
        else
        {
            var jump = HeroJump.Instance;
            int maxJump = jump != null ? jump.MaxJumpDistance : 3;

            if (distToTarget <= maxJump && jump != null)
            {
                // Le saut-révélation EST une action de tour, au même titre qu'un déplacement.
                // On ATTEND sa fin réelle (saut + rebond éventuel sur ennemi) comme le fait
                // HeroMover, puis on publie OnHeroActionComplete → le tour ennemi se déclenche.
                // Avant, ce TryJump était « fire-and-forget » sans publication : le tour ne
                // passait jamais après un saut-révélation (ennemis muets).
                bool launched = jump.TryJump(_hero.GridPosition, target, gm);
                if (launched)
                    yield return new WaitUntil(() => jump == null || !jump.IsJumping);

                hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (jump termine)");

                // Clôture de l'action. PAS si le héros est mort au rebond : DeathSequence a
                // déjà pris la main (combat interrompu) — republier relancerait le combat.
                if (TurnManager.Instance != null
                    && (PlayerStats.Instance == null || PlayerStats.Instance.IsAlive))
                    EventBus.Publish(new OnHeroActionComplete());
            }
            else
            {
                // R-2 : révélation par sauts ENCHAÎNÉS. La cible non révélée n'est pas à portée
                // d'un seul saut depuis ici, mais peut l'être via marche + sauts (par-dessus des
                // bandes, en atterrissant sur des cases/trous DÉJÀ RÉVÉLÉS) jusqu'à un launchpad,
                // puis un dernier saut-révélation. ExecuteMixedPath gère ses propres phases + le
                // signal de fin, donc on sort de Revealing avant de lui déléguer.
                var revealPath = _pf.RunAStarReveal(_hero.GridPosition, target, gm, _hero.GridPosition);
                if (revealPath != null && revealPath.Count > 0)
                {
                    hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal -> R-2 (chemin enchaine)");
                    yield return StartCoroutine(_mover.RunMixedPath(_hero.GridPosition, revealPath, gm));
                }
                else
                {
                    EventBus.Publish(new OnNotification
                    {
                        Message = "Trop loin pour sauter !",
                        Type = NotificationType.Warning
                    });
                    hs?.TryTransition(HeroPhase.Idle, "ApproachAndReveal fin (trop loin)");
                }
            }
        }
    }

    // =========================================================================
    // APPROCHE + REVELATION CAVE (R2a) — arrive de HeroController ; l'A* cave vit
    // dans HeroPathfinder (RunAStarCave / FindAdjacentFreeCave). Entree publique :
    // HeroController.ApproachAndRevealOnGrid (facade), appelee par ArenaAutoCombat.
    // =========================================================================

    /// <summary>S'approcher et reveler sur IGridContext (cave).</summary>
    public IEnumerator ApproachAndRevealGrid(Vector2Int target, IGridContext gm)
    {
        if (_state.IsCalculating) yield break;
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) yield break;
        }
        _state.BeginCalc("ApproachAndRevealGrid start");
        _pf.BuildBlockedCache();

        // Trouver une case adjacente accessible
        var adj = _pf.FindAdjacentFreeCave(target, gm);
        if (!adj.HasValue || adj.Value == _hero.GridPosition)
        { _state.EndCalc("ApproachAndRevealGrid no adj"); yield break; }

        // Se deplacer vers la case adjacente
        var path = _pf.RunAStarCave(_hero.GridPosition, adj.Value, gm);
        _state.EndCalc("ApproachAndRevealGrid path computed");

        if (path != null && path.Count > 0)
            yield return StartCoroutine(_mover.MoveAlongSegments(_mover.BuildSegments(_hero.GridPosition, path)));

        yield return WaitCache.Get(0.05f);

        // Reveler si adjacent
        int dist = Mathf.Max(Mathf.Abs(target.x - _hero.GridPosition.x),
                             Mathf.Abs(target.y - _hero.GridPosition.y));
        if (dist <= 1)
        {
            var result = gm.RevealCell(target.x, target.y);
            UndergroundCellView.RefreshFloorNumbers();

            if (result == RevealResult.EnemyHit)
            {
                // Ennemi revele -> EnemyInstance.TriggerCombat se declenche tout seul
                // via sa detection de proximite heros
            }
        }
    }
}
