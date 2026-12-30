using UnityEngine;
using System.Collections;

/// <summary>
/// HeroMelee — HC-c3 (refactor pre-alpha). Composant extrait de HeroCombat.
///
/// Autorite unique du COMBAT CORPS-A-CORPS du heros : la demande d attaque (degaine +
/// enchainement attaque1/attaque2 avec heurt a la frame, avancee verticale), le heurt RECU
/// (flinch visuel sans verrouillage), et la fuite (rengaine puis depart). Il sequence les
/// animations via HeroSpriteAnimator et signale la fin d action au TurnManager via le coeur.
///
/// Il ne parle qu a deux voisins :
///   - VERS LE BAS : HeroSpriteAnimator (_anim) pour toute l animation (degaine/attaque/
///     rengaine/heurt) et les primitives de dessin.
///   - VERS LE HAUT : HeroCombat (_combat) pour le FACING (FaceDroite / SetFacing), l etat de
///     combat (IsInCombat / SetInCombat), le verrou (IsAnimating / SetLocked), le signal
///     TurnManager (NotifyActionComplete) et les poses (IsSleeping / ShowDeadIdle).
///   Aucun lien direct avec HeroLoadout : la selection d arme et le melee sont independants
///   (le melee joue toujours les sprites epee de l animateur, sans lire la selection).
///
/// HeroCombat garde une facade publique (RequestAttack / RequestFlee / IsFlinching /
/// AttackLunge) qui delegue ici, pour que les appelants externes (HeroInputRouter, combat,
/// HeroRangedCombat...) ne changent pas.
///
/// A placer sur le MEME GameObject que HeroCombat / HeroSpriteAnimator.
/// </summary>
public class HeroMelee : MonoBehaviour
{
    [Header("=== Frame de heurt (1-based) ===")]
    [Tooltip("Frame de l attaque 1 où les dégâts sont infligés.")]
    [SerializeField, Min(1)] private int _attack1HitFrame = 5;
    [Tooltip("Frame de l attaque 2 où les dégâts sont infligés.")]
    [SerializeField, Min(1)] private int _attack2HitFrame = 7;

    [Header("=== Avancée d attaque (haut/bas uniquement) ===")]
    [Tooltip("Le héros avance vers l ennemi pendant l attaque, comme les ennemis qui " +
             "s approchent. UNIQUEMENT sur l axe vertical (haut/bas) : le gauche/droite " +
             "est déjà porté par l animation. 0 = désactivé.")]
    [SerializeField, Range(0f, 1f)] private float _attackLunge = 0.35f;

    // =========================================================================
    // Refs voisins + etat interne
    // =========================================================================

    private HeroCombat _combat;             // facing / etat combat / verrou / signal (vers le haut)
    private HeroSpriteAnimator _anim;       // animation (vers le bas)

    private bool _useAttack2Next = false;
    // L'idle de combat (corps + calque) vit desormais dans HeroSpriteAnimator (porteur PARTAGE,
    // agnostique de l'arme). HeroMelee l'alimente a la degaine epee via _anim.SetCombatIdle(...).
    private EnemyInstance _currentEnemy;
    private Coroutine _activeHitCoroutine;

    // Avancée d attaque : position de repos à restaurer si l attaque est interrompue.
    private Vector3 _lungeOrigin;
    private bool _lunging = false;

    /// <summary>Flinch (heurt recu) en cours — expose en facade par HeroCombat.IsFlinching.</summary>
    public bool IsFlinching => _activeHitCoroutine != null;

    /// <summary>Avancée d attaque — lue par HeroRangedCombat via HeroCombat.AttackLunge.</summary>
    public float AttackLunge => _attackLunge;

    // =========================================================================
    // Cycle de vie
    // =========================================================================

    private void Awake()
    {
        _combat = GetComponent<HeroCombat>();
        if (_combat == null) Debug.LogError("[HeroMelee] HeroCombat manquant sur le GO!");
        _anim = GetComponent<HeroSpriteAnimator>();
        if (_anim == null) Debug.LogError("[HeroMelee] HeroSpriteAnimator manquant sur le GO!");
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnPlayerDamaged>(OnPlayerDamaged);
        EventBus.Subscribe<OnThreatLevelChanged>(OnThreatChanged);   // C1-a
    }
    private void OnDisable()
    {
        EventBus.Unsubscribe<OnPlayerDamaged>(OnPlayerDamaged);
        EventBus.Unsubscribe<OnThreatLevelChanged>(OnThreatChanged); // C1-a
    }

    // =========================================================================
    // C1-a — DÉGAINE / RENGAINE AUTOMATIQUES (épée) pilotées par l'indicateur.
    //   • Entrée en confrontation (≠ Sûr, ex. orange) + épée sélectionnée → dégaine.
    //   • Fin de confrontation (Sûr / blanc) + épée en main → rengaine.
    //   Action GRATUITE (ne consomme pas le tour). Arc/javelot : inchangés.
    // =========================================================================

    private Coroutine _drawSheatheCo;

    private void OnThreatChanged(OnThreatLevelChanged e)
    {
        if (_combat == null) _combat = GetComponent<HeroCombat>();
        if (_combat == null || _anim == null) return;
        if (HeroState.HeroIsDead) return;

        // S4 : AUCUNE dégaine/rengaine auto pendant la fatigue (boucle OU sortie). L'indicateur
        // change au début du tour ennemi (RecomputeThreat) et déclenchait une dégaine par-dessus
        // l'anim de fatigue. Épuisé, on reste sur l'anim de fatigue et on subit l'attaque.
        if (_anim.FatigueOwnsBody) return;

        // C1 (fix traversée) : AUCUNE dégaine/rengaine pendant un DÉPLACEMENT ou un SAUT.
        // Traverser un radius ennemi en courant ne doit rien dégainer (sinon les deux anims se
        // superposent). La décision se prend à l'ARRIVÉE (fin de déplacement → HeroMover ;
        // saut → HeroJump). Ici on ne réagit qu'au REPOS : combat qui se termine, ou ennemi qui
        // s'approche/te repère sans que TU te déplaces.
        var hs = HeroState.Instance;
        if (hs != null && (hs.IsMoving || hs.IsJumping)) return;

        if (e.Level == CombatThreatLevel.Sur)
        {
            // Fin de confrontation → rengaine si l'épée est en main.
            if (_combat.IsInCombat) StartDrawSheathe(AutoSheatheSword());
        }
        else
        {
            // Repéré hors déplacement → dégaine l'épée si elle est l'arme sélectionnée et pas
            // déjà en main. (Arc/javelot → rien.)
            if (_combat.CurrentWeapon == HeroWeapon.Sword && !_combat.IsInCombat)
                StartDrawSheathe(AutoDrawSword());
        }
    }

    private void StartDrawSheathe(IEnumerator routine)
    {
        if (_drawSheatheCo != null) StopCoroutine(_drawSheatheCo);
        _drawSheatheCo = StartCoroutine(routine);
    }

    /// <summary>S4 — appelé en FIN d'anim de sortie d'épuisement (HeroSpriteAnimator) : si on est
    /// encore en confrontation et l'épée est sélectionnée, rejoue la DÉGAINE (anim) pour retrouver
    /// l'arme ; sinon idle. C'est la seule dégaine autorisée dans le flux de fatigue (OnThreatChanged
    /// est bloqué tant que FatigueOwnsBody).</summary>
    public void DrawAfterFatigue()
    {
        if (HeroState.HeroIsDead) return;
        if (_combat == null) _combat = GetComponent<HeroCombat>();
        if (_combat == null || _anim == null) return;

        bool confront = TurnManager.Instance != null && TurnManager.Instance.IsActive;
        if (confront && _combat.CurrentWeapon == HeroWeapon.Sword)
            StartDrawSheathe(AutoDrawSword());          // dégaine épée animée
        else if (_combat.IsInCombat)
            ShowIdle();                                 // arc/javelot en combat : repos de combat
        else
            HeroController.Instance?.SetIdleSprite();    // hors confrontation : idle
    }

    /// Dégaine autonome de l'épée (sans attaque). Rend le héros "en combat", arme visible.
    private IEnumerator AutoDrawSword()
    {
        _combat.SetLocked(true);
        _combat.SetInCombat(true);
        _anim.WeaponOut = false; // la sélection cède la main au combat

        _anim.SetWeaponVisible(true);
        Sprite[] drawBody = _anim.SwordDraw(_combat.FaceDroite);
        Sprite[] drawWeapon = _anim.WeaponArr(_combat.FaceDroite, w => w.drawRight, w => w.drawLeft);
        yield return StartCoroutine(_anim.PlayAnim(drawBody, drawWeapon, _anim.DrawFrameTime));

        _anim.SetCombatIdle(
            _anim.GetLast(_anim.SwordDraw(true)), _anim.GetLast(_anim.WeaponArr(true, w => w.drawRight, w => w.drawLeft)),
            _anim.GetLast(_anim.SwordDraw(false)), _anim.GetLast(_anim.WeaponArr(false, w => w.drawRight, w => w.drawLeft)));
        ShowIdle();

        _combat.SetLocked(false);
        _drawSheatheCo = null;
        // Action GRATUITE : pas de NotifyActionComplete.
    }

    /// Rengaine autonome de l'épée (sans fuite). Sort du combat, arme rangée.
    private IEnumerator AutoSheatheSword()
    {
        _combat.SetLocked(true);

        Sprite[] sheathBody = _anim.SwordSheath(_combat.FaceDroite);
        Sprite[] sheathWeapon = _anim.WeaponArr(_combat.FaceDroite, w => w.sheathRight, w => w.sheathLeft);
        yield return StartCoroutine(_anim.PlayAnim(sheathBody, sheathWeapon, _anim.SheathFrameTime));

        _combat.SetInCombat(false);
        _currentEnemy = null;
        _anim.WeaponOut = false;
        _anim.SetWeaponVisible(false); // arme rangée

        _combat.SetLocked(false);
        HeroController.Instance?.SetIdleSprite();
        _drawSheatheCo = null;
        // Action GRATUITE : pas de NotifyActionComplete.
    }

    // =========================================================================
    // C1-c — RENGAINE / DÉGAINE pour le SAUT.
    //   Le saut (HeroJump) gère déjà le verrou/état ; ces variantes ne touchent donc
    //   PAS SetLocked. Awaitables via onDone (le saut attend la fin avant de bondir /
    //   après l'atterrissage).
    // =========================================================================

    public void SheatheForJump(System.Action onDone) => StartCoroutine(SheatheSwordCore(onDone));
    public void DrawForJump(System.Action onDone) => StartCoroutine(DrawSwordCore(onDone));

    private IEnumerator SheatheSwordCore(System.Action onDone)
    {
        Sprite[] sheathBody = _anim.SwordSheath(_combat.FaceDroite);
        Sprite[] sheathWeapon = _anim.WeaponArr(_combat.FaceDroite, w => w.sheathRight, w => w.sheathLeft);
        yield return StartCoroutine(_anim.PlayAnim(sheathBody, sheathWeapon, _anim.SheathFrameTime));

        _combat.SetInCombat(false);
        _currentEnemy = null;
        _anim.WeaponOut = false;
        _anim.SetWeaponVisible(false);
        onDone?.Invoke();
    }

    private IEnumerator DrawSwordCore(System.Action onDone)
    {
        _combat.SetInCombat(true);
        _anim.WeaponOut = false;
        _anim.SetWeaponVisible(true);

        Sprite[] drawBody = _anim.SwordDraw(_combat.FaceDroite);
        Sprite[] drawWeapon = _anim.WeaponArr(_combat.FaceDroite, w => w.drawRight, w => w.drawLeft);
        yield return StartCoroutine(_anim.PlayAnim(drawBody, drawWeapon, _anim.DrawFrameTime));

        _anim.SetCombatIdle(
            _anim.GetLast(_anim.SwordDraw(true)), _anim.GetLast(_anim.WeaponArr(true, w => w.drawRight, w => w.drawLeft)),
            _anim.GetLast(_anim.SwordDraw(false)), _anim.GetLast(_anim.WeaponArr(false, w => w.drawRight, w => w.drawLeft)));
        ShowIdle();
        onDone?.Invoke();
    }

    // =========================================================================
    // DÉGÂTS REÇUS — flinch visuel SANS verrouillage
    // =========================================================================

    private void OnPlayerDamaged(OnPlayerDamaged evt)
    {
        if (_combat != null && _combat.IsAnimating)
        {
            Debug.Log("<color=#FF00FF>[HeroMelee]</color> OnPlayerDamaged — flinch BLOQUE (IsAnimating=true)");
            return;
        }

        // 6m-2 : coup FATAL → AUCUN flinch. Si PlayerStats a déjà traité ce coup avant
        // nous (l'ordre des handlers OnPlayerDamaged n'est pas garanti), la mort est déjà
        // actée : seul PlayDeath (hurt dead) doit jouer. Sinon hurt PUIS hurt dead fait
        // une saccade. (Le cas inverse — nous avant PlayerStats — est rattrapé dans
        // PlayHitAnimation par un re-test à l'image suivante.)
        if (HeroState.HeroIsDead || (PlayerStats.Instance != null && !PlayerStats.Instance.IsAlive))
        {
            Debug.Log("<color=#FF00FF>[HeroMelee]</color> OnPlayerDamaged — flinch IGNORE (coup fatal, PlayDeath seul)");
            return;
        }

        bool fromRight = FindAttackerDirection();
        Debug.Log("<color=#FF00FF>[HeroMelee]</color> OnPlayerDamaged — flinch (dmg=" + evt.Damage + ")");

        if (_activeHitCoroutine != null)
        {
            StopCoroutine(_activeHitCoroutine);
            _activeHitCoroutine = null;
        }
        _activeHitCoroutine = StartCoroutine(PlayHitAnimation(fromRight));
    }

    private bool FindAttackerDirection()
    {
        var hero = HeroController.Instance;
        if (hero == null) return true;
        Vector3 heroPos = hero.transform.position;

        var tm = TurnManager.Instance;
        if (tm != null && tm.CurrentAttacker != null && !tm.CurrentAttacker.IsDead)
            return tm.CurrentAttacker.transform.position.x > heroPos.x;

        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead) continue;
            if (!ei.IsAnimating) continue;
            return ei.transform.position.x > heroPos.x;
        }
        return !_combat.FaceDroite;
    }

    /// <summary>L'ennemi qui frappe : l'attaquant du tour en cours en priorité, sinon un ennemi
    /// en pleine animation. null si indéterminable (ex. dégâts hors tour ennemi) → fallback bool.</summary>
    private EnemyInstance FindAttacker()
    {
        var tm = TurnManager.Instance;
        if (tm != null && tm.CurrentAttacker != null && !tm.CurrentAttacker.IsDead)
            return tm.CurrentAttacker;
        foreach (var ei in EnemyInstance.All)
            if (ei != null && !ei.IsDead && ei.IsAnimating) return ei;
        return null;
    }

    private IEnumerator PlayHitAnimation(bool attackFromRight)
    {
        // 6m-2 : l'ordre des handlers OnPlayerDamaged n'est pas garanti. Si c'est NOUS
        // qui sommes passés avant PlayerStats, la mort n'était pas encore actée quand le
        // flinch a démarré. On laisse donc passer UNE image — dégâts et mort sont résolus
        // de façon synchrone dans l'image du coup (OnPlayerDamaged → PlayerStats →
        // OnPlayerDied → PlayDeath pose la frame de mort et la phase Dead). À la reprise,
        // si le héros est mort, on abandonne le flinch SANS toucher au sprite : hurt dead
        // reste seul affiché, pas de saccade. Ce yield initial ne pose encore aucune frame,
        // donc rien de visible ne clignote pour un coup non fatal (délai d'une image, imperceptible).
        yield return null;
        if (HeroState.HeroIsDead || (PlayerStats.Instance != null && !PlayerStats.Instance.IsAlive))
        {
            _activeHitCoroutine = null;
            yield break;
        }

        // P2 : pendant un saut/rebond, le flinch normal ne joue PAS — c'est l'animation de REBOND
        // (HeroJump) qui sert de hurt pour la projection sur ennemi. On laisse donc les degats
        // s'appliquer (PlayerStats) mais on n'affiche aucune frame de hurt par-dessus le rebond.
        if (HeroJump.Instance != null && HeroJump.Instance.IsJumping)
        {
            _activeHitCoroutine = null;
            yield break;
        }

        var hs = HeroState.Instance;
        bool smOwned = false;
        if (hs != null && hs.SM != null)
            smOwned = hs.SM.TryTransitionTo(HeroPhase.Flinching, "PlayHitAnimation start");

        // Face à l'attaquant : règle unique via FaceEnemy (vers lui, ou miroir si aligné
        // verticalement). Fallback sur le bool si l'attaquant n'est pas identifiable.
        var attacker = FindAttacker();
        if (attacker != null) _combat.FaceEnemy(attacker);
        else _combat.SetFacing(attackFromRight);
        bool lookRight = _combat.FaceDroite;

        // S4 : si le héros est ÉPUISÉ, le hurt COUPE la boucle respiration (on la relancera
        // à la fin). Dans cet état on affiche le heurt corps seul (pas d'arme tenue).
        bool fatigued = _anim.IsFatigued;
        if (fatigued) _anim.SuspendFatigueForHurt();

        // Un seul heurt de corps. Armé → on ajoute le calque arme ; désarmé/épuisé → corps seul.
        Sprite[] body = _anim.SwordHit(lookRight);
        Sprite[] weapon;
        if (_combat.IsInCombat && !fatigued)
        {
            weapon = _anim.WeaponArr(lookRight, w => w.hitRight, w => w.hitLeft);
            _anim.SetWeaponVisible(true);
        }
        else
        {
            weapon = null;
            _anim.SetWeaponVisible(false);
            if (!_combat.IsInCombat) _anim.WeaponOut = false; // heurt désarmé range la pose
        }

        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            _anim.SetFrame(body, weapon, i);
            yield return new WaitForSeconds(_anim.HitFrameTime);
        }

        // Restaurer l idle — ou RELANCER la boucle respiration si toujours épuisé (S4).
        if (_anim.IsFatigued)
        {
            if (_combat.IsInCombat) _combat.SetFacing(lookRight);
            _anim.ResumeFatigueLoop();
        }
        else if (_combat.IsInCombat)
        {
            _combat.SetFacing(lookRight);
            ShowIdle();
        }
        else
        {
            HeroController.Instance?.SetIdleFacing(lookRight);
        }

        _activeHitCoroutine = null;

        if (smOwned && hs != null && hs.SM != null
            && hs.SM.CurrentPhase == HeroPhase.Flinching)
            hs.SM.TryTransitionTo(HeroPhase.Idle, "PlayHitAnimation end");
    }

    // =========================================================================
    // PARADE (2b) — anim corps + calque arme, puis retour a l idle de combat.
    // Appelee via la facade HeroCombat.PlayParry() depuis EnemyInstance a l impact.
    // Degats deja annules cote EnemyInstance ; ici c est purement visuel.
    // =========================================================================

    /// <summary>Parade MÊLÉE : face à l'attaquant via la règle unique (vers lui, ou miroir si
    /// aligné verticalement). Appelée par EnemyInstance à l'impact.</summary>
    public void PlayParry(EnemyInstance attacker)
    {
        if (!_combat.IsInCombat) return;   // parade = arme melee sortie
        _combat.FaceEnemy(attacker);
        StartCoroutine(PlayParryAnim(_combat.FaceDroite));
    }

    /// <summary>Parade d'une FLÈCHE (tir à distance) : le tireur n'est connu que par sa position,
    /// donc on oriente par le booléen (le cas miroir dx=0 ne concerne que le corps-à-corps).
    /// Appelée par ProjectileLauncher.</summary>
    public void PlayParry(bool attackFromRight)
    {
        if (!_combat.IsInCombat) return;
        _combat.SetFacing(attackFromRight);
        StartCoroutine(PlayParryAnim(attackFromRight));
    }

    private IEnumerator PlayParryAnim(bool lookRight)
    {
        Sprite[] body = _anim.ParryBody(lookRight);
        Sprite[] weapon = _anim.WeaponArr(lookRight, w => w.parryRight, w => w.parryLeft);
        _anim.SetWeaponVisible(true);

        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            if (HeroState.HeroIsDead) yield break;
            _anim.SetFrame(body, weapon, i);
            yield return new WaitForSeconds(_anim.ParryFrameTime);
        }

        ShowIdle();
    }

    // =========================================================================
    // API publique — COMBAT MELEE (appelee via la facade HeroCombat)
    // =========================================================================

    public void RequestAttack(EnemyInstance enemy)
    {
        if (_combat.IsAnimating) return;
        if (enemy == null || enemy.IsDead) return;
        if (StatusHolder.HeroIsCrouched) return;   // C8 : pas d'attaque accroupi (mode furtif)

        // S5 : l'attaque passe par le compteur « 1re action gratuite / suivantes payantes ».
        // En combo déplacement+attaque, le déplacement a déjà incrémenté le compteur → l'attaque
        // paie 1 ; en 1re action (attaque adjacente directe), elle est gratuite. À 0, on n'attaque
        // pas (le héros est de toute façon bloqué par l'épuisement).
        if (StaminaManager.Instance != null && !StaminaManager.Instance.ConsumeAttack())
            return;

        _currentEnemy = enemy;
        UpdateFacing(enemy);

        if (_activeHitCoroutine != null)
        {
            StopCoroutine(_activeHitCoroutine);
            _activeHitCoroutine = null;
        }

        if (!_combat.IsInCombat) StartCoroutine(DrawThenAttack(enemy));
        else StartCoroutine(JustAttack(enemy));
    }

    public void RequestFlee(System.Action onDone)
    {
        // C1-b : se déplacer en combat NE rengaine plus — l'épée reste en main.
        // La rengaine ne se fait qu'en fin de confrontation (indicateur blanc → OnThreatChanged).
        // (WaitThenSheath / SheathThenFlee conservés pour un usage futur éventuel.)
        onDone?.Invoke();
    }

    /// <summary>C1-b : réaffiche l'idle de COMBAT (corps + arme en main) après un pas en combat.</summary>
    public void ShowCombatIdle() => ShowIdle();

    // =========================================================================
    // Coroutines internes
    // =========================================================================

    private IEnumerator DrawThenAttack(EnemyInstance enemy)
    {
        _combat.SetLocked(true);
        _combat.SetInCombat(true);
        _anim.WeaponOut = false; // la sélection cède la main au combat

        // La dégaine fait apparaître l arme.
        _anim.SetWeaponVisible(true);
        Sprite[] drawBody = _anim.SwordDraw(_combat.FaceDroite);
        Sprite[] drawWeapon = _anim.WeaponArr(_combat.FaceDroite, w => w.drawRight, w => w.drawLeft);
        yield return StartCoroutine(_anim.PlayAnim(drawBody, drawWeapon, _anim.DrawFrameTime));

        _anim.SetCombatIdle(
            _anim.GetLast(_anim.SwordDraw(true)), _anim.GetLast(_anim.WeaponArr(true, w => w.drawRight, w => w.drawLeft)),
            _anim.GetLast(_anim.SwordDraw(false)), _anim.GetLast(_anim.WeaponArr(false, w => w.drawRight, w => w.drawLeft)));
        ShowIdle();

        yield return StartCoroutine(RunAttack(enemy));

        _combat.SetLocked(false);
        _combat.NotifyActionComplete();
    }

    private IEnumerator JustAttack(EnemyInstance enemy)
    {
        _combat.SetLocked(true);
        yield return StartCoroutine(RunAttack(enemy));
        _combat.SetLocked(false);
        _combat.NotifyActionComplete();
    }

    /// Attaque : joue corps + arme, inflige les dégâts à la frame de heurt,
    /// puis attend la fin de la réaction ennemie.
    private IEnumerator RunAttack(EnemyInstance enemy)
    {
        UpdateFacing(enemy);
        bool right = _combat.FaceDroite;

        Sprite[] body, weapon;
        float ft;
        int hitFrame;

        if (!_useAttack2Next)
        {
            body = _anim.SwordAttack1(right);
            weapon = _anim.WeaponArr(right, w => w.attack1Right, w => w.attack1Left);
            ft = _anim.Attack1FrameTime;
            hitFrame = _attack1HitFrame;
            _useAttack2Next = true;
        }
        else
        {
            body = _anim.SwordAttack2(right);
            weapon = _anim.WeaponArr(right, w => w.attack2Right, w => w.attack2Left);
            ft = _anim.Attack2FrameTime;
            hitFrame = _attack2HitFrame;
            _useAttack2Next = false;
        }

        int dmg = Mathf.Max(1, Equipment.Instance?.AttackDamage ?? 1);

        // Avancée vers l ennemi — axe VERTICAL uniquement (haut/bas), jamais gauche/droite :
        // le déplacement latéral est déjà porté par l animation. Corps + arme bougent
        // ensemble (l arme est un enfant du héros) donc restent collés.
        _lungeOrigin = transform.position;
        _lunging = true;
        float lungeDir = 0f;
        if (_attackLunge > 0f && enemy != null)
        {
            float dy = enemy.transform.position.y - _lungeOrigin.y;
            if (Mathf.Abs(dy) > 0.01f) lungeDir = Mathf.Sign(dy); // +1 au-dessus, -1 en dessous
        }

        // Joue l animation ; inflige les dégâts à hitFrame (1-based) pendant la frappe.
        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            _anim.SetFrame(body, weapon, i);

            if (lungeDir != 0f && n > 1)
            {
                // Aller-retour doux : 0 → pic → 0 sur toute l animation.
                float prog = (float)i / (n - 1);
                float off = Mathf.Sin(prog * Mathf.PI) * _attackLunge * lungeDir;
                transform.position = _lungeOrigin + new Vector3(0f, off, 0f);
            }

            if (i == hitFrame - 1 && enemy != null && !enemy.IsDead)
                enemy.ReceiveAttack(dmg);
            yield return new WaitForSeconds(ft);
        }

        transform.position = _lungeOrigin; // retour net à la case
        _lunging = false;

        ShowIdle();

        // Attendre la fin de la réaction ennemie (shake + flash) si encore en cours.
        if (enemy != null && !enemy.IsDead)
        {
            float timeout = 3f, elapsed = 0f;
            while (enemy != null && !enemy.IsDead && enemy.IsAnimating && elapsed < timeout)
            {
                elapsed += Time.deltaTime;
                yield return null;
            }
            if (elapsed >= timeout)
                Debug.LogWarning("[HeroMelee] RunAttack — timeout attente reaction ennemi");
            yield return WaitCache.Get(0.15f);
        }
    }

    private IEnumerator WaitThenSheath(System.Action onDone)
    {
        while (_combat.IsAnimating) yield return null;
        yield return StartCoroutine(SheathThenFlee(onDone));
    }

    private IEnumerator SheathThenFlee(System.Action onDone)
    {
        _combat.SetLocked(true);

        Sprite[] sheathBody = _anim.SwordSheath(_combat.FaceDroite);
        Sprite[] sheathWeapon = _anim.WeaponArr(_combat.FaceDroite, w => w.sheathRight, w => w.sheathLeft);
        yield return StartCoroutine(_anim.PlayAnim(sheathBody, sheathWeapon, _anim.SheathFrameTime));

        _combat.SetInCombat(false);
        _currentEnemy = null;
        _anim.WeaponOut = false;
        _anim.SetWeaponVisible(false); // arme rangée

        _combat.SetLocked(false);
        HeroController.Instance?.SetIdleSprite();

        onDone?.Invoke();
        // NotifyActionComplete déféré au déplacement (MoveAlongSegments).
    }

    private void UpdateFacing(EnemyInstance enemy)
    {
        // Source de vérité unique : regarde vers l'ennemi, et en MIROIR s'ils sont alignés
        // verticalement (dx=0). Corrige le cas « pile au-dessus/dessous » où l'ancien
        // enemy.x >= hero.x forçait toujours la droite (même sens que l'ennemi).
        _combat.FaceEnemy(enemy);
    }

    private void ShowIdle()
    {
        // 6m-2 : un dormeur ne reprend pas le sprite de combat tant qu il dort.
        if (_combat.IsSleeping) return;

        // 6k1b : un mort ne revient pas au repos de combat. Benoit avait vu le
        // heros reprendre le sprite idle en lancant une attaque : l action est
        // desormais refusee en amont, et si un autre chemin arrive jusqu ici, il
        // repose le cadavre au lieu de le relever.
        var hsDead = HeroState.Instance;
        if (hsDead != null && hsDead.IsDead) { _combat.ShowDeadIdle(); return; }

        _anim.ShowCombatIdle();   // porteur partage : affiche l'arme COURANTE (epee/arc/javelot)
    }

    // =========================================================================
    // Arrets (appeles par le coeur : StopCombatAnimations / ForceReset)
    // =========================================================================

    /// <summary>Coupe les anims de combat du melee (attaque + heurt).</summary>
    public void StopMelee()
    {
        StopAllCoroutines();
        _activeHitCoroutine = null;
    }

    /// <summary>Reset d urgence du melee : coupe tout, annule une avancee en cours
    /// (restaure la position), vide l ennemi courant et l enchainement attaque1/2.</summary>
    public void ForceResetMelee()
    {
        StopMelee();
        if (_lunging) { transform.position = _lungeOrigin; _lunging = false; }
        _currentEnemy = null;
        _useAttack2Next = false;
    }
}
