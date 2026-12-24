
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

        // C1-b : en combat mêlée (épée en main), le calque arme suit la course.
        // Si l'array de course arme est vide (pas encore fourni), on laisse le sprite
        // d'arme courant (tenu) → l'épée reste visible, juste non animée.
        if (_weaponSr != null && HeroCombat.Instance != null && HeroCombat.Instance.IsInCombat)
        {
            var warr = GetWeaponRunArr(dir);
            if (warr != null && frame < warr.Length && warr[frame] != null)
                _weaponSr.sprite = warr[frame];
        }
    }

    private Sprite[] GetWeaponRunArr(Vector2Int d)
    {
        if (_weapon == null) return null;
        var dom = DominantDir(d);
        if (dom == Vector2Int.up) return _weapon.runBack;
        if (dom == Vector2Int.down) return _weapon.runFront;
        if (dom == Vector2Int.right) return _weapon.runRight;
        return _weapon.runLeft;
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

    // Etat du calque tenu (arme/objet degaine) — ecrit par mele/loadout via les proprietes.
    private bool _weaponOut = false;
    private bool _objectOut = false;
    public bool WeaponOut { get => _weaponOut; set => _weaponOut = value; }
    public bool ObjectOut { get => _objectOut; set => _objectOut = value; }
    public void ClearWeaponAndObject() { _weaponOut = false; _objectOut = false; }

    // ----- Primitives de dessin -----
    public void SetBodySprite(Sprite s) { if (_sr != null && s != null) _sr.sprite = s; }
    public void SetWeaponSprite(Sprite s) { if (_weaponSr != null) _weaponSr.sprite = s; }
    public void SetWeaponVisible(bool visible) { if (_weaponSr != null) _weaponSr.enabled = visible; }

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
