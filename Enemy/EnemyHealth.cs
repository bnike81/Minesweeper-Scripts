using System.Collections;
using UnityEngine;

/// <summary>
/// EnemyHealth (R4c) — points de vie, réception de dégâts, attaque ennemie, mort et
/// feedback visuel associé (flash, shake, animation de disparition) d'un ennemi.
/// Extrait de EnemyInstance (refactor pré-alpha). Composant dédié sur le MÊME
/// GameObject, auto-ajouté en Awake du cœur ; EnemyInstance ne garde que des façades
/// qui délèguent ici (ReceiveAttack, ReceiveRangedAttack, EnemyAttackDamage,
/// RestoreSavedHealth, IsDead/CurrentHalves/MaxHalves…), si bien qu'aucun appelant
/// externe ne change. Les PV sont en DEMI-CŒURS (1 cœur = 2 demis), comme le héros.
/// Lit l'état partagé via le cœur (Sprite, OriginalPos/Color, GridX/Y, Enemy, HealthBar).
/// Comportement strictement identique à l'original.
/// </summary>
public class EnemyHealth : MonoBehaviour
{
    private EnemyInstance _enemy;

    // HP en DEMI-CŒURS. Permet aux flèches/javelots d'infliger 0.5. La mêlée
    // convertit ses cœurs en demis (×2).
    private int _maxHalves, _currentHalves;

    private bool _isDead = false;
    private bool _isAnimating = false;
    private bool _isAttacking = false;

    // ─── État exposé (le cœur relaie en façade) ──────────────────────────────
    public bool IsDead => _isDead;
    public bool IsAnimating { get => _isAnimating; set => _isAnimating = value; }
    public bool IsAttacking => _isAttacking;

    /// <summary>Points de vie actuels, en DEMI-coeurs.</summary>
    public int CurrentHalves => _currentHalves;

    /// <summary>Points de vie maximum, en DEMI-coeurs.</summary>
    public int MaxHalves => _maxHalves;

    /// <summary>Lie ce composant à son cœur. Appelé par EnemyInstance.Awake.</summary>
    public void Init(EnemyInstance enemy)
    {
        _enemy = enemy;
    }

    /// <summary>
    /// Initialise les PV à partir des stats de l'ennemi : max = cœurs×2, courant = max,
    /// et configure la barre de vie. Appelé par EnemyInstance.Initialize.
    /// </summary>
    public void Setup(EnemyRef enemyRef)
    {
        _maxHalves = EnemyStats.MaxHPHearts(enemyRef) * 2;   // coeurs -> demis
        _currentHalves = _maxHalves;
        _enemy.HealthBar.Setup(_maxHalves);
    }

    // ─── Points de vie, pour la sauvegarde (chantier 6d) ─────────────────────
    //
    // Exposes en lecture seule : la seule facon de les faire baisser reste de
    // frapper l ennemi. RestoreSavedHealth est la porte reservee a la sauvegarde,
    // comme Cell.RestoreSavedState.

    /// <summary>
    /// Repose les points de vie tels qu ils ont ete sauvegardes. RESERVE A LA
    /// SAUVEGARDE.
    ///
    /// ─── POURQUOI C EST NECESSAIRE ───
    ///
    /// A la restauration du monde, les vues recreent les ennemis depuis le contenu
    /// des cases, donc par Initialize, donc A PLEINE VIE. Sans ceci, recharger
    /// rendrait toute leur vie aux ennemis qu on venait d entamer — et il suffirait
    /// de sauvegarder avant un combat difficile pour que le rechargement soit une
    /// punition, ou l inverse, un moyen de soigner le heros en gardant ses degats.
    ///
    /// Borne entre 1 et le maximum : un ennemi restaure a 0 serait vivant et sans
    /// vie, un etat que rien dans le jeu ne sait resoudre. Un ennemi mort n est pas
    /// sauvegarde du tout — sa case est vide.
    /// </summary>
    public void RestoreSavedHealth(int halves)
    {
        if (_maxHalves <= 0) return;                  // pas encore initialise
        _currentHalves = Mathf.Clamp(halves, 1, _maxHalves);
        _enemy.HealthBar.Refresh(_currentHalves, _maxHalves);
    }

    // =========================================================================
    // Recoit une attaque du joueur
    // =========================================================================

    /// <summary>Attaque du héros en CŒURS entiers (mêlée). Convertie en demi-cœurs.</summary>
    public void ReceiveAttack(int hearts)
    {
        if (_isDead) return;
        StartCoroutine(PlayerAttackSequence(Mathf.Max(0, hearts) * 2));
    }

    /// <summary>Attaque du héros en DEMI-CŒURS (flèche/javelot, peut valoir 0.5 = 1 demi).</summary>
    public void ReceiveAttackHalfHearts(int halfHearts)
    {
        if (_isDead) return;
        StartCoroutine(PlayerAttackSequence(Mathf.Max(0, halfHearts)));
    }

    /// <summary>Tir à distance du héros. Si le héros est HORS de la perception de cet ennemi,
    /// on pose un marqueur d ENQUÊTE (tour « ! » + fuir/enquêter) ; sinon comportement normal.
    /// shotOrigin = case d où vient le tir (position du héros).</summary>
    public void ReceiveRangedAttack(int halfHearts, Vector2Int shotOrigin)
    {
        if (_isDead) return;

        var beh = GetComponent<EnemyBehaviour>();
        var hero = HeroController.Instance;
        if (beh != null && hero != null)
        {
            var data = EnemyStats.DataOf(_enemy.Enemy);   // 4d : resolution identifiant d abord
            int perc = data != null ? data.perceptionRadius : 3;
            var behType = data != null ? data.behavior : EnemyBehaviorType.Melee;
            int dx = hero.GridPosition.x - _enemy.GridX;
            int dy = hero.GridPosition.y - _enemy.GridY;
            if (!EnemyBehaviour.InPerception(behType, dx, dy, perc))
                beh.MarkInvestigation(shotOrigin);
        }

        StartCoroutine(PlayerAttackSequence(Mathf.Max(0, halfHearts)));
    }

    /// <summary>Degat de piege (DEMI-COEURS), sans sequence d'attaque joueur : shake + degats.</summary>
    public void ReceiveTrapDamage(int halfHearts)
    {
        if (_isDead) return;
        StartCoroutine(HitShake());
        TakeDamage(Mathf.Max(0, halfHearts));
    }

    /// Sequence de degats quand le heros attaque cet ennemi.
    /// v5  : pas de contre-attaque legacy quand TurnManager actif.
    /// v11 : HitShake + HitFlash en parallele, MAIS yieldees (attendre la fin).
    ///       Feedback visuel garanti pour TOUS les ennemis (crabe, ours, etc.)

    private IEnumerator PlayerAttackSequence(int dmgHalves)
    {
        _isAnimating = true;
        _isAttacking = true;

        _enemy.UpdateFacing();

        // Orienter le heros vers l ennemi
        var hero = HeroController.Instance;
        if (hero != null)
        {
            bool enemyOnRight = transform.position.x > hero.transform.position.x;
            hero.SetIdleFacing(enemyOnRight);
        }

        // v11 : feedback visuel — flash + shake en parallele, mais attendus
        var flashCo = StartCoroutine(HitFlash());
        var shakeCo = StartCoroutine(HitShake());
        TakeDamage(dmgHalves);

        // Attendre que le shake soit fini (le plus long des deux)
        yield return shakeCo;

        // PAS de contre-attaque automatique : un ennemi blessé (mêlée OU à distance) suit son
        // comportement normal via le tour par tour (TakeTurn) — ex. un mêlée ne frappe qu au
        // contact. L action du héros publie OnHeroActionComplete, ce qui active le combat et
        // enchaîne le tour ennemi ; l ennemi réagit alors selon sa perception/ses règles.

        _isAnimating = false;
        _isAttacking = false;
    }

    // =========================================================================
    // Attaque ennemie → heros
    // =========================================================================

    public void EnemyAttackDamage() => EnemyAttack();

    private void EnemyAttack()
    {
        if (_isDead) return;
        var gm = GameManager.Instance;
        if (gm == null || !gm.IsPlaying) return;
        var ps = PlayerStats.Instance;
        if (ps == null || !ps.IsAlive) return;

        // Degats en DEMI-COEURS (1 = 0.5 HP). Defense (en coeurs) convertie en demis.
        int dmgHalves = GetAttackHalfHearts();
        int defenseHalves = (Equipment.Instance?.Defense ?? 0) * 2;
        int finalHalves = Mathf.Max(0, dmgHalves - defenseHalves);

        // ─── v13 FIX : publier TOUJOURS pour feedback visuel ───
        // Meme si finalHalves=0 (defense totale), on publie pour que :
        //  - HeroCombat joue l animation hurt (flinch)
        //  - HeartBarUI shake meme sans perte de PV
        //  - La notification s affiche
        EventBus.Publish(new OnPlayerDamaged
        {
            DamageHalfHearts = finalHalves,
            Damage = finalHalves / 2,   // info legacy (ignoree par PlayerStats si DamageHalfHearts>0)
            CurrentHP = 0,
            MaxHP = 0
        });

        string msg = finalHalves > 0
            ? GetEnemyName() + " attaque ! -" + FormatHearts(finalHalves) + " PV"
            : GetEnemyName() + " attaque ! (bloque)";

        EventBus.Publish(new OnNotification
        {
            Message = msg,
            Type = NotificationType.Damage
        });
    }

    // =========================================================================
    // Degats et mort
    // =========================================================================

    private void TakeDamage(int dmgHalves)
    {
        _currentHalves = Mathf.Max(0, _currentHalves - dmgHalves);
        _enemy.HealthBar.ShowFlash(_currentHalves, _maxHalves);   // cœurs visibles un court instant au dégât, puis cachés (sauf hover)

        EventBus.Publish(new OnNotification
        {
            Message = GetEnemyName() + " -" + FormatHearts(dmgHalves)
                    + " PV (" + FormatHearts(_currentHalves) + "/" + (_maxHalves / 2) + ")",
            Type = NotificationType.Info
        });

        if (_currentHalves <= 0) Die();
    }

    private void Die()
    {
        if (_isDead) return;
        _isDead = true;

        // S'il etait pris dans un piege, le piege se detruit avec lui. Le bloc piege
        // reste au cœur : on lui demande simplement de nettoyer (R4c).
        _enemy.ClearActiveTrapOnDeath();

        int xp = GetXPValue();
        EventBus.Publish(new OnXPGained { Amount = xp });
        EventBus.Publish(new OnNotification
        {
            Message = GetEnemyName() + " vaincu ! +" + xp + " XP",
            Type = NotificationType.Item
        });

        // Actualiser la grille ACTIVE : elle vide la case et recalcule ses nombres.
        //
        // Chantier ②, phase 2b. Avant, cet endroit testait CaveManager.IsInCave et
        // envoyait tout le reste à GridManager — donc, EN ARÈNE, la mort d un ennemi
        // était notifiée à la grille de SURFACE aux coordonnées de l arène : elle y
        // vidait une case et y recalculait les adjacences, pendant qu ArenaGrid, elle,
        // n apprenait jamais la mort. C est la cause de la resynchronisation de
        // rattrapage d ArenaGrid (ResyncEnemyContent) et de son commentaire « selon la
        // version de EnemyInstance.Die la grille d arène n est pas toujours prévenue ».
        //
        // OnEnemyDefeated étant désormais dans IGridContext, un seul appel suffit et
        // chaque grille fait ce qui la concerne — y compris ne rien faire en intérieur.
        ActiveGrid.Current?.OnEnemyDefeated(_enemy.GridX, _enemy.GridY);

        StartCoroutine(DeathAnimation());

        // v13 Jour 11 FIX : transition FSM APRES avoir lance l animation,
        // pour ne pas risquer d interrompre quoi que ce soit.
        _enemy.TryTransition(EnemyPhase.Dead, "EnemyHealth.Die");
    }

    // =========================================================================
    // Feedback visuel
    // =========================================================================

    private IEnumerator HitFlash()
    {
        var sr = _enemy.Sprite;
        if (sr == null) yield break;
        sr.color = Color.red;
        yield return WaitCache.Get(0.08f);
        sr.color = _enemy.OriginalColor;
    }

    /// Shake de recul quand l ennemi recoit des degats.
    /// v11 : amplitude augmentee pour meilleure lisibilite pixel art.

    private IEnumerator HitShake()
    {
        var orig = _enemy.OriginalPos;
        float amp = 0.10f; // v11 : augmente de 0.06 → 0.10
        for (int i = 0; i < 4; i++) // v11 : 4 iterations au lieu de 3
        {
            transform.position = orig + new Vector3(amp, 0f, 0f);
            yield return WaitCache.Get(0.04f);
            transform.position = orig + new Vector3(-amp, 0f, 0f);
            yield return WaitCache.Get(0.04f);
        }
        transform.position = orig;
    }

    private IEnumerator DeathAnimation()
    {
        var beh = GetComponent<EnemyBehaviour>();
        // Desactiver comportement
        if (beh != null) beh.enabled = false;

        var sr = _enemy.Sprite;
        if (sr != null)
        {
            float t = 0f;
            while (t < 0.4f)
            {
                t += Time.deltaTime;
                sr.color = Color.Lerp(_enemy.OriginalColor, Color.clear, t / 0.4f);
                transform.localScale = Vector3.Lerp(Vector3.one, Vector3.zero, t / 0.4f);
                yield return null;
            }
        }
        Destroy(gameObject);
    }

    // =========================================================================
    // Repli d'attaque (sans EnemyBehaviour)
    // =========================================================================

    /// <summary>Lance le délai d'attaque de repli. Appelé par EnemyInstance.Initialize
    /// quand l'ennemi n'a pas de EnemyBehaviour.</summary>
    public void BeginFallbackAttackDelay() => StartCoroutine(FallbackAttackDelay());

    private IEnumerator FallbackAttackDelay()
    {
        yield return WaitCache.Get(_enemy.AttackDelay);
        if (!_isDead) EnemyAttack();
    }

    // =========================================================================
    // Donnees par type
    // =========================================================================

    /// <summary>Degats d attaque en COEURS — l unite du TIR. Voir EnemyStats.</summary>
    private int GetAttackDamage() => EnemyStats.AttackHearts(_enemy.Enemy);

    /// <summary>Degats d attaque en DEMI-COEURS — l unite de la MELEE. Voir EnemyStats.</summary>
    private int GetAttackHalfHearts() => EnemyStats.AttackHalfHearts(_enemy.Enemy);

    /// <summary>Exposé pour la façade EnemyInstance.GetDamage (degats en COEURS).</summary>
    public int GetDamage() => GetAttackDamage();

    /// <summary>Formate des demi-coeurs en coeurs lisibles : 1→"0.5", 2→"1", 3→"1.5".</summary>
    private static string FormatHearts(int halves)
    {
        return (halves / 2f).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>XP gagnee en TUANT cet ennemi. Distincte de l XP de decouverte.</summary>
    private int GetXPValue() => EnemyStats.XpOnKill(_enemy.Enemy);

    private string GetEnemyName() => EnemyStats.DisplayName(_enemy.Enemy);
}
