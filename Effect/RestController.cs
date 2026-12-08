using UnityEngine;
using System.Collections;

/// <summary>
/// RestController — orchestre le repos sur un point de couchage (sac, lit).
///
/// Chantier 6m-2 : héros à côté du sac → clic → panneau → « Se reposer » → le
/// héros va sur le lit et dort, la partie est sauvegardée, la stamina remonte
/// 1/s → reclic → réveil, retour à la case d'avant.
///
/// Chantier 6m-2b : ce composant est aussi un ISaveable. Quand on sauvegarde EN
/// DORMANT, il écrit « le héros dormait » ; au chargement, il REJOUE le sommeil
/// une fois la tente rechargée et le héros reposé — on se réveille alors au clic,
/// comme si la mort précédente n'avait été qu'un mauvais rêve.
///
/// SETUP : un GO propre dans la scène Hero (comme StaminaManager).
/// </summary>
public class RestController : MonoBehaviour, ISaveable
{
    public static RestController Instance { get; private set; }

    [Header("=== Repos ===")]
    [Tooltip("Secondes entre chaque point de stamina régénéré pendant le sommeil.")]
    [SerializeField, Range(0.2f, 5f)] private float _regenInterval = 1f;

    [Tooltip("Au chargement d'une save faite en dormant : délai max pour que la tente " +
             "soit prête avant d'abandonner le replay du sommeil (garde-fou anti-blocage).")]
    [SerializeField, Range(2f, 20f)] private float _loadReplayTimeout = 8f;

    /// <summary>Le héros dort-il en ce moment ? Lu par SleepingBag et IndoorTilemapGrid.</summary>
    public bool IsResting { get; private set; }

    private SleepingBag _activeBag;
    private Vector2Int _cellBefore;
    private Vector2Int _bedCell;        // case du sac où l'on dort (6m-2d)
    private Coroutine _regenCo;

    // Replay du sommeil au chargement (6m-2b / 6m-2d)
    private bool _pendingSleepFromLoad;
    private Vector2Int _loadedCellBefore;
    private Vector2Int _loadedBed;
    private bool _loadedHasBed;
    private float _pendingTimer;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnEnable() => SaveSystem.Register(this);
    private void OnDisable() => SaveSystem.Unregister(this);

    // =========================================================================
    // Ouverture du panneau (clic sur le sac, héros à côté)
    // =========================================================================

    public void RequestRest(SleepingBag bag)
    {
        if (IsResting || bag == null) return;
        if (RestPanel.Instance == null)
        {
            Debug.LogWarning("[RestController] Aucun RestPanel en scène — panneau introuvable.");
            return;
        }
        _activeBag = bag;
        RestPanel.Instance.Open(onRest: BeginRest, onClose: RestPanel.Instance.Close);
    }

    // =========================================================================
    // Début du repos : téléport sur le lit, verrou, sommeil, régén, sauvegarde
    // =========================================================================

    private void BeginRest()
    {
        if (IsResting || _activeBag == null) return;

        if (!SaveSystem.CanSaveNow(out string refus))
        {
            Debug.LogWarning($"[RestController] Repos refusé : {refus}");
            RestPanel.Instance?.Close();
            return;
        }

        var grid = IndoorManager.Instance?.ActiveIndoor;
        var hero = HeroController.Instance;
        if (grid == null || hero == null)
        {
            Debug.LogWarning("[RestController] Grille intérieure ou héros introuvable.");
            RestPanel.Instance?.Close();
            return;
        }

        RestPanel.Instance?.Close();

        _cellBefore = hero.GridPosition;
        Vector2Int bed = _activeBag.RestCell;
        _bedCell = bed;                         // mémorisé pour la sauvegarde (6m-2d)

        // 1) Téléport SUR le lit (TeleportToCave remet l'idle, déverrouille et stoppe
        //    les coroutines).
        hero.TeleportToCave(bed.x, bed.y, grid.GridToWorld(bed.x, bed.y));

        // 2) Animation + état de repos — le héros est encore DÉVERROUILLÉ.
        HeroCombat.Instance?.ShowSleeping();
        IsResting = true;

        // 3) SAUVEGARDE MAINTENANT, avant le verrou.
        //    SaveGuard.CanSaveNow refuse un héros IsUILocked (« une action est en
        //    cours ») : si on verrouillait d'abord, le save du sommeil serait rejeté
        //    (c'était le bug — seul F5, héros non verrouillé, passait). L'écriture est
        //    synchrone, aucune image ne s'intercale : le joueur ne peut pas agir entre
        //    la sauvegarde et le verrou. Et IsResting=true est déjà posé, donc la
        //    capture écrit bien « le héros dormait » (replay au chargement).
        var spot = SaveSpot.For(_activeBag.gameObject, _activeBag.SpotName);
        if (spot != null && spot.Rest(out string message))
            Debug.Log($"[RestController] {message}");
        else
            Debug.LogWarning("[RestController] La sauvegarde du repos a échoué.");

        // 4) Verrou de sommeil APRÈS la sauvegarde.
        if (HeroState.Instance != null) HeroState.Instance.IsUILocked = true;

        // 5) Régén tant qu'on dort.
        _regenCo = StartCoroutine(RegenLoop());

        Debug.Log($"[RestController] Début repos ({_activeBag.SpotName}) case {bed}, " +
                  $"retour prévu en {_cellBefore}.");
    }

    private IEnumerator RegenLoop()
    {
        var wait = new WaitForSeconds(_regenInterval);
        while (IsResting)
        {
            yield return wait;
            if (!IsResting) break;
            StaminaManager.Instance?.GainFromRest(1);
        }
    }

    // =========================================================================
    // Réveil : retour à la case d'avant, déverrou, idle
    // =========================================================================

    public void Wake()
    {
        if (!IsResting) return;

        if (_regenCo != null) { StopCoroutine(_regenCo); _regenCo = null; }

        IsResting = false;

        HeroCombat.Instance?.StopSleeping();

        var grid = IndoorManager.Instance?.ActiveIndoor;
        var hero = HeroController.Instance;
        if (hero != null && grid != null)
            hero.TeleportToCave(_cellBefore.x, _cellBefore.y,
                grid.GridToWorld(_cellBefore.x, _cellBefore.y));
        // TeleportToCave remet IsUILocked=false : le héros est de nouveau jouable.

        Debug.Log($"[RestController] Réveil → retour case {_cellBefore}.");
        _activeBag = null;
    }

    // =========================================================================
    // Sauvegarde (ISaveable) — chantier 6m-2b
    // =========================================================================

    /// <summary>État de sommeil, tel qu'écrit dans le fichier.</summary>
    [System.Serializable]
    public class RestSave
    {
        /// <summary>Le héros dormait-il au moment de la sauvegarde ?</summary>
        public bool resting = false;
        /// <summary>Case où revenir au réveil (celle d'avant le coucher).</summary>
        public int cellBeforeX = -1;
        public int cellBeforeY = -1;
        /// <summary>Case du sac où le héros dort (6m-2d) — on l'y repose au chargement.</summary>
        public int restX = -1;
        public int restY = -1;
        /// <summary>Vrai si restX/restY sont renseignés. Les cases peuvent être négatives,
        /// donc on ne peut pas se fier au signe ; une save d'avant la 6m-2d a ce drapeau
        /// à faux et ne déclenche aucun re-téléport.</summary>
        public bool hasBed = false;
    }

    public string SaveId => "hero.rest";

    /// <summary>
    /// 28 : après la position du héros (20) et la zone (13), pour que la tente soit
    /// rejouée et le héros posé sur le lit avant qu'on ne rejoue le sommeil.
    /// </summary>
    public int RestoreOrder => 28;

    public object CaptureState()
    {
        // Rien à écrire si on ne dort pas : les saves hors sac restent vierges.
        if (!IsResting) return null;
        return new RestSave
        {
            resting = true,
            cellBeforeX = _cellBefore.x,
            cellBeforeY = _cellBefore.y,
            restX = _bedCell.x,
            restY = _bedCell.y,
            hasBed = true
        };
    }

    public void RestoreState(SaveState state)
    {
        // Repartir propre quel que soit le contenu : si on chargeait en plein
        // sommeil, l'ancien état de repos est effacé (le héros a déjà été réinitialisé
        // par SaveGuard.ApplyLoadCleanSlate juste avant).
        ForceClearSleep();
        _pendingSleepFromLoad = false;

        if (state.IsEmpty) return;

        var d = state.As<RestSave>();
        if (!d.resting) return;

        // On ne rejoue pas le sommeil tout de suite : la tente se recharge par une
        // transition de scène (coroutine) et le héros n'est posé sur le lit qu'une
        // image après. On arme donc un replay différé (voir Update), même logique
        // que la position du héros qui attend la fin de transition.
        _loadedCellBefore = new Vector2Int(d.cellBeforeX, d.cellBeforeY);
        _loadedBed = new Vector2Int(d.restX, d.restY);
        _loadedHasBed = d.hasBed;
        _pendingTimer = 0f;
        _pendingSleepFromLoad = true;
    }

    private void ForceClearSleep()
    {
        if (_regenCo != null) { StopCoroutine(_regenCo); _regenCo = null; }
        if (IsResting)
        {
            IsResting = false;
            HeroCombat.Instance?.StopSleeping();
        }
        _activeBag = null;
    }

    // =========================================================================
    // Replay différé du sommeil au chargement (6m-2b)
    // =========================================================================

    private void Update()
    {
        if (!_pendingSleepFromLoad) return;

        _pendingTimer += Time.deltaTime;
        if (_pendingTimer > _loadReplayTimeout)
        {
            _pendingSleepFromLoad = false;
            Debug.LogWarning("[RestController] Tente non prête à temps : replay du sommeil abandonné.");
            return;
        }

        // Attendre que la tente soit rechargée et le héros posé (non mobile).
        var im = IndoorManager.Instance;
        var hero = HeroController.Instance;
        if (im == null || !im.IsIndoor || im.ActiveIndoor == null || hero == null || hero.IsMoving)
            return;

        // Tout est prêt. Le chargement a reposé le héros, mais le spawn de porte de la
        // tente écrase la position restaurée → il se retrouve sur la PORTE. On le
        // re-téléporte donc explicitement sur la case du sac sauvegardée (dernier mot
        // sur la position), puis on rejoue le sommeil — sans re-sauvegarder (déjà fait).
        _pendingSleepFromLoad = false;
        _cellBefore = _loadedCellBefore;

        // Re-téléport sur le sac seulement si la save contient la case (les saves
        // d'avant la 6m-2d ne l'ont pas : on laisse alors le héros où le chargement
        // l'a posé plutôt que de l'envoyer en (-1,-1)).
        if (_loadedHasBed)
        {
            var grid = im.ActiveIndoor;
            hero.TeleportToCave(_loadedBed.x, _loadedBed.y,
                grid.GridToWorld(_loadedBed.x, _loadedBed.y));   // remet IsUILocked=false
        }

        if (HeroState.Instance != null) HeroState.Instance.IsUILocked = true;
        HeroCombat.Instance?.ShowSleeping();
        IsResting = true;
        _regenCo = StartCoroutine(RegenLoop());

        Debug.Log("[RestController] Sommeil rejoué au chargement — clique le sac/héros pour réveiller.");
    }
}
