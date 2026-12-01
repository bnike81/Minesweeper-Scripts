using System.Collections;
using UnityEngine;

/// <summary>
/// WolfTrapEffect - Piege a loup pose au sol (effet deposable).
///
/// Machine d'etats - ennemis AU SOL uniquement (les VOLANTS sont exemptes) :
///   - Arrivee (l'ennemi se deplace sur la case) : le piege se referme, -0.5 HP, passif
///     (il a bouge, il n'attaque pas).
///   - Tour +1 (debattement) : jet 50 % (reglable).
///       * Reussi -> libere, le piege casse, l'ennemi AGIT normalement des ce tour.
///       * Rate   -> -0.5 HP, passif ce tour, MAIS le piege se desamorce a la FIN du tour
///                   -> l'ennemi est DEJA LIBRE au tour suivant.
///   -> Blocage de 2 tours maximum.
///
/// Sprites "arme" / "declenche" assignes dans l'Inspector du prefab. Rendu SOUS les ennemis.
/// </summary>
public class WolfTrapEffect : DeployableEffect, IHeroTrap
{
    [Header("Visuel")]
    [Tooltip("Sprite du piege ARME (machoires ouvertes).")]
    [SerializeField] private Sprite _armedSprite;
    [Tooltip("Sprite du piege DECLENCHE/referme (machoires fermees).")]
    [SerializeField] private Sprite _sprungSprite;
    [Tooltip("Ordre de tri : SOUS les ennemis (ennemis ~ 7). Surface.")]
    [SerializeField] private int _sortingOrderSurface = 3;
    [Tooltip("Ordre de tri en grotte (sous le fog cave ~ 8).")]
    [SerializeField] private int _sortingOrderCave = 5;

    [Header("Degats / liberation")]
    [Tooltip("Degat en DEMI-COEURS inflige a l'arrivee et a chaque debattement rate. 1 = 0.5 HP.")]
    [SerializeField, Min(0)] private int _struggleHalfHearts = 1;
    [Tooltip("Probabilite de se liberer au 1er debattement (tour +1). 0.5 = 50 %.")]
    [SerializeField, Range(0f, 1f)] private float _releaseChance = 0.5f;

    [Header("Timing feedback")]
    [SerializeField, Range(0f, 1f)] private float _struggleFeedbackTime = 0.35f;

    private SpriteRenderer _sr;
    private bool _consumed; // declenche par un ennemi (ne re-piege pas un 2e)

    protected override void OnDeployed()
    {
        _sr = GetComponent<SpriteRenderer>();
        if (_sr == null) _sr = gameObject.AddComponent<SpriteRenderer>();
        if (_armedSprite != null) _sr.sprite = _armedSprite;
        _sr.sortingLayerName = "CellContent";
        _sr.sortingOrder = (Layer == GridLayer.Underground) ? _sortingOrderCave : _sortingOrderSurface;
        // leger recul en Z pour rester derriere les ennemis en cas d'egalite d'ordre
        var p = transform.position; p.z += 0.05f; transform.position = p;
    }

    /// <summary>Un ennemi arrive sur la case : referme le piege si eligible
    /// (au sol, vivant, pas deja piege).</summary>
    public override void OnEnemyEntered(EnemyInstance enemy)
    {
        if (_consumed || enemy == null || enemy.IsDead) return;
        if (enemy.IsTrapped) return;
        if (IsFlying(enemy)) return; // volants exemptes

        _consumed = true;
        if (_sr != null && _sprungSprite != null) _sr.sprite = _sprungSprite;

        enemy.SetTrapped(this);                        // struggle = 0
        enemy.ReceiveTrapDamage(_struggleHalfHearts);  // -0.5 HP a l'arrivee
    }

    /// <summary>Resolution d'un tour de debattement (appelee en tete de EnemyBehaviour.TakeTurn
    /// pour un ennemi piege). Retourne TRUE si l'ennemi est LIBERE ce tour (piege casse -> il agit
    /// normalement). FALSE = reste bloque (tour passif).</summary>
    public bool ResolveStruggle(EnemyInstance enemy)
    {
        if (enemy == null) return true;

        bool free = Random.value < _releaseChance;   // tour de debattement : jet 50 %

        if (free)
        {
            // Reussi : libere, le piege casse, l'ennemi agit normalement DES ce tour.
            enemy.ClearTrap();
            Remove();
            return true;
        }

        // Rate : 2e degat, passif CE tour, MAIS le piege se desamorce a la fin du tour
        // -> l'ennemi est deja libre au tour suivant.
        enemy.ReceiveTrapDamage(_struggleHalfHearts);
        enemy.ClearTrap();
        Remove();
        return false;
    }

    /// <summary>Petit feedback de temps passe a se debattre (tour passif).</summary>
    public IEnumerator PlayStruggleFeedback()
    {
        yield return new WaitForSeconds(_struggleFeedbackTime);
    }

    // =========================================================================
    // IHeroTrap - le piege se retourne contre le HEROS s'il marche dessus avant
    // qu'un ennemi ne le declenche. Memes probabilites et degats que pour les ennemis.
    // =========================================================================

    /// <summary>Arme pour le heros tant qu'il n'a pas ete declenche (par un ennemi ou le heros).</summary>
    public bool IsArmedForHero => !_consumed;

    /// <summary>Le heros arrive sur la case : le piege se referme sur LUI (-0.5 HP, bloque).</summary>
    public bool OnHeroStepOn()
    {
        if (_consumed) return false;
        _consumed = true;
        if (_sr != null && _sprungSprite != null) _sr.sprite = _sprungSprite;

        EventBus.Publish(new OnPlayerDamaged { DamageHalfHearts = _struggleHalfHearts });

        // ─── Chantier ③ 3b : le STATUT verrouille, plus le piege ──────────────
        //
        // Avant : SetLockedPhase(true, HeroPhase.Trapped, ...) appele directement
        // ici. Le piege posait donc lui-meme une phase de machine a etats, alors
        // que du cote des ennemis le meme effet passait par deux champs de
        // EnemyInstance. Deux mecanismes pour un seul effet de jeu.
        //
        // Maintenant : on pose le statut « entrave », et StatusHolder pilote le
        // verrou. Le comportement visible est identique, mais l entrave est enfin
        // la MEME chose pour le heros et pour les ennemis — c est ce qui permettra
        // a un sort d entraver sans retoucher ni le piege ni la FSM.
        //
        // Aucun asset a preparer : StatusCatalog fabrique l entrave en code.
        var holder = StatusHolder.Hero;
        if (holder != null) holder.Apply(StatusCatalog.EntraveData);

        EventBus.Publish(new OnNotification
        {
            Message = "PIEGE ! Cliquer pour se liberer...",
            Type = NotificationType.Warning
        });
        return true; // bloque le heros
    }

    /// <summary>Clic de debattement du heros : jet 50 % (comme les ennemis). Rate -> 2e degat.
    /// Dans tous les cas le heros est libere apres 1 debattement (2 "tours" max) et le piege casse.</summary>
    public bool OnHeroStruggle()
    {
        bool free = Random.value < _releaseChance;
        if (!free)
            EventBus.Publish(new OnPlayerDamaged { DamageHalfHearts = _struggleHalfHearts });

        // Retirer le statut relache le verrou (voir StatusHolder.RefreshActionLock).
        var holder = StatusHolder.Hero;
        if (holder != null) holder.Remove(StatusCatalog.Entrave);

        EventBus.Publish(new OnNotification
        {
            Message = "Libere du piege !",
            Type = NotificationType.Info
        });
        Remove(); // le piege se desamorce et disparait
        return false; // libere
    }

    private static bool IsFlying(EnemyInstance e)
    {
        var data = EnemyDatabase.Instance != null ? EnemyDatabase.Instance.Get(e.EnemyType) : null;
        return data != null && data.behavior == EnemyBehaviorType.FlyingMelee;
    }
}
