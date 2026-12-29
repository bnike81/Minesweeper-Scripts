using UnityEngine;
using System.Collections;

/// <summary>
/// HeroPoses — HC-a (refactor pre-alpha de HeroCombat).
///
/// Poses « tenues » du heros : chute mortelle (PlayDeath), image du mort au repos
/// (ShowDeadIdle), et boucle de sommeil (ShowSleeping / StopSleeping). Extrait de
/// HeroCombat.
///
/// HeroCombat reste le COEUR : il possede les deux SpriteRenderer (corps _sr +
/// calque arme _weaponSr), le facing (_facingRight / FaceDroite) et les primitives
/// de dessin partagees. HeroPoses ne dessine QUE via ces primitives :
///   - SetBodySprite / SetFrame : ecrire le sprite du corps (+ calque arme) ;
///   - SetWeaponVisible / ClearWeaponAndObject : ranger l'arme/l'objet ;
///   - FaceDroite : sens du regard ;
///   - StopCombatAnimations : couper TOUTES les anims de combat avant une pose,
///     a travers les composants (sinon une anim de mele en cours repeindrait
///     l'idle par-dessus le cadavre).
///
/// HeroCombat garde la facade publique (ShowDeadIdle / ShowSleeping / StopSleeping
/// / PlayDeath / IsPlayingDeath / IsSleeping) qui delegue ici — les ~10 appelants
/// externes (SaveGuard, RestController, HeroController, DeathSequence...) ne changent pas.
///
/// A placer sur le MEME GameObject que HeroCombat.
/// </summary>
[RequireComponent(typeof(HeroCombat))]
public class HeroPoses : MonoBehaviour
{
    [Header("Mort")]
    [Tooltip("Chute mortelle, tournee vers la droite.")]
    [SerializeField] private Sprite[] _deathRight;
    [Tooltip("Chute mortelle, tournee vers la gauche. Laisse vide pour reutiliser la droite.")]
    [SerializeField] private Sprite[] _deathLeft;
    [Tooltip("Duree d une image de la chute. Plus lent qu un heurt : on veut la voir.")]
    [SerializeField, Range(0.04f, 0.40f)] private float _deathFrameTime = 0.12f;

    [Header("Dead idle (mort au repos)")]
    [Tooltip("Sprite tenu une fois la chute finie, regard a droite. Vide : la " +
             "derniere image de la chute reste affichee.")]
    [SerializeField] private Sprite _deadIdleRight;
    [Tooltip("Idem, regard a gauche.")]
    [SerializeField] private Sprite _deadIdleLeft;

    [Header("Sommeil (6m-2)")]
    [Tooltip("Images de la boucle de sommeil, de face. Le NOMBRE de frames = la " +
             "taille de ce tableau (regle-la dans l'inspecteur). Vide : la pose " +
             "courante est conservee comme placeholder.")]
    [SerializeField] private Sprite[] _sleepFrames;
    [Tooltip("Duree d'affichage de chaque image de sommeil (secondes).")]
    [SerializeField, Range(0.03f, 1f)] private float _sleepFrameTime = 0.15f;

    private HeroCombat _core;

    /// <summary>La chute mortelle est-elle en train de jouer ?</summary>
    public bool IsPlayingDeath { get; private set; }

    /// <summary>Duree d'une frame de l'anim de mort (Earth Dead). Lu par HeroJump pour
    /// synchroniser le mouvement du rebond-mortel avec la 6e frame (contact sol).</summary>
    public float DeathFrameTime => _deathFrameTime;

    /// <summary>Le heros dort-il ? Garde : empeche ShowIdle de relever le dormeur.</summary>
    public bool IsSleeping { get; private set; }

    private void Awake()
    {
        _core = GetComponent<HeroCombat>();
        if (_core == null) Debug.LogError("[HeroPoses] HeroCombat manquant sur le GO!");
    }

    /// <summary>
    /// Pose l image du mort au repos : le « dead idle ». Si aucun sprite n est
    /// renseigne, on ne touche a RIEN — la derniere image de la chute reste donc
    /// en place, ce qui est exactement le rendu voulu. C est le seul point par
    /// lequel le cadavre reprend un sprite.
    /// </summary>
    public void ShowDeadIdle()
    {
        _core.SetWeaponVisible(false);
        _core.ClearWeaponAndObject();

        Sprite s = _core.FaceDroite ? _deadIdleRight : _deadIdleLeft;
        if (s == null) s = _core.FaceDroite ? _deadIdleLeft : _deadIdleRight;
        if (s != null) _core.SetBodySprite(s);
    }

    // =========================================================================
    // Sommeil (chantier 6m-2)
    // Meme principe que la chute : on coupe d abord toute anim de combat, puis on
    // boucle les images de sommeil jusqu au reveil. L arme est rangee.
    // =========================================================================

    public void ShowSleeping()
    {
        IsSleeping = true;
        _core.StopCombatAnimations();
        _core.SetWeaponVisible(false);
        _core.ClearWeaponAndObject();
        StartCoroutine(SleepLoop());
    }

    private IEnumerator SleepLoop()
    {
        // Pas d images : on garde le sprite courant (placeholder) et on ne boucle rien.
        if (_sleepFrames == null || _sleepFrames.Length == 0) yield break;

        int i = 0;
        while (true)
        {
            _core.SetFrame(_sleepFrames, null, i);   // corps = frame i, calque arme = null
            i = (i + 1) % _sleepFrames.Length;
            yield return new WaitForSeconds(_sleepFrameTime);
        }
    }

    public void StopSleeping()
    {
        if (!IsSleeping) return;
        IsSleeping = false;
        StopAllCoroutines();
        // Le retour a l idle est fait par l appelant (HeroController.TeleportToCave
        // puis SetIdleSprite au reveil) : ce composant ne ressuscite pas un sprite
        // de combat de lui-meme.
    }

    /// <summary>Reset d urgence des poses (chargement / respawn via HeroCombat.ForceReset) :
    /// coupe la boucle de sommeil ou la chute en cours et remet les drapeaux a zero. Le retour
    /// a un sprite vivant ou au dead-idle est fait ensuite par HeroState / l appelant.</summary>
    public void ResetPoses()
    {
        StopAllCoroutines();
        IsSleeping = false;
        IsPlayingDeath = false;
    }

    /// <summary>
    /// Joue la chute mortelle, une fois, et TIENT la derniere image.
    /// Coupe d abord toutes les anims de combat (sinon un heurt/attaque/rengaine en
    /// cours reposerait l idle par-dessus le cadavre). En temps reel : la fin de la
    /// sequence remettra timeScale a zero, WaitForSecondsRealtime l en rend immune.
    /// Sans sprite renseigne, ne fait rien et se termine aussitot.
    /// </summary>
    public void PlayDeath()
    {
        if (IsPlayingDeath) return;

        // Drapeau pose ICI, avant la coroutine : la sequence de mort l attend juste
        // apres cet appel — l ordre est a nous, pas a un detail du moteur.
        IsPlayingDeath = true;

        _core.StopCombatAnimations();
        StartCoroutine(DeathAnimation());
    }

    private IEnumerator DeathAnimation()
    {
        // La machine a etats autorise Dead depuis toutes les phases.
        HeroState.Instance?.SM?.TryTransitionTo(HeroPhase.Dead, "chute mortelle");

        // Une seule serie renseignee sert dans les deux sens.
        Sprite[] body = _core.FaceDroite ? _deathRight : _deathLeft;
        if (body == null || body.Length == 0) body = _core.FaceDroite ? _deathLeft : _deathRight;

        // On meurt desarme : l arme ne doit pas rester en main sur le cadavre.
        _core.SetWeaponVisible(false);
        _core.ClearWeaponAndObject();

        int n = body != null ? body.Length : 0;
        for (int i = 0; i < n; i++)
        {
            _core.SetFrame(body, null, i);
            yield return new WaitForSecondsRealtime(_deathFrameTime);
        }

        // Et on s arrete la. Pas de ShowIdle : le heros est mort. ShowDeadIdle pose
        // le sprite de mort au repos s il est renseigne, sinon ne touche a rien.
        ShowDeadIdle();
        IsPlayingDeath = false;
    }
}
