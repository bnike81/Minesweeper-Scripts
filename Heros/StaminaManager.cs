using UnityEngine;

/// <summary>
/// StaminaManager � Gestion de l endurance du heros.
///
/// REGLES :
///   - Premier deplacement du tour = gratuit (pas de cout).
///   - Chaque case supplementaire = 1 pt.
///   - Attaque = 1 pt.
///   - Revelation = gratuit.
///   - Regeneration : +1 pt par tour ennemi en combat,
///     graduel (timer) en mode libre.
///   - Pas de reset au debut du combat.
///   - Si endurance insuffisante, l action s arrete.
///
/// FUTUR : bonus equipement (bottes = +free steps, amulette = +max),
///         items de restauration, amelioration regen.
///
/// SETUP : GO propre dans la scene Hero.
/// </summary>
public class StaminaManager : MonoBehaviour
{
    public static StaminaManager Instance { get; private set; }

    // =========================================================================
    // Inspector
    // =========================================================================

    [Header("=== Endurance ===")]
    [SerializeField, Range(1, 30)] private int _maxStamina = 10;

    [Header("=== Regeneration mode libre ===")]
    [Tooltip("Secondes entre chaque point regenere en mode libre")]
    [SerializeField, Range(5f, 120f)] private float _freeRegenInterval = 30f;

    [Header("=== Equipement bonus ===")]
    [Tooltip("Cases de deplacement gratuit de base (avant bonus equipement)")]
    [SerializeField, Range(1, 5)] private int _baseFreeSteps = 1;

    [Header("=== Fatigue (epuise) ===")]
    [Tooltip("Apres etre tombe epuise : nombre de tours heros OU l on ne regagne PAS le +1 " +
             "de regen par tour. 0 = recuperation des le tour suivant.")]
    [SerializeField, Range(0, 3)] private int _exhaustRegenSkipTurns = 1;
    [Tooltip("Tour heros epuise : delai (secondes) avant que le tour passe automatiquement aux " +
             "ennemis. Pendant ce temps, tenter un consommable (a venir). 0 = passage immediat.")]
    [SerializeField, Range(0f, 20f)] private float _exhaustTurnPassSeconds = 5f;
    [Tooltip("MODE LIBRE uniquement : si on tombe epuise hors confrontation, duree (s) de l anim " +
             "de fatigue avant de regagner 1 point (en PLUS du timer 30s). 0 = regain immediat.")]
    [SerializeField, Range(0f, 10f)] private float _freeModeFatigueRecoverSeconds = 5f;

    // =========================================================================
    // Etat
    // =========================================================================

    private int _current;
    private int _stepsThisTurn;
    private float _freeRegenTimer;

    // S3bis : tours de regen-par-tour encore a SAUTER suite a un epuisement.
    private int _regenSkipRemaining;

    // Mode libre : temps d anim fatigue accumule avant le +1 de recuperation acceleree.
    private float _fatigueRecoverTimer;

    // =========================================================================
    // Proprietes publiques
    // =========================================================================

    public int Current => _current;
    public int Max => _maxStamina;

    // Cheat dev : endurance illimitee (GameModeConfig). Point unique de verite.
    private static bool Unlimited =>
        GameModeConfig.Instance != null && GameModeConfig.Instance.CheatUnlimitedStamina;

    public bool IsExhausted => !Unlimited && _current <= 0;

    /// <summary>S3bis : delai (s) avant qu un tour heros epuise passe automatiquement aux
    /// ennemis. Lu par TurnManager pour l auto-pass. Regle dans l inspector de StaminaManager.</summary>
    public float ExhaustTurnPassSeconds => _exhaustTurnPassSeconds;

    /// <summary>Nombre de cases gratuites (base + bonus equipement).</summary>
    public int FreeSteps
    {
        get
        {
            int bonus = 0;
            // FUTUR : lire bonus depuis Equipment (bottes, etc.)
            // bonus = Equipment.Instance?.StaminaFreeStepBonus ?? 0;
            return _baseFreeSteps + bonus;
        }
    }

    // =========================================================================
    // Init
    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
        _current = _maxStamina;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnEnemyTurnComplete>(OnEnemyTurnDone);
        EventBus.Subscribe<OnTurnStateChanged>(OnTurnChanged);
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
        EventBus.Subscribe<OnHeroActionComplete>(OnHeroActionDone);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnEnemyTurnComplete>(OnEnemyTurnDone);
        EventBus.Unsubscribe<OnTurnStateChanged>(OnTurnChanged);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
        EventBus.Unsubscribe<OnHeroActionComplete>(OnHeroActionDone);
    }

    // Nouveau run : endurance pleine (en arene a chaque changement de stage/config,
    // et en aventure au debut d un run sans avoir a recharger la scene).
    private void OnRunStarted(OnRunStarted e)
    {
        _current = _maxStamina;
        _stepsThisTurn = 0;
        _regenSkipRemaining = 0;   // S3bis : fenetre de privation remise a zero
        _fatigueRecoverTimer = 0f; // récup fatigue libre remise a zero
        RemoveEpuise();            // S3 : nouveau run → endurance pleine, jamais epuise
    }

    // =========================================================================
    // Cycle de tour
    // =========================================================================

    /// <summary>Rouvre la fenetre « 1re action gratuite » (remet le compteur de pas a 0).
    /// Appelee au debut du tour heros ET a CHAQUE SORTIE de perception (voir HeroMover) :
    /// ainsi, en exploration, chaque nouvelle entree dans un rayon redonne une action gratuite,
    /// et l'entree gratuite est desormais portee par ce compteur unifie (plus d'entree gratuite
    /// en plus). Tant qu'on reste percu (meme rayons de plusieurs ennemis), AUCUN rafraichissement.</summary>
    public void RefreshFreeAction()
    {
        _stepsThisTurn = 0;
    }

    /// <summary>Appele au debut du tour heros pour reset le compteur de pas.</summary>
    public void BeginHeroTurn()
    {
        RefreshFreeAction();
    }

    /// <summary>Regenere 1 pt apres le tour ennemi (en combat).
    /// S3bis : si une fenetre de privation est active (suite a un epuisement), on SAUTE ce
    /// +1 et on decremente la fenetre — le heros reste epuise ce tour. Le timer 30s n est PAS
    /// concerne (decision A) : il peut, lui, lever la fatigue avant la fin de la penalite.</summary>
    private void OnEnemyTurnDone(OnEnemyTurnComplete e)
    {
        if (_regenSkipRemaining > 0)
        {
            _regenSkipRemaining--;
            return;   // pas de +1 ce tour
        }
        Regen(1);
    }

    // =========================================================================
    // S3 — Etat « epuise » (stamina 0). Une SEULE logique de blocage : le statut.
    //
    //  - POSE : a la FIN d'une action (OnHeroActionComplete), si l'endurance est a 0.
    //    On NE pose JAMAIS pendant Spend/Publish (donc en plein deplacement), car le
    //    statut verrouille la FSM (Moving -> Trapped est une transition LEGALE) et
    //    couperait le mouvement en cours. La fin d'action est le point sur : l'action
    //    est terminee, le tour est consomme, et epuise empeche la PROCHAINE action.
    //  - RETRAIT : des qu'un point est regenere (voir Publish). La fatigue ne s'en va
    //    donc qu'APRES avoir regagne de l'endurance (tour ennemi, timer 30s, repos,
    //    futur consommable), conformement a la regle.
    //  - CONSOMMABLES : pas de systeme d'items encore. Quand il existera, l'action de
    //    consommer devra etre autorisee malgre le verrou (ne pas la filtrer par CanAct),
    //    et consommer regenere -> retire epuise automatiquement.
    // =========================================================================

    private void OnHeroActionDone(OnHeroActionComplete e)
    {
        if (IsExhausted) ApplyEpuise();   // fin d'action + 0 endurance -> fatigue
    }

    private void ApplyEpuise()
    {
        var h = StatusHolder.Hero;
        if (h == null || h.Has(StatusCatalog.Epuise)) return;   // deja epuise : rien
        h.Apply(StatusCatalog.EpuiseData);

        // S3bis : on tombe epuise -> armer la fenetre de privation de regen-par-tour.
        _regenSkipRemaining = _exhaustRegenSkipTurns;

        EventBus.Publish(new OnNotification
        { Message = "Épuisé !", Type = NotificationType.Warning });
    }

    private void RemoveEpuise()
    {
        var h = StatusHolder.Hero;
        if (h != null && h.Has(StatusCatalog.Epuise)) h.Remove(StatusCatalog.Epuise);
    }

    private void OnTurnChanged(OnTurnStateChanged e)
    {
        // Reset du compteur « 1re action gratuite » (_stepsThisTurn) :
        //  - au debut du tour heros (combat), comme avant ;
        //  - ET au retour en exploration (Inactive). Sinon, apres un combat, le compteur
        //    garde une valeur perimee pendant tout le trajet libre, et une TRAVERSEE qui
        //    entre dans un nouveau rayon de perception ne beneficie plus de son 1er pas
        //    GRATUIT (le 1er pas percu etait facture a tort). On ne reset PAS sur EnemyTurn.
        if (e.NewState == TurnState.HeroTurn || e.NewState == TurnState.Inactive)
            BeginHeroTurn();
    }

    // =========================================================================
    // Consommation
    // =========================================================================

    /// <summary>
    /// Calcule le cout en endurance pour un deplacement de N cases.
    /// Les FreeSteps premieres cases sont gratuites.
    /// </summary>
    public int MoveCost(int cellCount)
    {
        int alreadyFree = Mathf.Min(_stepsThisTurn, FreeSteps);
        int freeRemaining = FreeSteps - alreadyFree;
        int paidCells = Mathf.Max(0, cellCount - freeRemaining);
        return paidCells; // 1 pt par case payante
    }

    /// <summary>
    /// Combien de cases le heros peut parcourir avec son endurance actuelle.
    /// </summary>
    public int MaxAffordableSteps()
    {
        if (Unlimited) return int.MaxValue / 4; // cheat : jamais de trajet tronque
        int freeRemaining = Mathf.Max(0, FreeSteps - _stepsThisTurn);
        return freeRemaining + _current; // gratuit + payant
    }

    /// <summary>
    /// ZONE SÛRE : aucune endurance n est dépensée à l intérieur d un bâtiment.
    ///
    /// Un intérieur est un lieu de repos — pas d ennemis, pas de cases cachées,
    /// rien à craindre. Y faire payer les pas n a aucun sens de jeu, et obligeait
    /// à sortir pour récupérer.
    ///
    /// Le garde est placé ICI, dans le gestionnaire, et pas sur les appelants :
    /// ConsumeMove est appelé depuis deux endroits de HeroController et
    /// ConsumeAttack depuis d autres, et tout nouvel appelant en bénéficie
    /// automatiquement.
    ///
    /// NOTE — à trancher séparément : HeroController porte le commentaire
    /// « Consommer 1 pt endurance par case (combat uniquement) », mais AUCUN garde
    /// ne l applique. L endurance se dépense donc aussi en mode libre sur la
    /// surface et en grotte. Je n y touche pas ici, parce que ce serait un
    /// changement d équilibre et non une correction : à décider à part.
    /// </summary>
    private static bool IsSafeZone => ActiveGrid.Layer == GridLayer.Indoor;

    /// <summary>
    /// Consomme l endurance pour un deplacement de N cases.
    /// Retourne le nombre de cases reellement parcourues (peut etre < cellCount).
    /// </summary>
    public int ConsumeMove(int cellCount)
    {
        // Zone sûre : le déplacement est gratuit, et on ne compte même pas les pas
        // du tour — sinon sortir d une cabane après l avoir traversée coûterait
        // les pas « gratuits » du tour en cours.
        if (IsSafeZone) return cellCount;

        int affordable = MaxAffordableSteps();
        int actual = Mathf.Min(cellCount, affordable);

        int freeRemaining = Mathf.Max(0, FreeSteps - _stepsThisTurn);
        int freePart = Mathf.Min(actual, freeRemaining);
        int paidPart = actual - freePart;

        _stepsThisTurn += actual;
        Spend(paidPart);

        return actual;
    }

    /// <summary>
    /// S5 — cœur « 1re action gratuite / suivantes payantes » PARTAGÉ par toutes les actions
    /// de confrontation (déplacement perçu, attaque, saut perçu). Même barème que StepPerceived :
    ///  • 1re action du tour (FreeSteps) → gratuite ;
    ///  • payante avec _current >= 1 → dépense 1 (peut descendre à 0 : le dernier point accomplit
    ///    son action) ;
    ///  • payante à 0 → false (épuisé — le héros est de toute façon bloqué).
    /// Zone sûre / cheat → toujours true.
    /// </summary>
    private bool ConsumeConfrontationAction()
    {
        if (IsSafeZone || Unlimited) { _stepsThisTurn++; return true; }

        int freeRemaining = Mathf.Max(0, FreeSteps - _stepsThisTurn);
        if (freeRemaining >= 1) { _stepsThisTurn++; return true; }      // 1re action gratuite
        if (_current >= 1) { _stepsThisTurn++; Spend(1); return true; } // payante
        return false;                                                   // 0 : épuisé
    }

    /// <summary>S5 — attaque : passe par le compteur free-first (1re action gratuite, sinon 1 pt).
    /// Attaquer un ennemi = action de confrontation (pas de filtre spatial). false si épuisé.</summary>
    public bool ConsumeAttack() => ConsumeConfrontationAction();

    /// <summary>S5 — saut : gratuit HORS confrontation ; en confrontation (perçu), même barème
    /// free-first que l'attaque/déplacement. On ne bloque jamais le saut lui-même (navigation
    /// gelée) : on renvoie l'info, mais le saut est déjà décidé par la nav.</summary>
    public bool ConsumeJump(bool perceived)
    {
        if (!perceived) return true;   // hors rayon : saut gratuit, non compté
        return ConsumeConfrontationAction();
    }

    // =========================================================================
    // S1/S2 — Stamina SPATIALE : un pas dont la case de DEPART est PERCUE.
    // =========================================================================

    /// <summary>Resultat d'un pas percu : le pas est joue (Moved), ou il declenche la
    /// fatigue (Collapsed : le pas NE doit PAS etre joue).</summary>
    public enum MoveStepResult { Moved, Collapsed }

    /// <summary>
    /// S1/S2 — consomme UN pas dont la case de depart est dans un rayon de perception.
    ///  • 1re action du tour (FreeSteps) : GRATUITE → Moved (aucun point depense).
    ///  • action PAYANTE avec _current >= 1 : depense 1 → Moved. On PEUT descendre a 0 :
    ///    le pas qui consomme le DERNIER point S'EXECUTE quand meme.
    ///  • action PAYANTE avec _current == 0 : plus rien a depenser → Collapsed (ce pas
    ///    NE se fait PAS) ; c'est seulement ICI, a 0, que la fatigue tombe.
    /// Zone sure / cheat : jamais de cout ni d'effondrement.
    /// </summary>
    public MoveStepResult StepPerceived()
    {
        if (IsSafeZone || Unlimited) { _stepsThisTurn++; return MoveStepResult.Moved; }

        int freeRemaining = Mathf.Max(0, FreeSteps - _stepsThisTurn);
        if (freeRemaining >= 1) { _stepsThisTurn++; return MoveStepResult.Moved; }  // 1re action gratuite

        // Action PAYANTE : tant qu'il reste >= 1 point, on le depense et l'action aboutit
        // (descente possible jusqu'a 0 — le dernier point remplit bien son action).
        if (_current >= 1) { _stepsThisTurn++; Spend(1); return MoveStepResult.Moved; }

        // _current == 0 : effondrement. Le pas ne se fait pas ; la fatigue s'installe.
        return MoveStepResult.Collapsed;
    }

    /// <summary>Verifie si le heros peut attaquer (1 pt minimum).</summary>
    public bool CanAttack() => Unlimited || _current >= 1;

    /// <summary>
    /// 6m-2 : regeneration pendant le repos (sac de couchage, lit). Publique car
    /// le repos n est pas un tour de jeu : c est RestController qui la cadence
    /// (1 point par seconde par defaut). Plafonnee au max par Regen, et publie
    /// OnStaminaChanged pour la barre.
    /// </summary>
    public void GainFromRest(int amount = 1) => Regen(amount);

    // =========================================================================
    // Interne
    // =========================================================================

    private void Spend(int amount)
    {
        if (Unlimited) return;         // cheat : aucune consommation d'endurance
        if (amount <= 0) return;
        _current = Mathf.Max(0, _current - amount);
        Publish();
    }

    private void Regen(int amount)
    {
        if (amount <= 0) return;
        _current = Mathf.Min(_maxStamina, _current + amount);
        Publish();
    }

    private void Publish()
    {
        EventBus.Publish(new OnStaminaChanged
        { Current = _current, Max = _maxStamina });

        // S3 : retrait d'epuise des qu'on a de l'endurance. On ne POSE jamais ici
        // (Publish est appele depuis Spend, donc potentiellement en plein deplacement) :
        // la pose se fait uniquement a OnHeroActionComplete. Le retrait, lui, est toujours
        // sans danger (il DEVERROUILLE), et couvre toutes les sources de regen.
        if (!IsExhausted) RemoveEpuise();
    }

    // =========================================================================
    // Regeneration mode libre (Update)
    // =========================================================================

    private void Update()
    {
        // Cheat : maintenir l'endurance au maximum en permanence.
        if (Unlimited)
        {
            if (_current != _maxStamina) { _current = _maxStamina; Publish(); }
            return;
        }

        bool freeMode = TurnManager.Instance == null
                        || TurnManager.Instance.State == TurnState.Inactive;

        // Récupération ACCÉLÉRÉE en fatigue, EN MODE LIBRE uniquement : si on est tombé épuisé
        // hors confrontation, l'anim de fatigue tourne et au bout de _freeModeFatigueRecoverSeconds
        // on regagne 1 point (ce +1 lève « epuise » → anim de sortie). En PLUS du timer 30 s — le
        // plus court gagne. (En combat, la reprise se fait par la régén par tour / le 30 s ci-dessous.)
        if (freeMode && IsExhausted)
        {
            _fatigueRecoverTimer += Time.deltaTime;
            if (_fatigueRecoverTimer >= _freeModeFatigueRecoverSeconds)
            {
                _fatigueRecoverTimer = 0f;
                Regen(1);
            }
        }
        else _fatigueRecoverTimer = 0f;

        // S7 : régén graduelle des 30 s dans TOUTES les phases (plus de gate « Inactive »). Elle
        // tourne donc aussi EN COMBAT (et pendant la fenêtre de privation : décision A — avec un
        // peu de chance elle lève la fatigue avant la fin de la pénalité). S'arrête au max.
        if (_current < _maxStamina)
        {
            _freeRegenTimer += Time.deltaTime;
            if (_freeRegenTimer >= _freeRegenInterval)
            {
                _freeRegenTimer = 0f;
                Regen(1);
            }
        }
    }
}
