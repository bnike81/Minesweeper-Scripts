using UnityEngine;
using System.Collections;
using System.Collections.Generic;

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

        var hs = HeroState.Instance;
        if (hs != null) hs.BeginUILock("TurnManager.OnHeroActionDone");

        Log("Action hero terminee → lancement tour ennemi");
        StartCoroutine(EnemyTurnSequence(playAlertFirst: false));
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

        // Ordre d action : du PLUS PROCHE au plus lointain (distance en cases / Chebyshev).
        // Chaque ennemi fait son "!" + son action AVANT que le suivant commence (boucle ci-dessous).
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

        // Chaque ennemi agit en sequence stricte
        for (int i = 0; i < _activeEnemies.Count; i++)
        {
            var ei = _activeEnemies[i];
            if (ei == null || ei.IsDead) continue;

            var beh = ei.GetComponent<EnemyBehaviour>();
            if (beh == null) continue;

            // Alerte ("!") juste avant d agir, la PREMIERE fois que cet ennemi joue (qu il
            // soit entre par initiative ou mid-combat). Alerte + action restent ensemble, un
            // ennemi a la fois → jamais toutes les alertes puis toutes les actions.
            // Pas d'alerte "!" tant que l'ennemi ne PERCOIT pas (aveugle, ou heros
            // dissimule). Il reste donc non-introduit -> il jouera son "!" APRES la
            // dissipation. Chantier ③ 3c : statuts, plus interrogation de la zone de fumee.
            bool canPerceive = !ei.IsBlinded && !StatusHolder.HeroIsHidden;
            if (!_introducedEnemies.Contains(ei) && canPerceive)
            {
                _introducedEnemies.Add(ei);

                var alertCo = new List<Coroutine>();
                alertCo.Add(StartCoroutine(beh.ShowIntroIndicatorAndWait()));
                alertCo.Add(StartCoroutine(beh.PlayAlertPose()));
                foreach (var c in alertCo) yield return c;

                if (_transitionAlertToAttack > 0f)
                    yield return new WaitForSeconds(_transitionAlertToAttack);
            }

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

        SetState(TurnState.Inactive);

        Log($"Combat interrompu ({reason})");
    }

    private void SetState(TurnState newState)
    {
        if (newState == _state) return;
        Log($"Etat: {_state} → {newState}");
        _state = newState;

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
