using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeroAttackRouter — R1d (refactor pre-alpha).
///
/// Déplacement-vers-attaque du héros, extrait de HeroController. Il possède
/// MoveToAndAttack (entrée publique, appelée par EnemyInstance au clic d'un ennemi
/// à distance et par ArenaAutoCombat) + sa coroutine MoveToAndAttackCoroutine :
/// trouve la meilleure case adjacente libre, s'y approche via HeroMover, puis lance
/// l'attaque mêlée via HeroCombat.RequestAttack.
///
/// HeroController reste le COORDINATEUR : il expose une façade publique
/// MoveToAndAttack qui délègue ici, garde la position (GridPosition) et le drapeau
/// partagé SuppressActionComplete (posé ici autour de l'approche, lu par
/// NotifyArrivalAfterMove). Le déplacement passe par HeroMover.
///
/// Sa coroutine d'approche est coupée par HeroController.StopHeroCoroutines()
/// (téléport cave/indoor, restauration de save).
///
/// A placer sur le MEME GameObject que HeroController.
/// </summary>
[RequireComponent(typeof(HeroController))]
public class HeroAttackRouter : MonoBehaviour
{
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

        if (_hero == null) Debug.LogError("[HeroAttackRouter] HeroController manquant sur le GO!");
        if (_mover == null) Debug.LogError("[HeroAttackRouter] HeroMover manquant sur le GO!");
    }

    /// <summary>
    /// Deplace le heros vers une case adjacente a l ennemi puis lance l attaque.
    /// Appelee par EnemyInstance.OnPointerClick quand dist > 1.
    /// </summary>
    public void MoveToAndAttack(EnemyInstance enemy)
    {
        if (enemy == null || enemy.IsDead) return;
        if (_state == null) return;

        // 6k1c : la SEULE entree d action du heros qui ne consultait pas CanMove.
        // Elle testait IsMoving, IsJumping, IsAnimating et le tour ennemi, mais
        // pas le blocage — donc pas la mort. Cliquer un ennemi a deux cases
        // faisait marcher un cadavre, et la marche repose le sprite de course
        // puis l idle. C est exactement ce que Benoit voyait.
        if (!_state.CanMove) return;

        if (_state.IsMoving || _state.IsJumping) return;
        if (HeroCombat.Instance != null && HeroCombat.Instance.IsAnimating) return;

        // Bloquer pendant le tour ennemi
        if (TurnManager.Instance != null
            && TurnManager.Instance.State == TurnState.EnemyTurn) return;

        StartCoroutine(MoveToAndAttackCoroutine(enemy));
    }

    private IEnumerator MoveToAndAttackCoroutine(EnemyInstance enemy)
    {
        var enemyPos = new Vector2Int(enemy.GridX, enemy.GridY);
        var gm = ActiveGrid.Current;
        if (gm == null) { Debug.Log("<color=#FF00FF>[M2A]</color> gm null → break"); yield break; }

        Debug.Log($"<color=#FF00FF>[M2A]</color> START hero={_hero.GridPosition} enemy={enemyPos} " +
                  $"grid={gm.GetType().Name}");

        // Trouver la case adjacente libre la plus proche du heros
        Vector2Int? adjTarget = null;
        float bestDist = float.MaxValue;
        Vector2Int[] dirs = { Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right,
                              new Vector2Int(1,1), new Vector2Int(1,-1),
                              new Vector2Int(-1,1), new Vector2Int(-1,-1) };

        int candidatesChecked = 0;
        int candidatesRejected = 0;

        // ─── v13 FIX : preferer les cases alignees axially ───
        // Score pour chaque candidat = (dist * 10) + penalty_diagonale
        // Plus le score est bas, mieux c est.
        int bestScore = int.MaxValue;
        foreach (var d in dirs)
        {
            var n = enemyPos + d;
            if (!gm.IsInBounds(n.x, n.y)) { candidatesRejected++; continue; }

            var c = gm.GetCell(n.x, n.y);
            bool blocked = gm.IsBlocked(n.x, n.y);
            if (blocked && c != null && c.IsRevealed) { candidatesRejected++; continue; }
            if (c != null && c.IsRevealed && (c.IsEnemy || c.IsBoss) && n != _hero.GridPosition)
            { candidatesRejected++; continue; }

            candidatesChecked++;
            int chebyDist = Mathf.Max(Mathf.Abs(n.x - _hero.GridPosition.x),
                                       Mathf.Abs(n.y - _hero.GridPosition.y));

            // Penalty : +3 si la case n est PAS alignee avec le hero
            // (ni meme ligne ni meme colonne)
            int penalty = 0;
            bool alignedWithHero = (n.x == _hero.GridPosition.x) || (n.y == _hero.GridPosition.y);
            if (!alignedWithHero) penalty += 3;

            // Penalty : +1 si la case n est PAS alignee avec l ennemi
            // (pour preferer les cardinales de l ennemi)
            bool alignedWithEnemy = (d.x == 0) || (d.y == 0);
            if (!alignedWithEnemy) penalty += 1;

            int score = chebyDist * 10 + penalty;

            Debug.Log($"<color=#FF00FF>[M2A]</color>   candidate={n} " +
                      $"revealed={(c?.IsRevealed ?? false)} blocked={blocked} " +
                      $"dist={chebyDist} alignH={alignedWithHero} " +
                      $"alignE={alignedWithEnemy} score={score}");

            if (score < bestScore)
            {
                bestScore = score;
                bestDist = chebyDist;
                adjTarget = n;
            }
        }

        Debug.Log($"<color=#FF00FF>[M2A]</color> candidates ok={candidatesChecked} " +
                  $"rejected={candidatesRejected} adjTarget={adjTarget} bestDist={bestDist}");

        if (adjTarget == null)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → PAS DE PASSAGE");
            EventBus.Publish(new OnNotification
            { Message = "Pas de passage !", Type = NotificationType.Warning });
            yield break;
        }

        if (adjTarget.Value == _hero.GridPosition)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → adjTarget == heroPos → RequestAttack direct (pas de move)");
            HeroCombat.Instance?.RequestAttack(enemy);
            yield break;
        }

        // Pathfinding vers la case adjacente
        if (_pf == null)
        {
            _pf = HeroPathfinder.Instance ?? FindObjectOfType<HeroPathfinder>();
            if (_pf == null) { Debug.Log("<color=#FF00FF>[M2A]</color> _pf null → break"); yield break; }
        }

        _pf.BuildBlockedCache();
        var path = _pf.RunAStar(_hero.GridPosition, adjTarget.Value, gm, _hero.GridPosition);

        int pathCount = path?.Count ?? 0;
        Debug.Log($"<color=#FF00FF>[M2A]</color> path count={pathCount} toward {adjTarget}");

        if (path == null || path.Count == 0)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → PAS DE CHEMIN A*");
            EventBus.Publish(new OnNotification
            { Message = "Pas de chemin !", Type = NotificationType.Warning });
            yield break;
        }

        // ... reste de la coroutine INCHANGE (stamina check, flee, move, attack) ...

        // Verifier stamina si en combat
        if (TurnManager.Instance != null && TurnManager.Instance.IsActive)
        {
            var sm = StaminaManager.Instance;
            if (sm != null)
            {
                int needed = sm.MoveCost(path.Count) + 1;
                if (sm.Current < needed)
                {
                    Debug.Log("<color=#FF00FF>[M2A]</color> → PAS ASSEZ ENDURANCE");
                    EventBus.Publish(new OnNotification
                    { Message = "Pas assez d'endurance !", Type = NotificationType.Warning });
                    yield break;
                }
            }
        }

        var combat = HeroCombat.Instance;
        if (combat != null && combat.IsInCombat)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> IsInCombat → rengaine avant move");
            bool sheathDone = false;
            combat.RequestFlee(() => sheathDone = true);
            float timeout = 3f;
            while (!sheathDone && timeout > 0f)
            {
                timeout -= Time.deltaTime;
                yield return null;
            }
            if (!sheathDone) { Debug.Log("<color=#FF00FF>[M2A]</color> rengaine TIMEOUT → break"); yield break; }
        }

        Debug.Log($"<color=#FF00FF>[M2A]</color> → MOVE vers {adjTarget} ({pathCount} segments)");
        _hero.SuppressActionComplete = true;
        yield return StartCoroutine(_mover.MoveAlongSegments(_mover.BuildSegments(_hero.GridPosition, path)));
        _hero.SuppressActionComplete = false;

        if (enemy == null || enemy.IsDead)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> enemy mort apres move → break");
            _anim?.SetIdle();
            if (TurnManager.Instance != null)
                EventBus.Publish(new OnHeroActionComplete());
            yield break;
        }

        int finalDist = Mathf.Max(Mathf.Abs(_hero.GridPosition.x - enemy.GridX),
                                   Mathf.Abs(_hero.GridPosition.y - enemy.GridY));
        Debug.Log($"<color=#FF00FF>[M2A]</color> apres move: hero={_hero.GridPosition} finalDist={finalDist}");

        if (finalDist > 1)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → finalDist>1 → break sans attaque");
            _anim?.SetIdle();
            if (TurnManager.Instance != null)
                EventBus.Publish(new OnHeroActionComplete());
            yield break;
        }

        yield return null;
        if (combat != null && !combat.IsAnimating)
        {
            Debug.Log("<color=#FF00FF>[M2A]</color> → ATTAQUE");
            combat.RequestAttack(enemy);
        }
    }
}
