using UnityEngine;
using UnityEngine.InputSystem;
using System.Collections;
using System.Collections.Generic;

// =============================================================================
// Niveau de menace de combat — pilote la jauge ThreatIndicatorUI (bas-centre).
// Défini ici (et non dans un fichier séparé ni dans EventBus.cs) pour garantir
// qu'il est compilé avec le reste d'Assembly-CSharp, en namespace global comme
// les autres events (OnRunStarted, OnHeroActionComplete...).
//
// Du plus calme au plus dangereux (la barre rétrécit quand le danger monte) :
//   Sur        (blanc)  — hors combat / combat terminé, aucun ennemi ne perçoit
//   TourJoueur (bleu)   — combat engagé, c'est le tour du héros
//   Repere     (orange) — DÉTECTION : un ennemi vient de percevoir le héros
//   TourEnnemi (rouge)  — tour ennemi (toute sa durée)
// =============================================================================
public enum CombatThreatLevel
{
    Sur,
    TourJoueur,
    Repere,
    TourEnnemi
}

/// <summary>Publié par le TurnManager quand le niveau de menace change.</summary>
public struct OnThreatLevelChanged
{
    public CombatThreatLevel Level;
}

/// <summary>
/// TurnManager v13 FINAL — Cycle tour par tour STRICT + Watchdog Global.
///
/// Fonctionnalites :
///   - _ignoreNextHeroAction : fix double attaque a la revelation
///   - WaitHeroFullyIdle / WaitEnemyActionDone / WaitHeroFlinchDone
///   - ForceUnlockHero + Watchdog Global (Inactive + HeroTurn, pas EnemyTurn)
///   - CleanupEnemyTurn + filet EnsureUnlockAfterDelay
///
/// VERSION PROPRE : variables legacy _heroTurnEnteredAt/_heroTurnWatchdogLogged
/// supprimees, remplacees par _blockedSince/_watchdogLogged qui servent au
/// watchdog unifie.
///
/// JOUR 10 : migration FSM-first — utilise BeginUILock/EndUILock/EndCalc
/// (helpers du Jour 9) au lieu des setters booleens directs.
/// Le log de diagnostic fin de tour inclut CurrentPhase.
/// </summary>
public class TurnManager : MonoBehaviour
{
    public static TurnManager Instance { get; private set; }

    // =========================================================================
    // Inspector
    // =========================================================================

    [Header("=== Debug ===")]
    [SerializeField] private bool _logTurns = true;

    [Header("=== Pauses de transition (secondes) ===")]
    [Tooltip("Pause entre alerte et attaque")]
    [SerializeField, Range(0f, 2f)] private float _transitionAlertToAttack = 0.5f;

    [Tooltip("Pause entre la fin du flinch hero et l ennemi suivant")]
    [SerializeField, Range(0f, 2f)] private float _transitionHurtToNext = 0.5f;

    [Header("=== Tour ennemi — phase ALERTES (reveal mid-combat) ===")]
    [Tooltip("Phase ALERTES du tour ennemi (nouveaux ennemis reveles). " +
             "COCHE : toutes les alertes se jouent EN MEME TEMPS. " +
             "DECOCHE : une par une, dans l'ordre proche->loin. " +
             "Dans les deux cas la SALVE d'attaques suit, proche->loin.")]
    [SerializeField] private bool _revealAlertsSimultaneous = false;

    [Tooltip("Pause entre la fin du tour ennemi et le debut du tour hero")]
    [SerializeField, Range(0f, 1f)] private float _transitionToHeroTurn = 0.2f;

    [Header("=== Watchdog ===")]
    [Tooltip("Delai en Inactive avant force unlock si bloque (secondes)")]
    [SerializeField, Range(1f, 5f)] private float _watchdogInactiveDelay = 2f;

    [Tooltip("Delai en HeroTurn avant force unlock si bloque (secondes)")]
    [SerializeField, Range(0.5f, 3f)] private float _watchdogHeroTurnDelay = 1.5f;

    // =========================================================================
    // Etat
    // =========================================================================

    private TurnState _state = TurnState.Inactive;
    public TurnState State => _state;

    // ── Niveau de menace (pilote la jauge ThreatIndicatorUI) ──────────────────────
    private CombatThreatLevel _threat = CombatThreatLevel.Sur;
    public CombatThreatLevel ThreatLevel => _threat;

    private void SetThreat(CombatThreatLevel lvl)
    {
        if (_threat == lvl) return;
        _threat = lvl;
        EventBus.Publish(new OnThreatLevelChanged { Level = lvl });
    }

    // ── P1 : VIGILANCE TEMPS RÉEL (perception par case) ───────────────────────────
    // Couche vigilance : l'ensemble des ennemis qui perçoivent le héros À L'INSTANT est
    // recalculé à CHAQUE case traversée (OnHeroCellChanged) et à chaque changement de
    // tour (SetState). Il pilote la COULEUR de l'indicateur en temps réel. Les ACTIONS
    // ennemies (déplacement + attaque) restent, elles, dans le tour ennemi (couche action).
    private readonly List<EnemyInstance> _perceiving = new List<EnemyInstance>();
    private readonly List<EnemyInstance> _perceivingTmp = new List<EnemyInstance>();

    // Ennemis que la VIGILANCE a déjà alertés en temps réel (à l'entrée dans leur radius).
    // Le tour (intro + EnemyTurnSequence) consulte ce set pour NE PAS rejouer leur "!".
    // Retiré à la sortie de vue, vidé en fin de combat. Distinct de _introducedEnemies
    // (qui, lui, sert aussi au scan des nouveaux ennemis — ne pas le pré-remplir).
    private readonly HashSet<EnemyInstance> _vigilanceAlerted = new HashSet<EnemyInstance>();

    /// <summary>Au moins un ennemi perçoit le héros à l'instant ? (utile aussi pour la stamina)</summary>
    public bool HeroPerceived => _perceiving.Count > 0;

    /// <summary>Cet ennemi perçoit-il le héros à l'instant ? (lu par l'intro pour ne pas
    /// rejouer le "!" déjà montré par la vigilance temps réel.)</summary>
    public bool IsPerceiving(EnemyInstance ei) => ei != null && _perceiving.Contains(ei);

    /// <summary>S1/S2 — une case ARBITRAIRE est-elle perçue par au moins un ennemi MAINTENANT ?
    /// Même prédicat que RefreshPerception (dissimulation, type de comportement, case ennemie
    /// révélée, rayon via EnemyBehaviour.InPerception), mais pour une case donnée — ex. la case
    /// d'ARRIVÉE d'un pas, afin que le pas qui ENTRE dans un rayon compte comme « en confrontation ».</summary>
    public bool IsCellPerceived(Vector2Int cell)
    {
        if (StatusHolder.HeroIsHidden) return false;   // dissimulé → personne ne le voit
        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead || !ei.gameObject.activeInHierarchy) continue;
            var data = EnemyStats.DataOf(ei.Enemy);
            if (data == null) continue;
            if (data.behavior != EnemyBehaviorType.Melee
                && data.behavior != EnemyBehaviorType.Ranged
                && data.behavior != EnemyBehaviorType.FlyingMelee) continue;
            if (data.behavior != EnemyBehaviorType.FlyingMelee && !IsEnemyCellRevealed(ei)) continue;
            if (!EnemyBehaviour.InPerception(data.behavior,
                    cell.x - ei.GridX, cell.y - ei.GridY, data.perceptionRadius)) continue;
            return true;
        }
        return false;
    }

    /// <summary>Appelé par HeroController.SetGridPosition à CHAQUE case traversée.
    /// fireIndicators = true : c'est un DÉPLACEMENT du héros → on émet "!" / "?" + alerte.</summary>
    public void OnHeroCellChanged()
    {
        RefreshPerception(fireIndicators: true);
        ApplyThreatColor();
    }

    /// Recalcule l'ensemble des ennemis qui perçoivent le héros MAINTENANT (même logique
    /// que RefreshActiveEnemies, mais indépendante du tour). Si fireIndicators, émet en TEMPS
    /// RÉEL le "!" + pose d'alerte (ennemi qui vient de te voir) et le "?" (qui vient de te
    /// perdre) — réservé au déplacement du héros, pas aux transitions de tour.
    private void RefreshPerception(bool fireIndicators)
    {
        _perceivingTmp.Clear();
        var hero = HeroController.Instance;
        bool hidden = StatusHolder.HeroIsHidden;   // dissimulé (fumigène) → personne ne le voit
        if (hero != null && !hidden)
        {
            var hp = hero.GridPosition;
            foreach (var ei in EnemyInstance.All)
            {
                if (ei == null || ei.IsDead || !ei.gameObject.activeInHierarchy) continue;
                var data = EnemyStats.DataOf(ei.Enemy);
                if (data == null) continue;
                if (data.behavior != EnemyBehaviorType.Melee
                    && data.behavior != EnemyBehaviorType.Ranged
                    && data.behavior != EnemyBehaviorType.FlyingMelee) continue;
                if (data.behavior != EnemyBehaviorType.FlyingMelee && !IsEnemyCellRevealed(ei)) continue;
                if (!EnemyBehaviour.InPerception(data.behavior,
                        hp.x - ei.GridX, hp.y - ei.GridY, data.perceptionRadius)) continue;
                _perceivingTmp.Add(ei);
            }
        }

        if (fireIndicators)
        {
            // Entrées : dans le nouvel ensemble, pas dans l'ancien → bulle "!" (UI pure).
            // On note l'ennemi « alerté par la vigilance » pour que le tour ne redouble pas la bulle.
            // IMPORTANT : on NE lance PAS la POSE d'alerte ici (animation de l'ennemi) — la jouer en
            // temps réel pendant le déplacement entrait en conflit avec l'animation de combat de
            // l'ennemi à son tour (attaque avalée). La pose reste jouée au tour de l'ennemi.
            foreach (var ei in _perceivingTmp)
            {
                if (ei == null || _perceiving.Contains(ei)) continue;
                _vigilanceAlerted.Add(ei);
                ei.GetComponent<EnemyIndicators>()?.ShowAlert();   // "!" (bulle seule)
                // Le héros se TOURNE vers l'ennemi qui l'alerte (haut/bas/gauche/droite). Ne fire
                // qu'à l'ENTRÉE en perception ; le déplacement garde sinon son idle de destination.
                HeroController.Instance?.FaceEnemyForIdle(ei);
            }
            // Sorties : dans l'ancien, plus dans le nouveau → "?" (et on ré-arme l'alerte).
            foreach (var ei in _perceiving)
            {
                if (ei == null || _perceivingTmp.Contains(ei)) continue;
                _vigilanceAlerted.Remove(ei);
                ei.GetComponent<EnemyIndicators>()?.ShowLost();
            }
        }

        _perceiving.Clear();
        _perceiving.AddRange(_perceivingTmp);
    }

    /// Recalcule la couleur de l'indicateur à partir de (état de tour) + (perception temps réel).
    /// Priorité : rouge = tour ennemi ; BLEU = ton tour (prioritaire, même si repéré) ;
    /// orange = repéré HORS d'un tour actif (détection pendant l'exploration) ; blanc = sûr.
    private void ApplyThreatColor()
    {
        CombatThreatLevel lvl;
        if (_state == TurnState.EnemyTurn) lvl = CombatThreatLevel.TourEnnemi; // rouge : tour ennemi
        else if (_state == TurnState.HeroTurn) lvl = CombatThreatLevel.TourJoueur; // bleu : TON TOUR (prioritaire)
        else if (_perceiving.Count > 0) lvl = CombatThreatLevel.Repere;     // orange : repéré hors tour (détection)
        else lvl = CombatThreatLevel.Sur;        // blanc : sûr
        SetThreat(lvl);
    }

    /// Recalcul « silencieux » (transitions de tour) : met à jour la perception + la couleur
    /// SANS émettre de "!"/"?" (réservés au déplacement du héros).
    private void RecomputeThreat()
    {
        RefreshPerception(fireIndicators: false);
        ApplyThreatColor();
    }

    // ── Réaction parade / esquive (V1) ───────────────────────────────────────────
    // Le clic droit est capté GLOBALEMENT pendant le tour ennemi (Update) et
    // horodaté. À l'impact, EnemyInstance.EnemyAttack() appelle ConsumeReaction() :
    // réussite si le clic a eu lieu dans la fenêtre juste avant le coup.
    // Sous-étape 2a : capture + fenêtre + log seulement (aucun effet sur les dégâts).
    [Header("=== Réaction parade/esquive ===")]
    [Tooltip("Fenêtre (s) avant l'impact pour PARER (arme mêlée).")]
    [SerializeField] private float _paradeWindowSeconds = 0.35f;
    [Tooltip("Fenêtre (s) avant l'impact pour ESQUIVER (arc). Timing distinct de la parade.")]
    [SerializeField] private float _esquiveWindowSeconds = 0.45f;
    private float _lastReactionClickTime = -999f;

    // Anti-spam (jeu normal) : UN seul clic droit compte par attaque. La tentative est
    // ouverte par ArmReaction() au début de chaque attaque ennemie, fermée dès le premier
    // clic (ou à la résolution). Avec le cheat « parade facile », le spam reste autorisé.
    private bool _reactionAttemptUsed = true;   // fermée tant qu'aucune attaque n'a armé

    public float ParadeWindowSeconds => _paradeWindowSeconds;
    public float EsquiveWindowSeconds => _esquiveWindowSeconds;

    // ── Cheat « parade/esquive facile » (GameModeConfig) ──────────────────────
    private static bool EasyParryCheatOn()
        => GameModeConfig.Instance != null && GameModeConfig.Instance.CheatEasyParry;
    private static float EasyParryWindow()
        => GameModeConfig.Instance != null ? GameModeConfig.Instance.CheatParryWindowSeconds : 1f;

    /// <summary>
    /// Ouvre la tentative de réaction pour UNE attaque. Appelé au début de chaque animation
    /// d'attaque ennemie (mêlée) et au lancement d'une flèche ennemie (distance). En jeu normal,
    /// un seul clic droit comptera pour cette attaque (anti-spam) ; cliquer trop tôt grille la
    /// tentative. Avec le cheat « parade facile », le spam reste autorisé (voir Update).
    /// </summary>
    public void ArmReaction()
    {
        _lastReactionClickTime = -999f;
        _reactionAttemptUsed = false;
    }

    /// <summary>
    /// Appelé par EnemyInstance.EnemyAttack() (ou ProjectileLauncher) à l'instant d'impact, avec
    /// la fenêtre correspondant à l'arme en main (parade ou esquive). Renvoie true si le clic de
    /// réaction tombe dans la fenêtre. Fenêtre élargie + spam si le cheat « parade facile » est
    /// actif ; sinon fenêtre normale + une seule tentative par attaque. Consomme la tentative.
    /// </summary>
    public bool ConsumeReaction(float windowSeconds)
    {
        float window = EasyParryCheatOn() ? EasyParryWindow() : windowSeconds;
        bool ok = (_state == TurnState.EnemyTurn)
                  && (Time.time - _lastReactionClickTime) <= window;
        _lastReactionClickTime = -999f;   // tentative consommée
        _reactionAttemptUsed = true;      // refermée jusqu'au prochain ArmReaction (anti-spam)
        return ok;
    }
    public bool IsActive => _state != TurnState.Inactive;
    public bool IsHeroTurn => _state == TurnState.HeroTurn;

    public EnemyInstance CurrentAttacker { get; private set; }

    private readonly List<EnemyInstance> _activeEnemies = new List<EnemyInstance>();
    private readonly HashSet<EnemyInstance> _previousActive = new HashSet<EnemyInstance>();
    private readonly List<EnemyInstance> _pendingNewEnemies = new List<EnemyInstance>();
    private readonly HashSet<EnemyInstance> _introducedEnemies = new HashSet<EnemyInstance>();

    private bool _ignoreNextHeroAction = false;
    private Coroutine _pendingActivation;
    private bool _enemyTurnRunning;
    private Coroutine _exhaustPassCo;   // S3bis : auto-pass du tour heros epuise

    // Watchdog unifie (Inactive + HeroTurn)
    private float _blockedSince = -1f;
    private bool _watchdogLogged = false;

    // =========================================================================
    // Lifecycle
    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        Debug.Log("[TurnManager] Awake — Instance OK");
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnCellsRevealed>(OnCellsRevealed);
        EventBus.Subscribe<OnHeroActionComplete>(OnHeroActionDone);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnCellsRevealed>(OnCellsRevealed);
        EventBus.Unsubscribe<OnHeroActionComplete>(OnHeroActionDone);
    }

    // =========================================================================
    // Watchdog Global — detecte les blocages en Inactive ET HeroTurn
    // =========================================================================

    private void Update()
    {
        // Capture du clic droit de REACTION pendant le tour ennemi (parade/esquive).
        // On mémorise seulement l'instant du clic ; l'impact (EnemyAttack) décidera s'il
        // tombe dans la fenêtre. Clic droit = réaction, JAMAIS drapeau pendant le combat
        // (le drapeau est gated côté CellViewBase par le ThreatLevel).
        if (_state == TurnState.EnemyTurn)
        {
            var mouse = Mouse.current;
            // S3 (fatigue) : épuisé → ni parade ni esquive. On ignore complètement le clic droit.
            if (mouse != null && mouse.rightButton.wasPressedThisFrame
                && !StatusHolder.HeroActionsBlocked)
            {
                if (EasyParryCheatOn())
                {
                    // Cheat : spam autorisé — chaque clic rafraîchit l'horodatage.
                    _lastReactionClickTime = Time.time;
                }
                else if (!_reactionAttemptUsed)
                {
                    // Jeu normal : un seul clic compte par attaque. Trop tôt = tentative grillée,
                    // pas de re-clic possible pour cette attaque.
                    _lastReactionClickTime = Time.time;
                    _reactionAttemptUsed = true;
                }
            }
        }

        // Pas de watchdog pendant EnemyTurn (le hero DOIT etre locked)
        if (_state == TurnState.EnemyTurn) return;

        var hs = HeroState.Instance;
        if (hs == null) return;

        // 6k1b : un heros MORT est bloque par construction. Sans cette sortie, le
        // chien de garde appelait ForceUnlockHero sur un cadavre et lui rendait
        // ses actions quelques secondes apres sa mort.
        if (hs.IsDead) { ResetWatchdog(); return; }

        // Hero peut agir → pas de blocage
        if (hs.CanMove) { ResetWatchdog(); return; }

        // Action legitime en cours → pas de blocage
        if (hs.IsMoving || hs.IsJumping) { ResetWatchdog(); return; }

        var hc = HeroCombat.Instance;
        if (hc != null && hc.IsAnimating) { ResetWatchdog(); return; }
        if (hc != null && hc.IsFlinching) { ResetWatchdog(); return; }

        // Blocage detecte : demarrer le compte a rebours
        if (_blockedSince < 0f) _blockedSince = Time.time;

        float threshold = (_state == TurnState.HeroTurn)
            ? _watchdogHeroTurnDelay
            : _watchdogInactiveDelay;

        if (Time.time - _blockedSince < threshold) return;

        if (!_watchdogLogged)
        {
            Debug.LogWarning($"<color=#FFAA00>[TurnManager]</color> WATCHDOG — " +
                             $"hero bloque depuis {Time.time - _blockedSince:F1}s " +
                             $"(state={_state} Phase={hs.CurrentPhase} " +
                             $"IsUILocked={hs.IsUILocked} IsCalculating={hs.IsCalculating})");
            _watchdogLogged = true;
        }

        ForceUnlockHero($"watchdog {_state}");
        ResetWatchdog();
    }

    private void ResetWatchdog()
    {
        _blockedSince = -1f;
        _watchdogLogged = false;
    }

    // =========================================================================
    // Activation — sur revelation d ennemi
    // =========================================================================

    private void OnCellsRevealed(OnCellsRevealed evt)
    {
        var gmc = GameModeConfig.Instance;
        if (gmc != null && !gmc.CombatEnabled) return;

        if (_state != TurnState.Inactive)
        {
            StartCoroutine(QueueNewEnemiesFromReveal());
            return;
        }

        if (_pendingActivation == null)
            _pendingActivation = StartCoroutine(DelayedActivationCheck());
    }

    private IEnumerator QueueNewEnemiesFromReveal()
    {
        yield return null;

        var hero = HeroController.Instance;
        if (hero == null) yield break;
        var heroPos = hero.GridPosition;

        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead) continue;
            if (_activeEnemies.Contains(ei)) continue;
            if (_pendingNewEnemies.Contains(ei)) continue;
            if (_introducedEnemies.Contains(ei)) continue;
            if (!ei.gameObject.activeInHierarchy) continue;   // 6k1b : voir RefreshActiveEnemies

            // 6k1b : l ARBITRE (identifiant d abord), plus Get(EnemyType) qui
            // renvoie la PREMIERE entree du type — donc les mauvaises donnees pour
            // toute variante distinguee par identifiant.
            var data = EnemyStats.DataOf(ei.Enemy);
            if (data == null) continue;
            // Melee, Ranged ET Flying entrent dans le combat tour par tour (Magic/Passive : plus tard)
            if (data.behavior != EnemyBehaviorType.Melee
                && data.behavior != EnemyBehaviorType.Ranged
                && data.behavior != EnemyBehaviorType.FlyingMelee) continue;

            // Un ennemi encore CACHE (ex. pre-place sous un arbre) n entre pas en combat tant
            // que sa case n est pas revelee. EXCEPTION volant : un volant n EXISTE (spawn) qu une
            // fois revele ; ensuite il VOLE au-dessus des cases non revelees sans redevenir cache
            // → on ne le retire JAMAIS du combat pour ca (sinon il gele sur une case non revelee).
            if (data.behavior != EnemyBehaviorType.FlyingMelee
                && !IsEnemyCellRevealed(ei)) continue;

            // Perception selon le comportement : losange (Manhattan) pour melee/ranged, forme
            // volante (carre Chebyshev a coins coupes) pour flying. C est le champ de vision.
            // EXCEPTION : un ennemi marqué pour une ENQUÊTE (touché à distance hors perception)
            // est admis même hors perception, le temps de jouer son unique tour d enquête.
            var behPerc = ei.GetComponent<EnemyBehaviour>();
            bool investigating = behPerc != null && behPerc.HasInvestigation;
            // Chantier ③ 3c : etait SmokeEffect.IsHeroHidden(). NOTER l asymetrie,
            // conservee telle quelle : on teste la DISSIMULATION du heros mais PAS
            // la cecite de cet ennemi. Un ennemi aveugle entre donc bien en combat,
            // il reste simplement passif a son tour (voir EnemyBehaviour.TakeTurn).
            if (!investigating && (StatusHolder.HeroIsHidden || !EnemyBehaviour.InPerception(
                    data.behavior, heroPos.x - ei.GridX, heroPos.y - ei.GridY,
                    data.perceptionRadius))) continue;

            Log("Nouvel ennemi en combat : " + (data.displayName ?? ei.EnemyType.ToString()));
            _pendingNewEnemies.Add(ei);
        }
    }

    private IEnumerator DelayedActivationCheck()
    {
        yield return null;

        // IMPORTANT : on GARDE _pendingActivation non-null pendant TOUT le check (jusqu au
        // finally). OnHeroActionDone est ainsi bloque par son garde (_pendingActivation != null)
        // et ne peut PAS reactiver le combat en parallele pendant qu on attend l idle du heros.
        // C etait la cause du DOUBLE TIR a la revelation (OnHeroActionDone activait ET DAC
        // activait). Plus besoin du flag _ignoreNextHeroAction : ce garde suffit.
        try
        {
            if (_state != TurnState.Inactive) yield break;

            if (!HasActiveEnemy())
            {
                Log("Check activation → aucun ennemi actif");
                yield break;
            }

            yield return StartCoroutine(WaitHeroFullyIdle());
            if (_state != TurnState.Inactive) yield break; // re-check apres l attente

            bool heroAdjacent = IsHeroAdjacentToActiveEnemy();
            if (heroAdjacent) Log("Heros ADJACENT → ennemis jouent d abord");

            // Initiative d eclaireur : si un ennemi ACTIF porte le marqueur (pose par
            // ArcherWatcher), les ennemis jouent EN PREMIER ("!" + une attaque), meme a distance.
            bool revealInitiative = AnyActiveEnemyHasRevealInitiative();
            if (revealInitiative) Log("Initiative de revelation → ennemis jouent d abord");

            // FLYING : un volant JOUE TOUJOURS a sa revelation ("!" + action complete), sans
            // condition d eclaireur (c est un animal rapide qui fond sur le heros des qu il
            // apparait). Sans ca, un volant revele non colle se contentait d alerter puis
            // attendait le tour suivant → "parfois il ne reagit pas".
            bool flyingReveal = AnyActiveEnemyIsFlying();
            if (flyingReveal) Log("Volant revele → ennemis jouent d abord");

            // Enquête : un ennemi touché à distance hors perception joue son tour « ! » d abord.
            bool investigation = AnyActiveEnemyHasInvestigation();
            if (investigation) Log("Enquête (touché hors perception) → ennemis jouent d abord");

            yield return StartCoroutine(
                ActivateCombatWithIndicators(
                    enemyTurnFirst: heroAdjacent || revealInitiative || flyingReveal || investigation));
        }
        finally
        {
            _pendingActivation = null;
        }
    }

    private IEnumerator ActivateCombatWithIndicators(bool enemyTurnFirst = false)
    {
        Log("Combat active — " + _activeEnemies.Count + " ennemi(s)"
            + (enemyTurnFirst ? " (ennemis d abord)" : ""));

        // C8.1 : le combat s'active = le héros est REPÉRÉ. S'il était accroupi (furtif), il se
        // relève d'office (l'accroupissement n'existe qu'en mode libre). Le retrait du statut
        // déclenchera l'anim « se relever » (C8.2).
        if (StatusHolder.HeroIsCrouched) StatusHolder.StandUp();

        // P1 : la couleur découle de la perception temps réel (le héros est forcément perçu
        // ici, puisque le combat s'active). RecomputeThreat → orange si vu.
        RecomputeThreat();

        _previousActive.Clear();
        foreach (var ei in _activeEnemies)
            if (ei != null && !ei.IsDead) _previousActive.Add(ei);

        if (enemyTurnFirst)
        {
            yield return StartCoroutine(EnemyTurnSequence(playAlertFirst: true));
        }
        else
        {
            for (int i = 0; i < _activeEnemies.Count; i++)
            {
                var ei = _activeEnemies[i];
                if (ei == null || ei.IsDead) continue;
                var beh = ei.GetComponent<EnemyBehaviour>();
                if (beh == null) continue;

                _introducedEnemies.Add(ei);

                var co = new List<Coroutine>();
                // P1b : si la vigilance a déjà montré la bulle "!" (à l'entrée du radius), on ne
                // la redouble pas ici — mais on JOUE quand même la pose d'alerte au tour (elle ne
                // peut pas être jouée en temps réel sans casser l'animation de combat).
                if (!_vigilanceAlerted.Contains(ei))
                    co.Add(StartCoroutine(beh.ShowIntroIndicatorAndWait()));
                co.Add(StartCoroutine(beh.PlayAlertPose()));
                foreach (var c in co) yield return c;

                if (i < _activeEnemies.Count - 1)
                    yield return WaitCache.Get(0.2f);
            }

            SetState(TurnState.HeroTurn);
        }
    }

    // =========================================================================
    // Cycle de tours
    // =========================================================================

    private void OnHeroActionDone(OnHeroActionComplete evt)
    {
        if (_ignoreNextHeroAction)
        {
            _ignoreNextHeroAction = false;
            Log("OnHeroActionComplete IGNORE (deplacement de revelation)");
            return;
        }

        if (_state == TurnState.Inactive)
        {
            var gmc = GameModeConfig.Instance;
            if (gmc != null && !gmc.CombatEnabled) return;
            if (_pendingActivation != null) return;

            if (HasActiveEnemy())
            {
                Log("Reactivation combat — " + _activeEnemies.Count + " ennemi(s)");
                StartCoroutine(ActivateCombatWithIndicators(enemyTurnFirst: true));
            }
            return;
        }

        if (_state != TurnState.HeroTurn) return;
        if (_enemyTurnRunning) return;

        // P1 : le héros a pu FUIR hors de toute perception pendant son action (déplacement +
        // sauts regroupés en UNE action). On revérifie la perception AVANT de lancer le tour
        // ennemi : si plus aucun ennemi ne le perçoit (hors enquête), le combat se termine →
        // retour en mode libre (blanc), SANS tour ennemi ni verrou (plus de blocage inutile).
        if (!HasActiveEnemy())
        {
            Log("Fuite reussie — plus d ennemi actif → fin de combat (pas de tour ennemi)");
            _introducedEnemies.Clear();
            _vigilanceAlerted.Clear();
            SetState(TurnState.Inactive);
            return;
        }

        var hs = HeroState.Instance;
        if (hs != null) hs.BeginUILock("TurnManager.OnHeroActionDone");

        Log("Action hero terminee → lancement tour ennemi");
        StartCoroutine(EnemyTurnSequence(playAlertFirst: false));
    }

    /// <summary>Alerte d'un ennemi : bulle "!" (si showBubble) PUIS pose d'alerte, dans cet
    /// ordre. Utilisee par la phase ALERTES — lancee en parallele (toutes en meme temps) ou
    /// attendue une par une selon _revealAlertsSimultaneous.</summary>
    private IEnumerator AlertSequence(EnemyBehaviour beh, bool showBubble)
    {
        if (beh == null) yield break;
        if (showBubble) yield return StartCoroutine(beh.ShowIntroIndicatorAndWait());
        yield return StartCoroutine(beh.PlayAlertPose());
    }

    private IEnumerator EnemyTurnSequence(bool playAlertFirst = false)
    {
        SetState(TurnState.EnemyTurn);

        var safety = StartCoroutine(EnsureUnlockAfterDelay(15f));
        var hs = HeroState.Instance;
        if (hs != null) hs.BeginUILock("TurnManager.EnemyTurnSequence start");

        _enemyTurnRunning = true;

        yield return StartCoroutine(WaitHeroFullyIdle());

        RefreshActiveEnemies();

        // Integrer les nouveaux ennemis reveles mid-combat : on les AJOUTE a l actif SANS
        // montrer leur alerte ici. L alerte ("!") + l action se feront ENSEMBLE, un ennemi a
        // la fois, dans la boucle plus bas (ordre du plus proche au plus lointain). On ne les
        // marque donc PAS introduits ici → ils afficheront leur "!" juste avant d agir.
        if (_pendingNewEnemies.Count > 0)
        {
            Log("Integration de " + _pendingNewEnemies.Count + " nouvel(aux) ennemi(s)");
            for (int p = 0; p < _pendingNewEnemies.Count; p++)
            {
                var newEi = _pendingNewEnemies[p];
                if (newEi == null || newEi.IsDead) continue;
                if (!_activeEnemies.Contains(newEi))
                    _activeEnemies.Add(newEi);
            }
            _pendingNewEnemies.Clear();
        }

        // Perte de vue avant action
        var lostSight = new List<EnemyInstance>();
        foreach (var prev in _previousActive)
        {
            if (prev == null || prev.IsDead) continue;
            if (!_activeEnemies.Contains(prev))
                lostSight.Add(prev);
        }
        if (lostSight.Count > 0)
        {
            Log("Perte de vue — " + lostSight.Count + " ennemi(s)");
            var co = new List<Coroutine>();
            foreach (var ei in lostSight)
            {
                _introducedEnemies.Remove(ei);
                // Pas de "?" bleu si la perte de vue vient d un AVEUGLEMENT ou d une
                // DISSIMULATION : il ne nous a pas vraiment remarque -> rien a "perdre".
                // Chantier ③ 3c : statuts, plus SmokeEffect.IsBlinded/IsHeroHidden.
                if (ei.IsBlinded || StatusHolder.HeroIsHidden) continue;
                var beh = ei.GetComponent<EnemyBehaviour>();
                if (beh != null) co.Add(StartCoroutine(beh.ShowLostIndicatorAndWait()));
            }
            foreach (var c in co) yield return c;
        }

        _previousActive.Clear();
        foreach (var ei in _activeEnemies)
            if (ei != null && !ei.IsDead) _previousActive.Add(ei);

        // Ordre d action : du PLUS PROCHE au plus lointain (Chebyshev). Le tour se joue ensuite
        // en DEUX phases : (1) ALERTES des nouveaux reveles, (2) SALVE d attaques. Les deux phases
        // parcourent cette meme liste triee proche->loin.
        _activeEnemies.RemoveAll(e => e == null || e.IsDead);
        var heroSort = HeroController.Instance;
        if (heroSort != null)
        {
            var hp = heroSort.GridPosition;
            _activeEnemies.Sort((a, b) =>
            {
                int da = Mathf.Max(Mathf.Abs(hp.x - a.GridX), Mathf.Abs(hp.y - a.GridY));
                int db = Mathf.Max(Mathf.Abs(hp.x - b.GridX), Mathf.Abs(hp.y - b.GridY));
                return da.CompareTo(db);
            });
        }

        Log("Tour ennemi — " + _activeEnemies.Count + " ennemi(s)"
            + (playAlertFirst ? " (avec alerte)" : ""));

        if (_activeEnemies.Count == 0)
        {
            Log("Plus d ennemi → mode libre");
            if (safety != null) StopCoroutine(safety);
            CleanupEnemyTurn(hs);
            SetState(TurnState.Inactive);
            yield break;
        }

        // ─────────────────────────────────────────────────────────────────────────
        // PHASE 1 — ALERTES. Tous les ennemis qui alertent CE tour (nouveaux reveles, non
        // encore introduits ET qui PERCOIVENT) jouent leur "!" + pose AVANT toute attaque,
        // dans l'ordre proche->loin. Les anciens deja introduits ne realertent pas. Un ennemi
        // qui ne percoit pas (aveugle / heros dissimule) reste non-introduit et alertera plus
        // tard. La bulle "!" deja montree par la vigilance (P1b) n'est pas redoublee ; la POSE
        // se joue bien ici. Mode selon _revealAlertsSimultaneous : une par une, ou toutes
        // ensemble.
        // ─────────────────────────────────────────────────────────────────────────
        var alertAll = new List<Coroutine>();
        bool anyAlert = false;
        for (int i = 0; i < _activeEnemies.Count; i++)
        {
            var ei = _activeEnemies[i];
            if (ei == null || ei.IsDead) continue;
            var beh = ei.GetComponent<EnemyBehaviour>();
            if (beh == null) continue;

            bool canPerceive = !ei.IsBlinded && !StatusHolder.HeroIsHidden;
            if (_introducedEnemies.Contains(ei) || !canPerceive) continue;

            _introducedEnemies.Add(ei);
            anyAlert = true;
            bool showBubble = !_vigilanceAlerted.Contains(ei);

            if (_revealAlertsSimultaneous)
                alertAll.Add(StartCoroutine(AlertSequence(beh, showBubble)));   // toutes en meme temps
            else
                yield return StartCoroutine(AlertSequence(beh, showBubble));    // une par une, proche->loin
        }
        if (_revealAlertsSimultaneous)
            foreach (var c in alertAll) yield return c;   // attendre la fin de TOUTES les alertes

        // Pause UNIQUE alerte -> salve (au lieu d'une par ennemi), seulement si au moins un a alerte.
        if (anyAlert && _transitionAlertToAttack > 0f)
            yield return new WaitForSeconds(_transitionAlertToAttack);

        // ─────────────────────────────────────────────────────────────────────────
        // PHASE 2 — SALVE. Chaque ennemi attaque, proche->loin, en sequence stricte.
        // ─────────────────────────────────────────────────────────────────────────
        for (int i = 0; i < _activeEnemies.Count; i++)
        {
            var ei = _activeEnemies[i];
            if (ei == null || ei.IsDead) continue;

            var beh = ei.GetComponent<EnemyBehaviour>();
            if (beh == null) continue;

            // S6 : si le héros a récupéré un point EN PLEINE SALVE (ex. régén 30 s tombée entre
            // deux ennemis), on laisse l'anim de SORTIE de fatigue se jouer AVANT que cet ennemi
            // agisse — « d'abord faire l'action de sortie épuisement ». N'affecte pas l'ordre
            // alertes/salve : c'est une simple attente insérée en tête d'itération.
            while (HeroCombat.Instance != null && HeroCombat.Instance.IsFatigueExiting)
                yield return null;

            CurrentAttacker = ei;

            yield return StartCoroutine(beh.TakeTurn());
            beh.ConsumeRevealInitiative(); // l initiative de revelation est jouee → une seule fois

            yield return StartCoroutine(WaitEnemyActionDone(ei));
            yield return StartCoroutine(WaitHeroFlinchDone());

            CurrentAttacker = null;

            if (i < _activeEnemies.Count - 1)
            {
                if (_transitionHurtToNext > 0f)
                    yield return new WaitForSeconds(_transitionHurtToNext);
            }
        }

        if (safety != null) StopCoroutine(safety);

        yield return StartCoroutine(WaitHeroFlinchDone());

        // JOUR 10 : log diagnostic enrichi avec Phase=
        var hc = HeroCombat.Instance;
        Log("Fin tour ennemi"
            + " Phase=" + (hs != null ? hs.CurrentPhase.ToString() : "?")
            + " UILocked=" + (hs != null ? hs.IsUILocked.ToString() : "?")
            + " Moving=" + (hs != null ? hs.IsMoving.ToString() : "?")
            + " Flinch=" + (hc != null ? hc.IsFlinching.ToString() : "?")
            + " CanMove=" + (hs != null ? hs.CanMove.ToString() : "?"));

        EventBus.Publish(new OnEnemyTurnComplete());
        EnemyRoamingSystem.Instance?.NotifyCombatTurnComplete();

        // Refresh post-tour
        RefreshActiveEnemies();

        var lostAfterTurn = new List<EnemyInstance>();
        foreach (var prev in _previousActive)
        {
            if (prev == null || prev.IsDead) continue;
            if (!_activeEnemies.Contains(prev))
                lostAfterTurn.Add(prev);
        }
        if (lostAfterTurn.Count > 0)
        {
            var postCo = new List<Coroutine>();
            foreach (var ei in lostAfterTurn)
            {
                _introducedEnemies.Remove(ei);
                // Chantier ③ 3c : statuts, plus SmokeEffect.IsBlinded/IsHeroHidden.
                if (ei.IsBlinded || StatusHolder.HeroIsHidden) continue;
                var beh = ei.GetComponent<EnemyBehaviour>();
                if (beh != null) postCo.Add(StartCoroutine(beh.ShowLostIndicatorAndWait()));
            }
            foreach (var c in postCo) yield return c;
        }

        _previousActive.Clear();
        foreach (var ei in _activeEnemies)
            if (ei != null && !ei.IsDead) _previousActive.Add(ei);

        if (_transitionToHeroTurn > 0f)
            yield return new WaitForSeconds(_transitionToHeroTurn);

        CleanupEnemyTurn(hs);

        if (_activeEnemies.Count == 0)
        {
            Log("Plus d ennemi → mode libre");
            _introducedEnemies.Clear();
            _vigilanceAlerted.Clear();
            SetState(TurnState.Inactive);
        }
        else
        {
            SetState(TurnState.HeroTurn);
        }
    }

    // =========================================================================
    // Attentes strictes
    // =========================================================================

    private IEnumerator WaitHeroFullyIdle()
    {
        var hs = HeroState.Instance;
        var hc = HeroCombat.Instance;
        float timeout = 5f;
        float elapsed = 0f;

        while (elapsed < timeout)
        {
            bool busy = false;

            if (hs != null && hs.IsMoving) busy = true;
            if (hc != null && hc.IsFlinching) busy = true;
            if (hc != null && hc.IsAnimating) busy = true;

            if (!busy)
            {
                foreach (var ei in EnemyInstance.All)
                {
                    if (ei != null && !ei.IsDead && ei.IsAnimating)
                    { busy = true; break; }
                }
            }

            if (!busy) yield break;

            elapsed += Time.deltaTime;
            yield return null;
        }

        Log("WARN: WaitHeroFullyIdle timeout (5s)");
    }

    private IEnumerator WaitEnemyActionDone(EnemyInstance ei)
    {
        if (ei == null || ei.IsDead) yield break;

        yield return null;

        float timeout = 3f;
        float elapsed = 0f;

        while (ei != null && !ei.IsDead && elapsed < timeout)
        {
            bool atOriginalPos = Vector3.Distance(ei.transform.position, ei.OriginalPos) < 0.01f;
            if (atOriginalPos) yield break;

            elapsed += Time.deltaTime;
            yield return null;
        }

        if (elapsed >= timeout)
            Log("WARN: WaitEnemyActionDone timeout (3s) pour " + ei.EnemyType);
    }

    private IEnumerator WaitHeroFlinchDone()
    {
        var hc = HeroCombat.Instance;
        if (hc == null || !hc.IsFlinching) yield break;

        Log("Attente fin flinch hero...");
        float timeout = 2f;
        float elapsed = 0f;
        while (hc != null && hc.IsFlinching && elapsed < timeout)
        {
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (elapsed >= timeout)
            Log("WARN: flinch timeout (2s)");
    }

    // =========================================================================
    // Helpers : unlock + cleanup
    // =========================================================================

    /// <summary>
    /// JOUR 10 : utilise les helpers EndUILock et EndCalc (Jour 9) au lieu
    /// des setters booleens directs, pour tracer la raison dans les logs FSM.
    /// </summary>
    private void ForceUnlockHero(string reason)
    {
        var hs = HeroState.Instance;
        if (hs == null) return;

        bool wasLocked = hs.IsUILocked;
        bool wasCalc = hs.IsCalculating;

        hs.EndUILock("TurnManager.ForceUnlockHero " + reason);
        hs.EndCalc("TurnManager.ForceUnlockHero " + reason);

        if (wasLocked || wasCalc)
        {
            Debug.Log($"<color=#00FF88>[TurnManager]</color> ForceUnlockHero [{reason}] " +
                      $"IsUILocked={wasLocked}→false IsCalculating={wasCalc}→false");
        }
    }

    /// <summary>
    /// JOUR 10 : utilise EndUILock (Jour 9) au lieu de IsUILocked = false.
    /// </summary>
    private void CleanupEnemyTurn(HeroState hs)
    {
        CurrentAttacker = null;
        _enemyTurnRunning = false;

        if (hs != null) hs.EndUILock("TurnManager.CleanupEnemyTurn");

        var hc = HeroCombat.Instance;
        if (hc != null && hc.IsFlinching)
        {
            Log("WARN: HeroCombat en flinch — ForceReset");
            hc.ForceReset();
        }
    }

    // =========================================================================
    // Gestion des ennemis actifs
    // =========================================================================

    private void RefreshActiveEnemies()
    {
        _activeEnemies.Clear();

        var hero = HeroController.Instance;
        if (hero == null) return;
        var heroPos = hero.GridPosition;

        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead) continue;

            // 6k1b, cause n2 des ennemis muets : All garde les ennemis des AUTRES
            // couches, que ApplyLayerVisibility a desactives (surface pendant une
            // visite de grotte). Un GameObject inactif ne peut pas demarrer de
            // coroutine : il entrait dans la liste et restait muet a son tour.
            // Le test porte sur l incapacite prouvee d agir, pas sur la couche —
            // aucun ennemi capable d agir n est donc exclu.
            if (!ei.gameObject.activeInHierarchy) continue;

            // 6k1b, cause n1 : EnemyDatabase.Get(CellContent) renvoie la PREMIERE
            // entree portant ce type. Deux variantes du meme type distinguees par
            // identifiant — tout l objet du chantier ④ — recevaient donc le rayon
            // de perception et le comportement de la variante n1. L overlay de
            // survol, lui, lit EnemyStats.DataOf : Benoit voyait le bon losange et
            // le jeu appliquait l autre. D ou « je suis dans son rayon et il ne
            // fait rien ». Et si l enum n a aucune entree, data == null sortait
            // l ennemi du combat en silence.
            var data = EnemyStats.DataOf(ei.Enemy);
            if (data == null) continue;
            // Melee, Ranged ET Flying entrent dans le combat tour par tour (Magic/Passive : plus tard)
            if (data.behavior != EnemyBehaviorType.Melee
                && data.behavior != EnemyBehaviorType.Ranged
                && data.behavior != EnemyBehaviorType.FlyingMelee) continue;

            // Un ennemi encore CACHE (ex. pre-place sous un arbre) n est pas actif tant que sa
            // case n est pas revelee. EXCEPTION volant : il n existe qu une fois revele et vole
            // ensuite au-dessus des cases non revelees → on ne le retire jamais pour ca (sinon il
            // gele sur une case non revelee ; l ennemi cache DESSOUS, lui, n est pas encore spawn).
            if (data.behavior != EnemyBehaviorType.FlyingMelee
                && !IsEnemyCellRevealed(ei)) continue;

            // Perception selon le comportement : losange (Manhattan) pour melee/ranged, forme
            // volante (carre Chebyshev a coins coupes) pour flying. C est le champ de vision.
            // EXCEPTION : un ennemi marqué pour une ENQUÊTE (touché à distance hors perception)
            // est admis même hors perception, le temps de jouer son unique tour d enquête.
            var behPerc = ei.GetComponent<EnemyBehaviour>();
            bool investigating = behPerc != null && behPerc.HasInvestigation;
            // Chantier ③ 3c : etait SmokeEffect.IsHeroHidden(). NOTER l asymetrie,
            // conservee telle quelle : on teste la DISSIMULATION du heros mais PAS
            // la cecite de cet ennemi. Un ennemi aveugle entre donc bien en combat,
            // il reste simplement passif a son tour (voir EnemyBehaviour.TakeTurn).
            if (!investigating && (StatusHolder.HeroIsHidden || !EnemyBehaviour.InPerception(
                    data.behavior, heroPos.x - ei.GridX, heroPos.y - ei.GridY,
                    data.perceptionRadius))) continue;

            _activeEnemies.Add(ei);
        }
    }

    /// <summary>Case de l ennemi revelee sur la grille active ? (hidden = pre-place sous arbre).</summary>
    private bool IsEnemyCellRevealed(EnemyInstance ei)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) return true; // pas de grille exposee → ne pas bloquer
        var cell = grid.GetCell(ei.GridX, ei.GridY);
        return cell == null || cell.IsRevealed;
    }

    /// <summary>Au moins un ennemi ACTIF porte le marqueur d initiative de revelation
    /// (pose par ArcherWatcher) ? → les ennemis jouent d abord ("!" + une attaque).</summary>
    private bool AnyActiveEnemyHasRevealInitiative()
    {
        foreach (var ei in _activeEnemies)
        {
            if (ei == null || ei.IsDead) continue;
            var beh = ei.GetComponent<EnemyBehaviour>();
            if (beh != null && beh.HasRevealInitiative) return true;
        }
        return false;
    }

    /// <summary>Au moins un ennemi ACTIF est un volant (FlyingMelee) ? → a la revelation,
    /// les ennemis jouent d abord ("!" + action), sans condition d eclaireur.</summary>
    private bool AnyActiveEnemyIsFlying()
    {
        foreach (var ei in _activeEnemies)
        {
            if (ei == null || ei.IsDead) continue;
            var data = EnemyStats.DataOf(ei.Enemy);   // 6k1b : arbitre
            if (data != null && data.behavior == EnemyBehaviorType.FlyingMelee) return true;
        }
        return false;
    }

    /// <summary>Au moins un ennemi ACTIF porte un marqueur d ENQUÊTE (touché à distance hors
    /// perception) ? → les ennemis jouent d abord pour enchaîner le tour d enquête.</summary>
    private bool AnyActiveEnemyHasInvestigation()
    {
        foreach (var ei in _activeEnemies)
        {
            if (ei == null || ei.IsDead) continue;
            var beh = ei.GetComponent<EnemyBehaviour>();
            if (beh != null && beh.HasInvestigation) return true;
        }
        return false;
    }

    private bool HasActiveEnemy()
    {
        RefreshActiveEnemies();
        return _activeEnemies.Count > 0;
    }

    private bool IsHeroAdjacentToActiveEnemy()
    {
        var hero = HeroController.Instance;
        if (hero == null) return false;
        var heroPos = hero.GridPosition;

        foreach (var ei in _activeEnemies)
        {
            if (ei == null || ei.IsDead) continue;
            int cheby = Mathf.Max(
                Mathf.Abs(heroPos.x - ei.GridX),
                Mathf.Abs(heroPos.y - ei.GridY));
            if (cheby <= 1) return true;
        }
        return false;
    }

    // =========================================================================
    // Changement d etat
    // =========================================================================

    /// <summary>
    /// Interrompt le combat et vide tout ce qu il tenait. A n appeler que par le
    /// chargement d une sauvegarde.
    ///
    /// ─── POURQUOI CE N EST PAS UNE FIN DE COMBAT ───
    ///
    /// Une fin de combat normale se produit parce que les ennemis sont morts ou hors
    /// de portee : elle publie ce qu il faut, accorde ce qu il faut. Ici rien n est
    /// accompli — on jette simplement un combat qui n aura pas lieu, parce que le
    /// monde entier va etre remplace par celui du fichier.
    ///
    /// ─── POURQUOI IL FAUT VIDER LES LISTES ───
    ///
    /// _activeEnemies et ses compagnes pointent sur des EnemyInstance que la
    /// restauration de la grille va detruire. Les laisser, c est garder des
    /// references fausses-nulles et, pire, un _enemyTurnRunning a vrai qui attendra
    /// eternellement la fin du tour d un ennemi qui n existe plus — c est exactement
    /// le bug qui laissait l endurance se consommer en mode libre et l arme bloquee
    /// en main.
    ///
    /// SetState(Inactive) libere le heros au passage ; s il etait deja Inactive il ne
    /// fait rien, mais HeroState.ResetAll, appele juste apres par SaveGuard, s en
    /// charge de toute facon.
    /// </summary>
    public void AbortCombat(string reason = "")
    {
        StopAllCoroutines();                 // tours, activations differees, watchdog
        _pendingActivation = null;
        _enemyTurnRunning = false;
        _ignoreNextHeroAction = false;
        _watchdogLogged = false;
        _blockedSince = -1f;

        CurrentAttacker = null;
        _activeEnemies.Clear();
        _previousActive.Clear();
        _pendingNewEnemies.Clear();
        _introducedEnemies.Clear();
        _vigilanceAlerted.Clear();

        SetState(TurnState.Inactive);

        Log($"Combat interrompu ({reason})");
    }

    private void SetState(TurnState newState)
    {
        if (newState == _state) return;
        var oldState = _state;
        Log($"Etat: {_state} → {newState}");
        _state = newState;

        // S3bis : tout changement d'etat annule un auto-pass d'epuisement en cours
        // (on en relance un juste apres si on (re)entre en HeroTurn epuise).
        if (_exhaustPassCo != null) { StopCoroutine(_exhaustPassCo); _exhaustPassCo = null; }

        if (newState == TurnState.HeroTurn)
        {
            ForceUnlockHero("entree HeroTurn");
            ResetWatchdog();
        }
        else if (newState == TurnState.Inactive)
        {
            ForceUnlockHero("entree Inactive");
            ResetWatchdog();
        }

        // P1 : la couleur de l'indicateur découle de (perception temps réel) + (nouvel état).
        RecomputeThreat();

        // L'evenement OnTurnStateChanged existe et des systemes s'y abonnent (ex. StaminaManager,
        // pour remettre a zero le compteur « 1re action gratuite » a CHAQUE debut de tour heros),
        // mais il n'etait publie NULLE PART. On le publie ici, a chaque transition reelle d'etat.
        EventBus.Publish(new OnTurnStateChanged { OldState = oldState, NewState = newState });

        // S3bis : un tour heros s'ouvre alors que le heros est EPUISE (la regen-par-tour vient
        // d'etre sautee avant ce SetState). Il ne peut rien faire a part un consommable : on lance
        // l'auto-pass qui, apres un delai reglable (StaminaManager.ExhaustTurnPassSeconds), passera
        // le tour aux ennemis — sauf si le heros recupere entre-temps (timer 30s / futur conso).
        if (newState == TurnState.HeroTurn
            && StaminaManager.Instance != null && StaminaManager.Instance.IsExhausted)
        {
            _exhaustPassCo = StartCoroutine(ExhaustTurnPassRoutine());
        }
    }

    /// <summary>
    /// S3bis — Tour heros pendant l'epuisement. Le heros est verrouille (statut epuise) et ne
    /// peut rien faire a part consommer un objet (a venir). On laisse un delai reglable pour
    /// tenter de recuperer ; passe ce delai, si toujours epuise, on passe le tour aux ennemis
    /// (meme chemin que la fin d'une action heros). Si la stamina revient (timer 30s, conso) ou
    /// si l'etat change, on annule : le heros reprend la main normalement.
    /// </summary>
    private IEnumerator ExhaustTurnPassRoutine()
    {
        var stam = StaminaManager.Instance;
        if (stam == null) { _exhaustPassCo = null; yield break; }

        float wait = Mathf.Max(0f, stam.ExhaustTurnPassSeconds);
        float elapsed = 0f;
        while (elapsed < wait)
        {
            if (_state != TurnState.HeroTurn) { _exhaustPassCo = null; yield break; }
            if (!stam.IsExhausted) { _exhaustPassCo = null; yield break; }  // recupere -> le heros joue
            elapsed += Time.deltaTime;
            yield return null;
        }

        // Delai ecoule, toujours epuise : passer le tour aux ennemis.
        _exhaustPassCo = null;
        if (_state != TurnState.HeroTurn || !stam.IsExhausted || _enemyTurnRunning) yield break;

        if (!HasActiveEnemy())
        {
            Log("Auto-pass epuise — plus d ennemi actif → mode libre");
            _introducedEnemies.Clear();
            _vigilanceAlerted.Clear();
            SetState(TurnState.Inactive);
            yield break;
        }

        Log("Auto-pass epuise — tour heros saute → tour ennemi");
        var hs = HeroState.Instance;
        if (hs != null) hs.BeginUILock("TurnManager auto-pass epuise");
        StartCoroutine(EnemyTurnSequence(playAlertFirst: false));
    }

    // =========================================================================
    // Filet de securite
    // =========================================================================

    private IEnumerator EnsureUnlockAfterDelay(float maxWait)
    {
        yield return new WaitForSeconds(maxWait);
        if (_enemyTurnRunning)
        {
            Debug.LogWarning("[TurnManager] Filet securite : force reset apres " + maxWait + "s");
            CleanupEnemyTurn(HeroState.Instance);
            _pendingNewEnemies.Clear();
            SetState(TurnState.HeroTurn);
        }
    }

    private void Log(string msg)
    {
        if (_logTurns) Debug.Log("[TurnManager] " + msg);
    }
}
