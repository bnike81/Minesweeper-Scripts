using UnityEngine;
using System.Collections;

/// <summary>
/// HeroSpriteAnimator — R1a (refactor pre-alpha) + HC-c1 (couche d'animation de combat).
///
/// Composant extrait de HeroController. Il est le SEUL proprietaire de
/// l'affichage du sprite du heros : sprites idle (4 directions), sprites de
/// course (4 directions, nombre de frames reglable), cadence, direction
/// courante et boucle d'animation de course.
///
/// HeroController garde une facade publique (SetIdleSprite / SetIdleFacing /
/// LastDir) qui delegue ici, pour que les appelants externes (HeroCombat,
/// EnemyInstance, CombatArena, ItemPickUpUI, HeroJump...) ne changent pas.
///
/// REGLAGE DU NOMBRE DE FRAMES : la course boucle sur la LONGUEUR du tableau
/// de la direction active (Size dans l'inspector). Mettre Size = 4 donne une
/// course a 4 images, Size = 8 une course a 8 images, etc. Plus de "% 6" code
/// en dur : le nombre de frames est pilote par l'inspector.
///
/// A placer sur le MEME GameObject que HeroController et le SpriteRenderer.
/// </summary>
[RequireComponent(typeof(SpriteRenderer))]
public class HeroSpriteAnimator : MonoBehaviour
{
    [Header("=== Sprites Idle (1 par direction) ===")]
    [SerializeField] private Sprite _idleFront;   // face (bas)
    [SerializeField] private Sprite _idleBack;    // dos (haut)
    [SerializeField] private Sprite _idleRight;
    [SerializeField] private Sprite _idleLeft;

    [Header("=== Sprites Course (Size = nombre de frames) ===")]
    [Tooltip("Le nombre de frames de la course = la taille (Size) de chaque tableau. " +
             "Mets autant d'elements que tu veux d'images d'animation.")]
    [SerializeField] private Sprite[] _runFront = new Sprite[6];
    [SerializeField] private Sprite[] _runBack = new Sprite[6];
    [SerializeField] private Sprite[] _runRight = new Sprite[6];
    [SerializeField] private Sprite[] _runLeft = new Sprite[6];

    [Header("=== Cadence ===")]
    [Tooltip("Duree d'affichage de chaque frame de course, en secondes.")]
    [SerializeField, Range(0.04f, 0.2f)] private float _frameTime = 0.08f;

    // -------------------------------------------------------------------------
    // Etat interne
    // -------------------------------------------------------------------------

    private SpriteRenderer _sr;
    private HeroState _state;
    private Vector2Int _lastDir = Vector2Int.down;
    private int _runFrame = 0;
    private float _frameTimer = 0f;

    /// <summary>Derniere direction cardinale orientee (sert au sprite idle a l'arret).</summary>
    public Vector2Int LastDir => _lastDir;

    private void Awake()
    {
        _sr = GetComponent<SpriteRenderer>();
        // HC-c1 : calque arme (enfant "WeaponLayer"), comme le faisait HeroCombat.
        if (_weaponSr == null)
        {
            var wl = transform.Find("WeaponLayer");
            if (wl != null) _weaponSr = wl.GetComponent<SpriteRenderer>();
        }
    }

    // S4 : l'anim de fatigue est pilotee par le STATUT « epuise » (pose/retrait),
    // via OnStatusChanged. Decouple de la stamina : on ne regarde que l'etat du statut.
    private void OnEnable()
    {
        EventBus.Subscribe<OnStatusChanged>(OnStatusChangedFatigue);
        EventBus.Subscribe<OnPlayerDied>(OnPlayerDiedFatigue);
    }
    private void OnDisable()
    {
        EventBus.Unsubscribe<OnStatusChanged>(OnStatusChangedFatigue);
        EventBus.Unsubscribe<OnPlayerDied>(OnPlayerDiedFatigue);
    }

    private void OnStatusChangedFatigue(OnStatusChanged e)
    {
        if (e.Id != StatusCatalog.Epuise) return;   // un seul heros : filtre sur l'id suffit
        if (e.Applied)
        {
            if (!_isFatigued) BeginFatigue();   // idempotent : ne JAMAIS relancer l'entrée en boucle
        }
        else
        {
            if (_isFatigued) EndFatigue();
        }
    }

    // Mort pendant la fatigue : le hurt dead doit couper NET l'anim de fatigue (pas de sortie,
    // pas de reprise) — PlayDeath est seul maître du sprite ensuite.
    private void OnPlayerDiedFatigue(OnPlayerDied e) => StopFatigueHard();

    // HeroState peut n'etre pas pret en Awake : on le recupere paresseusement.
    private HeroState State => _state != null ? _state : (_state = HeroState.Instance);

    // -------------------------------------------------------------------------
    // API publique (appelee par HeroController)
    // -------------------------------------------------------------------------

    /// <summary>Oriente le heros sans dessiner (la course appelle TickRun ensuite).</summary>
    public void SetFacing(Vector2Int dir)
    {
        if (dir != Vector2Int.zero) _lastDir = DominantDir(dir);
    }

    /// <summary>Oriente gauche/droite et pose immediatement le sprite idle correspondant.</summary>
    public void SetIdleFacing(bool faceRight)
    {
        _lastDir = faceRight ? Vector2Int.right : Vector2Int.left;
        SetIdle();
    }

    /// <summary>
    /// Pose le sprite idle de la direction courante.
    /// 6k1b : point unique ou l'on empeche un mort de reprendre un sprite vivant —
    /// peu importe l'appelant (fin d'attaque, retour de zone, ForceReset...).
    /// </summary>
    public void SetIdle()
    {
        // S4 : pendant la fatigue, la boucle respiration est SEULE maîtresse du corps —
        // aucun idle ne doit s'intercaler entre deux frames de boucle (sinon saccade).
        if (_isFatigued) return;

        if (State != null && State.IsDead)
        {
            HeroCombat.Instance?.ShowDeadIdle();
            return;
        }

        if (_sr == null) return;
        var d = DominantDir(_lastDir);
        Sprite s = d == Vector2Int.down ? _idleFront
                 : d == Vector2Int.up ? _idleBack
                 : d == Vector2Int.right ? _idleRight : _idleLeft;
        if (s != null) _sr.sprite = s;
    }

    /// <summary>
    /// Fait avancer l'animation de course. A appeler a chaque frame pendant un
    /// deplacement. Oriente sur <paramref name="dir"/>, respecte la cadence
    /// (_frameTime) et boucle sur la LONGUEUR du tableau de la direction
    /// (= nombre de frames reglable dans l'inspector).
    /// </summary>
    public void TickRun(Vector2Int dir, float deltaTime)
    {
        _lastDir = DominantDir(dir);

        _frameTimer += deltaTime;
        if (_frameTimer < _frameTime) return;

        _frameTimer = 0f;
        var arr = GetRunArr(_lastDir);
        int count = (arr != null && arr.Length > 0) ? arr.Length : 1;
        _runFrame = (_runFrame + 1) % count;        // boucle sur la Size du tableau (plus de % 6 en dur)
        ApplyRunSprite(_lastDir, _runFrame);
    }

    /// <summary>Remet le cycle de course a zero (a l'arret du deplacement).</summary>
    public void ResetRun()
    {
        _runFrame = 0;
        _frameTimer = 0f;
    }

    // -------------------------------------------------------------------------
    // Interne
    // -------------------------------------------------------------------------

    private void ApplyRunSprite(Vector2Int dir, int frame)
    {
        if (_sr == null) return;

        // 6k1c, filet : la course ecrit le sprite du corps SANS passer par
        // SetIdle. Si un deplacement etait deja lance au moment de la mort, il
        // finirait ses images sur le cadavre. Ici, il ne le touche pas.
        if (State != null && State.IsDead) return;

        var arr = GetRunArr(dir);
        if (arr != null && frame < arr.Length && arr[frame] != null)
            _sr.sprite = arr[frame];

        // En combat, le calque arme suit la course avec le set de course de l'arme COURANTE.
        //  • Set de course FOURNI (ex. épée) → on anime le calque image par image.
        //  • Set de course VIDE (arc/javelot pas encore faits) → on VIDE le calque : on ne
        //    laisse PAS le sprite d'IDLE flotter à côté du héros pendant la course. Le set idle
        //    ne sert qu'au idle ; il ne remplace jamais un set de course vide.
        if (_weaponSr != null && HeroCombat.Instance != null && HeroCombat.Instance.IsInCombat)
        {
            var warr = GetWeaponRunArr(dir);
            bool hasRunSet = warr != null && warr.Length > 0;
            if (hasRunSet)
            {
                if (frame < warr.Length && warr[frame] != null)
                    _weaponSr.sprite = warr[frame];
            }
            else
            {
                _weaponSr.sprite = null;   // set de course vide → calque effacé pendant la course
            }
        }
    }

    private Sprite[] GetWeaponRunArr(Vector2Int d)
    {
        // Calque de course = set de l'arme COURANTE (epee/arc/javelot), pas toujours le set
        // melee. Fallback sur _weapon (melee) si le set courant n'a pas encore ete pousse.
        var set = _currentWeaponSet != null ? _currentWeaponSet : _weapon;
        if (set == null) return null;
        var dom = DominantDir(d);
        if (dom == Vector2Int.up) return set.runBack;
        if (dom == Vector2Int.down) return set.runFront;
        if (dom == Vector2Int.right) return set.runRight;
        return set.runLeft;
    }

    private Sprite[] GetRunArr(Vector2Int d)
    {
        var dom = DominantDir(d);
        if (dom == Vector2Int.up) return _runBack;
        if (dom == Vector2Int.down) return _runFront;
        if (dom == Vector2Int.right) return _runRight;
        return _runLeft;
    }

    private Vector2Int DominantDir(Vector2Int d)
    {
        if (d == Vector2Int.zero) return Vector2Int.down;
        if (Mathf.Abs(d.x) >= Mathf.Abs(d.y))
            return d.x > 0 ? Vector2Int.right : Vector2Int.left;
        return d.y > 0 ? Vector2Int.up : Vector2Int.down;
    }

    // =========================================================================
    // HC-c1 : COUCHE D'ANIMATION DE COMBAT
    // L'animateur devient l'autorite unique du rendu : il possede le calque arme,
    // tous les sprites de combat (corps + objet), le visuel d'arme, et les primitives
    // de dessin. HeroCombat / HeroMelee / HeroLoadout / HeroPoses / HeroRanged pilotent
    // ces primitives ; ils ne touchent plus jamais un SpriteRenderer directement.
    // Le facing combat (_facingRight gauche/droite) reste cote HeroCombat et est passe
    // en parametre (bool right) aux accesseurs ci-dessous.
    // =========================================================================

    [Header("=== Calque arme ===")]
    [Tooltip("SpriteRenderer enfant qui affiche l arme par-dessus le corps. " +
             "Laisser vide = cherche via un enfant nomme 'WeaponLayer'.")]
    [SerializeField] private SpriteRenderer _weaponSr;
    [Tooltip("Arme equipee par defaut (dague). Fournit les sprites du calque arme (epee).")]
    [SerializeField] private WeaponVisualSet _weapon;

    [Header("=== Degaine (corps) ===")]
    [SerializeField] private Sprite[] _drawRight = new Sprite[6];
    [SerializeField] private Sprite[] _drawLeft = new Sprite[6];
    [Header("=== Attaque 1 (corps) ===")]
    [SerializeField] private Sprite[] _attack1Right = new Sprite[7];
    [SerializeField] private Sprite[] _attack1Left = new Sprite[7];
    [Header("=== Attaque 2 (corps) ===")]
    [SerializeField] private Sprite[] _attack2Right = new Sprite[9];
    [SerializeField] private Sprite[] _attack2Left = new Sprite[9];
    [Header("=== Rengaine (corps) ===")]
    [SerializeField] private Sprite[] _sheathRight = new Sprite[6];
    [SerializeField] private Sprite[] _sheathLeft = new Sprite[6];
    [Header("=== Heurt (corps) — meme anim, arme ou non ===")]
    [SerializeField] private Sprite[] _hitRight = new Sprite[6];
    [SerializeField] private Sprite[] _hitLeft = new Sprite[6];

    [Header("Parade (corps) — nombre de sprites libre")]
    [SerializeField] private Sprite[] _parryRight = new Sprite[5];
    [SerializeField] private Sprite[] _parryLeft = new Sprite[5];

    [Header("Esquive (corps, arc en main) — nombre de sprites libre")]
    [SerializeField] private Sprite[] _dodgeRight = new Sprite[5];
    [SerializeField] private Sprite[] _dodgeLeft = new Sprite[5];

    [Header("Fatigue / épuisé (corps) — gauche/droite, nombre de sprites libre")]
    [Tooltip("ENTREE en fatigue : jouée une fois quand le statut épuisé est posé.")]
    [SerializeField] private Sprite[] _fatigueEntryRight;
    [SerializeField] private Sprite[] _fatigueEntryLeft;
    [Tooltip("RESPIRATION : bouclée en continu tant que le héros est épuisé.")]
    [SerializeField] private Sprite[] _fatigueLoopRight;
    [SerializeField] private Sprite[] _fatigueLoopLeft;
    [Tooltip("SORTIE de fatigue : jouée une fois quand l'endurance revient, puis idle.")]
    [SerializeField] private Sprite[] _fatigueExitRight;
    [SerializeField] private Sprite[] _fatigueExitLeft;

    [Header("Anim corps degaine/rengaine OBJETS (PARTAGEE - differente des armes)")]
    [SerializeField] private Sprite[] _objectDrawRight;
    [SerializeField] private Sprite[] _objectDrawLeft;
    [SerializeField] private Sprite[] _objectSheathRight;
    [SerializeField] private Sprite[] _objectSheathLeft;

    [Header("=== Timing anim combat ===")]
    [SerializeField, Range(0.03f, 0.12f)] private float _hitFrameTime = 0.06f;
    [SerializeField, Range(0.03f, 0.15f)] private float _parryFrameTime = 0.06f;
    [SerializeField, Range(0.04f, 0.15f)] private float _drawFrameTime = 0.08f;
    [SerializeField, Range(0.04f, 0.12f)] private float _attack1FrameTime = 0.07f;
    [SerializeField, Range(0.04f, 0.12f)] private float _attack2FrameTime = 0.06f;
    [SerializeField, Range(0.04f, 0.15f)] private float _sheathFrameTime = 0.08f;

    [Header("=== Timing fatigue ===")]
    [SerializeField, Range(0.04f, 0.3f)] private float _fatigueEntryFrameTime = 0.10f;
    [SerializeField, Range(0.06f, 0.5f)] private float _fatigueLoopFrameTime = 0.18f;
    [SerializeField, Range(0.04f, 0.3f)] private float _fatigueExitFrameTime = 0.10f;

    // Etat du calque tenu (arme/objet degaine) — ecrit par mele/loadout via les proprietes.
    private bool _weaponOut = false;
    private bool _objectOut = false;
    public bool WeaponOut { get => _weaponOut; set => _weaponOut = value; }
    public bool ObjectOut { get => _objectOut; set => _objectOut = value; }
    public void ClearWeaponAndObject() { _weaponOut = false; _objectOut = false; }

    // =========================================================================
    // S4 — Animation de FATIGUE (épuisé) : entrée → boucle respiration → sortie.
    //
    //  • Posé par le statut « epuise » (OnStatusChanged) : entrée une fois, puis boucle.
    //  • Le HURT (HeroMelee.PlayHitAnimation) coupe la boucle le temps du heurt
    //    (SuspendFatigueForHurt) puis la relance (ResumeFatigueLoop) si toujours épuisé.
    //  • Retiré (endurance revenue) : sortie une fois, puis idle.
    // Purement visuel : le blocage des actions reste porté par le statut (HeroState.IsBlocked).
    // Orientation gauche/droite selon le regard courant du héros (HeroCombat.FaceDroite).
    // =========================================================================

    private bool _isFatigued;
    private bool _fatigueExiting;
    private Coroutine _fatigueCo;

    /// <summary>Le héros joue-t-il l'anim de fatigue (statut épuisé actif, entrée+boucle) ?</summary>
    public bool IsFatigued => _isFatigued;

    /// <summary>Les visuels de fatigue possèdent-ils le corps (entrée+boucle OU sortie en cours) ?
    /// Sert à bloquer la dégaine/rengaine auto (HeroMelee.OnThreatChanged) sur TOUTE la durée.</summary>
    public bool FatigueOwnsBody => _isFatigued || _fatigueExiting;

    /// <summary>S6 — l'anim de SORTIE de fatigue est-elle en cours ? (le tour ennemi attend sa
    /// fin avant l'action de l'ennemi suivant, quand on récupère un point en pleine salve.)</summary>
    public bool IsFatigueExiting => _fatigueExiting;

    private bool FatigueFaceRight()
    {
        var hc = HeroCombat.Instance;
        if (hc != null) return hc.FaceDroite;
        return _lastDir.x >= 0;   // repli : dernière orientation horizontale
    }

    /// <summary>Statut épuisé posé : entrée en fatigue puis boucle respiration.</summary>
    public void BeginFatigue()
    {
        _isFatigued = true;
        RestartFatigue(playEntry: true);
    }

    /// <summary>Statut épuisé retiré (endurance revenue) : stoppe la boucle, joue la sortie,
    /// puis rengaine l'arme de combat si on est encore en confrontation. Si le héros est MORT,
    /// pas de sortie : on coupe net (PlayDeath possède le sprite).</summary>
    public void EndFatigue()
    {
        _isFatigued = false;
        if (_fatigueCo != null) { StopCoroutine(_fatigueCo); _fatigueCo = null; }

        if (State != null && State.IsDead) return;   // mort : aucune sortie, cadavre affiché par PlayDeath
        _fatigueCo = StartCoroutine(FatigueExitRoutine());
    }

    /// <summary>Coupe NET l'anim de fatigue, sans sortie ni reprise (mort). Le sprite courant
    /// est laissé à l'appelant (PlayDeath affiche le cadavre).</summary>
    public void StopFatigueHard()
    {
        _isFatigued = false;
        if (_fatigueCo != null) { StopCoroutine(_fatigueCo); _fatigueCo = null; }
    }

    /// <summary>Coupe la boucle respiration pour laisser jouer le hurt (sans quitter l'état fatigué).</summary>
    public void SuspendFatigueForHurt()
    {
        if (_fatigueCo != null) { StopCoroutine(_fatigueCo); _fatigueCo = null; }
    }

    /// <summary>Après le hurt : relance la boucle respiration si toujours épuisé.</summary>
    public void ResumeFatigueLoop()
    {
        if (!_isFatigued) return;
        RestartFatigue(playEntry: false);   // direct à la respiration (pas de ré-entrée)
    }

    private void RestartFatigue(bool playEntry)
    {
        if (_fatigueCo != null) { StopCoroutine(_fatigueCo); _fatigueCo = null; }
        _fatigueCo = StartCoroutine(FatigueRoutine(playEntry));
    }

    private IEnumerator FatigueRoutine(bool playEntry)
    {
        bool right = FatigueFaceRight();
        // Épuisé : on n'affiche pas d'arme tenue pendant la respiration.
        SetWeaponVisible(false);

        if (playEntry)
        {
            var entry = right ? _fatigueEntryRight : _fatigueEntryLeft;
            int en = entry != null ? entry.Length : 0;
            for (int i = 0; i < en; i++)
            {
                SetBodySprite(entry[i]);
                yield return new WaitForSeconds(_fatigueEntryFrameTime);
            }
        }

        var loop = right ? _fatigueLoopRight : _fatigueLoopLeft;
        int n = loop != null ? loop.Length : 0;
        if (n == 0) { _fatigueCo = null; yield break; }

        int f = 0;
        while (true)
        {
            SetBodySprite(loop[f]);
            f = (f + 1) % n;
            yield return new WaitForSeconds(_fatigueLoopFrameTime);
        }
    }

    private IEnumerator FatigueExitRoutine()
    {
        _fatigueExiting = true;   // la dégaine auto reste bloquée jusqu'à la toute fin de la sortie
        bool right = FatigueFaceRight();
        var exit = right ? _fatigueExitRight : _fatigueExitLeft;
        int n = exit != null ? exit.Length : 0;
        for (int i = 0; i < n; i++)
        {
            SetBodySprite(exit[i]);
            yield return new WaitForSeconds(_fatigueExitFrameTime);
        }
        _fatigueCo = null;
        _fatigueExiting = false;   // sortie finie : on laisse la dégaine ci-dessous prendre le relais

        // Puis on ENCHAÎNE la dégaine de l'arme si on est encore en confrontation, sinon idle.
        // (Jamais avant d'avoir regagné un point : on n'arrive ici que sur retrait d'« epuise ».)
        var hc = HeroCombat.Instance;
        if (hc != null) hc.DrawAfterFatigue();
        else SetIdle();
    }

    // ----- Primitives de dessin -----
    public void SetBodySprite(Sprite s) { if (_sr != null && s != null) _sr.sprite = s; }
    public void SetWeaponSprite(Sprite s) { if (_weaponSr != null) _weaponSr.sprite = s; }
    public void SetWeaponVisible(bool visible) { if (_weaponSr != null) _weaponSr.enabled = visible; }

    // ----- Idle de COMBAT partagé (agnostique de l'arme) -----
    // Pose « arme en main au repos » = derniere frame de degaine (corps + calque) de l'arme
    // COURANTE. Alimente par HeroMelee (epee) ET HeroLoadout (arc/javelot) a chaque degaine,
    // pour que tout retour a l'idle affiche l'arme REELLEMENT selectionnee (fini la dague
    // affichee avec l'arc). Un calque vide (arc/javelot sans WeaponVisualSet) => sprite null
    // sur le calque = rien d'affiche, seul le corps tient l'arme — ce qui est correct.
    // Idle de combat DIRECTIONNEL : on stocke les DEUX côtés (posés à la dégaine) et
    // ShowCombatIdle choisit selon le regard COURANT (HeroCombat.FaceDroite). Avant, un seul
    // sprite était figé à l'orientation de la dégaine → l'idle ne suivait pas les changements
    // de facing (parade/attaque) et le héros « reprenait » l'orientation de la dégaine.
    private Sprite _combatIdleBodyR, _combatIdleWeaponR;
    private Sprite _combatIdleBodyL, _combatIdleWeaponL;

    public void SetCombatIdle(Sprite bodyR, Sprite weaponR, Sprite bodyL, Sprite weaponL)
    {
        _combatIdleBodyR = bodyR; _combatIdleWeaponR = weaponR;
        _combatIdleBodyL = bodyL; _combatIdleWeaponL = weaponL;
    }

    public void ShowCombatIdle()
    {
        // S4 : idem SetIdle — pas de repos de combat par-dessus la boucle de fatigue.
        if (_isFatigued) return;

        bool right = HeroCombat.Instance != null ? HeroCombat.Instance.FaceDroite : _lastDir.x >= 0;
        Sprite body = right ? _combatIdleBodyR : _combatIdleBodyL;
        Sprite weapon = right ? _combatIdleWeaponR : _combatIdleWeaponL;

        if (_sr != null && body != null) _sr.sprite = body;
        if (_weaponSr != null)
        {
            _weaponSr.enabled = true;
            _weaponSr.sprite = weapon;   // null = calque vide (arc/javelot) → rien, OK
        }
    }

    public void SetFrame(Sprite[] body, Sprite[] weapon, int i)
    {
        if (_sr != null && body != null && i < body.Length && body[i] != null)
            _sr.sprite = body[i];
        if (_weaponSr != null)
            _weaponSr.sprite = (weapon != null && i < weapon.Length) ? weapon[i] : null;
    }

    /// Joue une paire corps/arme en synchronisation.
    public IEnumerator PlayAnim(Sprite[] body, Sprite[] weapon, float frameTime)
    {
        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            SetFrame(body, weapon, i);
            yield return new WaitForSeconds(frameTime);
        }
    }

    public Sprite GetLast(Sprite[] arr)
    {
        if (arr == null) return null;
        for (int i = arr.Length - 1; i >= 0; i--)
            if (arr[i] != null) return arr[i];
        return null;
    }

    // ----- Visuel d'arme (WeaponVisualSet) -----
    public WeaponVisualSet MeleeWeaponVisual => _weapon;
    public void SetWeapon(WeaponVisualSet weapon) => _weapon = weapon;

    // Set de l'arme COURANTE, pousse par HeroLoadout a chaque degaine. Pilote le calque d'arme
    // pendant la COURSE en combat pour qu'il suive l'arme selectionnee (point 5). On NE touche
    // PAS a _weapon (reference du set epee, derivee par HeroLoadout.GetSelProfile pour l'epee).
    private WeaponVisualSet _currentWeaponSet;
    public void SetCurrentWeaponSet(WeaponVisualSet set) => _currentWeaponSet = set;

    /// Recupere un tableau d'arme (droite/gauche) depuis le WeaponVisualSet courant.
    public Sprite[] WeaponArr(bool right,
        System.Func<WeaponVisualSet, Sprite[]> pickRight,
        System.Func<WeaponVisualSet, Sprite[]> pickLeft)
    {
        if (_weapon == null) return null;
        return right ? pickRight(_weapon) : pickLeft(_weapon);
    }

    // ----- Accesseurs des sprites de corps (resolus par cote) -----
    public Sprite[] SwordDraw(bool right) => right ? _drawRight : _drawLeft;
    public Sprite[] SwordAttack1(bool right) => right ? _attack1Right : _attack1Left;
    public Sprite[] SwordAttack2(bool right) => right ? _attack2Right : _attack2Left;
    public Sprite[] SwordSheath(bool right) => right ? _sheathRight : _sheathLeft;
    public Sprite[] SwordHit(bool right) => right ? _hitRight : _hitLeft;
    public Sprite[] ParryBody(bool right) => right ? _parryRight : _parryLeft;
    public Sprite[] DodgeBody(bool right) => right ? _dodgeRight : _dodgeLeft;
    public Sprite[] ObjectDraw(bool right) => right ? _objectDrawRight : _objectDrawLeft;
    public Sprite[] ObjectSheath(bool right) => right ? _objectSheathRight : _objectSheathLeft;

    // ----- Accesseurs des timings -----
    public float HitFrameTime => _hitFrameTime;
    public float ParryFrameTime => _parryFrameTime;
    public float DrawFrameTime => _drawFrameTime;
    public float Attack1FrameTime => _attack1FrameTime;
    public float Attack2FrameTime => _attack2FrameTime;
    public float SheathFrameTime => _sheathFrameTime;
}
