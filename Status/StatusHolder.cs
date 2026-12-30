using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// StatusHolder — porte les statuts actifs d UNE créature (héros ou ennemi).
///
/// Le même composant pour les deux camps : c est tout l intérêt du chantier ③.
/// Avant, l entrave du piège était gérée d un côté par une phase de machine à
/// états du héros, de l autre par deux champs sur EnemyInstance — deux
/// mécanismes pour un seul effet de jeu.
///
/// ─── INSTALLATION : AUCUNE ───
///
/// Le composant s ajoute tout seul, à l exécution, via StatusHolder.For(go).
/// Rien à poser sur le prefab du héros ni sur ceux des ennemis, et aucun nouvel
/// ennemi à ne pas oublier plus tard.
///
/// ─── L HORLOGE ───
///
/// Ce porteur ne décompte RIEN de lui-même : c est StatusRegistry qui appelle
/// Tick() sur tous les porteurs, une fois par tour. Un tour = une action du héros
/// terminée (OnHeroActionComplete), en combat comme en mode libre. Avoir une seule
/// horloge pour les statuts, les effets déposables et les rondes évite que chaque
/// système compte les tours à sa façon.
///
/// ─── CE QUI EST BRANCHÉ (sous-étape 3b) ───
///
/// BlocksAction PILOTE le verrou du héros : appliquer un statut bloquant appelle
/// HeroState.SetLockedPhase(true, HeroPhase.Trapped), le retirer relâche. Le piège
/// à loup et TrapInstance ne touchent plus à la machine à états — ils posent et
/// retirent le statut « entrave », et le verrou suit.
///
/// Côté ennemis, EnemyInstance.IsTrapped interroge ce porteur. Un seul mécanisme
/// pour les deux camps, ce qui était tout le but du chantier ③.
///
/// ─── CE QUI EST BRANCHÉ (sous-étape 3c) ───
///
/// BlocksPerception répond pour la cécité (EnemyInstance.IsBlinded) et HidesBearer
/// pour la dissimulation (StatusHolder.HeroIsHidden). Le fumigène pose et retire
/// ces deux statuts ; TurnManager et EnemyBehaviour ne connaissent plus que les
/// statuts, et ne référencent plus SmokeEffect.
///
/// Les trois mécaniques du jeu passent donc par ce porteur : entrave, cécité,
/// dissimulation. Un sort n a plus rien à inventer pour en appliquer une.
/// </summary>
public class StatusHolder : MonoBehaviour
{
    /// <summary>Un statut en cours sur cette créature.</summary>
    public class ActiveStatus
    {
        public StatusEffectData Data;
        public int RemainingTurns;   // 0 avec Data.durationTurns == 0 => permanent
        public int Stacks = 1;

        public bool IsPermanent => Data != null && Data.durationTurns <= 0;
    }

    private readonly List<ActiveStatus> _active = new List<ActiveStatus>();

    /// <summary>Statuts en cours. Lecture seule — passer par Apply / Remove.</summary>
    public IReadOnlyList<ActiveStatus> Active => _active;

    // =========================================================================
    // Accès — le composant s auto-installe
    // =========================================================================

    /// <summary>
    /// Porteur de statuts de cet objet, créé à la volée s il n existe pas encore.
    /// C est le seul point d entrée : aucun setup en scène ni en prefab.
    /// </summary>
    public static StatusHolder For(GameObject go)
    {
        if (go == null) return null;
        var h = go.GetComponent<StatusHolder>();
        if (h == null) h = go.AddComponent<StatusHolder>();
        return h;
    }

    /// <summary>
    /// Porteur du héros, créé à la volée s il n existe pas encore. Null seulement
    /// si le héros n est pas dans la scène. À utiliser pour POSER un statut.
    /// </summary>
    public static StatusHolder Hero
    {
        get
        {
            var hc = HeroController.Instance;
            return hc != null ? For(hc.gameObject) : null;
        }
    }

    /// <summary>
    /// Porteur du héros s il existe DÉJÀ, sans le créer. À utiliser pour
    /// INTERROGER : une lecture n a aucune raison d ajouter un composant, et
    /// HeroIsHidden est lu plusieurs fois par tour.
    /// </summary>
    private static StatusHolder HeroIfAny
    {
        get
        {
            var hc = HeroController.Instance;
            return hc != null ? hc.GetComponent<StatusHolder>() : null;
        }
    }

    /// <summary>
    /// Le héros est-il dissimulé — invisible pour TOUS les ennemis, où qu ils se
    /// trouvent ? Remplace SmokeEffect.IsHeroHidden().
    ///
    /// Statique parce que les appelants (TurnManager, EnemyBehaviour) raisonnent
    /// sur un ennemi et n ont pas de référence au héros sous la main : c est une
    /// propriété du héros, lue depuis l autre camp.
    /// </summary>
    public static bool HeroIsHidden
    {
        get
        {
            var h = HeroIfAny;
            return h != null && h.HidesBearer;
        }
    }

    /// <summary>
    /// Le héros a-t-il un statut qui BLOQUE ses actions (épuisé, entrave) ? Source de vérité
    /// unique pour « le héros ne peut rien faire ». Lu à chaque frame (HeroState.IsBlocked et
    /// les routeurs d entrée), donc via HeroIfAny — aucune création de composant.
    ///
    /// Pourquoi statique et pourquoi ici : avant, le blocage reposait sur la PHASE de la FSM
    /// (Trapped) via le flag _isUILocked. Mais ce flag est remis à false dès que la phase
    /// repasse en Idle (fin d anim, ou flinch après un coup encaissé), et le statut n était
    /// PAS reconsulté — le héros « épuisé » pouvait donc rejouer après s être fait toucher.
    /// On interroge désormais le STATUT directement : tant qu il bloque, le héros ne peut rien.
    /// </summary>
    public static bool HeroActionsBlocked
    {
        get
        {
            var h = HeroIfAny;
            return h != null && h.BlocksAction;
        }
    }

    /// <summary>
    /// Le héros est-il ACCROUPI (mode furtif, chantier C8) ? Lu par l input (bloque l attaque,
    /// pilote le relevé) et, en C8.4, par la perception (occultation accroupie, par ennemi).
    /// Via HeroIfAny — lecture seule, aucune création de composant.
    /// </summary>
    public static bool HeroIsCrouched
    {
        get
        {
            var h = HeroIfAny;
            return h != null && h.Has(StatusCatalog.Accroupi);
        }
    }

    /// <summary>Accroupit le héros (pose « accroupi »). Appelé par l input CTRL en mode libre.</summary>
    public static void Crouch() => Hero?.Apply(StatusCatalog.AccroupiData);

    /// <summary>Relève le héros (retire « accroupi »). Appelé par l input CTRL, et d office quand
    /// le héros est repéré (début de confrontation).</summary>
    public static void StandUp() => HeroIfAny?.Remove(StatusCatalog.Accroupi);

    private void OnEnable() => StatusRegistry.Register(this);
    private void OnDisable() => StatusRegistry.Unregister(this);

    // =========================================================================
    // Application / retrait
    // =========================================================================

    /// <summary>
    /// Applique un statut. Si le statut est déjà présent :
    ///   - non cumulable -> la durée repart à neuf (remarcher dans la fumée relance
    ///     le compteur, ce qui est le comportement actuel du fumigène) ;
    ///   - cumulable     -> une pile de plus, et la durée repart à neuf aussi.
    /// turnsOverride permet à l appelant d imposer une durée (un piège plus solide
    /// qu un autre) sans créer un asset par variante ; -1 = durée de l asset.
    /// </summary>
    public void Apply(StatusEffectData data, int turnsOverride = -1)
    {
        if (data == null || !data.IsValid)
        {
            Debug.LogWarning($"[Status] Statut invalide appliqué sur {name} " +
                             $"(asset null ou id vide) — ignoré.");
            return;
        }

        int turns = turnsOverride >= 0 ? turnsOverride : data.durationTurns;

        var existing = Find(data.id);
        if (existing != null)
        {
            if (data.stackable) existing.Stacks++;
            existing.RemainingTurns = turns;
            Publish(data.id, true, existing.RemainingTurns);
            return;
        }

        _active.Add(new ActiveStatus
        {
            Data = data,
            RemainingTurns = turns,
            Stacks = 1
        });
        Publish(data.id, true, turns);
        RefreshActionLock();
    }

    /// <summary>Retire un statut, quelles que soient ses piles. Sans effet s il est absent.</summary>
    public void Remove(string id)
    {
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            if (_active[i].Data != null && _active[i].Data.id == id)
            {
                _active.RemoveAt(i);
                Publish(id, false, 0);
            }
        }
        RefreshActionLock();
    }

    /// <summary>Retire tous les statuts (mort, nouvelle partie, régénération de grille).</summary>
    public void RemoveAll()
    {
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            string id = _active[i].Data != null ? _active[i].Data.id : null;
            _active.RemoveAt(i);
            if (id != null) Publish(id, false, 0);
        }
        RefreshActionLock();
    }

    // =========================================================================
    // Interrogation
    // =========================================================================

    public bool Has(string id) => Find(id) != null;

    public int RemainingTurns(string id)
    {
        var s = Find(id);
        return s != null ? s.RemainingTurns : 0;
    }

    public int Stacks(string id)
    {
        var s = Find(id);
        return s != null ? s.Stacks : 0;
    }

    /// <summary>Un statut en cours empêche-t-il d agir ? (entrave)</summary>
    public bool BlocksAction
    {
        get
        {
            for (int i = 0; i < _active.Count; i++)
                if (_active[i].Data != null && _active[i].Data.blocksAction) return true;
            return false;
        }
    }

    /// <summary>Un statut en cours empêche-t-il de percevoir le héros ? (cécité)</summary>
    public bool BlocksPerception
    {
        get
        {
            for (int i = 0; i < _active.Count; i++)
                if (_active[i].Data != null && _active[i].Data.blocksPerception) return true;
            return false;
        }
    }

    /// <summary>
    /// Un statut en cours empêche-t-il les AUTRES de percevoir ce porteur ?
    /// (dissimulation). L inverse de BlocksPerception : empêche d être vu, pas de voir.
    /// </summary>
    public bool HidesBearer
    {
        get
        {
            for (int i = 0; i < _active.Count; i++)
                if (_active[i].Data != null && _active[i].Data.hidesBearer) return true;
            return false;
        }
    }

    private ActiveStatus Find(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        for (int i = 0; i < _active.Count; i++)
            if (_active[i].Data != null && _active[i].Data.id == id) return _active[i];
        return null;
    }

    // =========================================================================
    // Décompte — appelé par StatusRegistry, une fois par tour
    // =========================================================================

    /// <summary>
    /// Décompte d un tour : applique les dégâts périodiques, puis retire les
    /// statuts arrivés à expiration. Les statuts permanents (durée 0) ne
    /// décomptent pas.
    /// </summary>
    public void Tick()
    {
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var s = _active[i];
            if (s.Data == null) { _active.RemoveAt(i); continue; }

            if (s.Data.damagePerTurnHalfHearts > 0)
                ApplyPeriodicDamage(s.Data.damagePerTurnHalfHearts * Mathf.Max(1, s.Stacks));

            if (s.IsPermanent) continue;

            s.RemainingTurns--;
            if (s.RemainingTurns <= 0)
            {
                string id = s.Data.id;
                _active.RemoveAt(i);
                Publish(id, false, 0);
            }
            else
            {
                Publish(s.Data.id, true, s.RemainingTurns);
            }
        }

        // Un statut bloquant a pu expirer pendant ce décompte : relâcher le verrou.
        RefreshActionLock();
    }

    // =========================================================================
    // Verrou du héros — le statut PILOTE la machine à états (sous-étape 3b)
    // =========================================================================

    /// <summary>
    /// Vrai si c est NOUS qui tenons le verrou du héros en ce moment. Sert à ne
    /// relâcher que ce qu on a posé : si un jour un autre système verrouille le
    /// héros pour sa propre raison, on ne le déverrouille pas à sa place.
    /// </summary>
    private bool _lockHeld;

    /// <summary>
    /// Aligne le verrou de la machine à états du héros sur l état réel des
    /// statuts. Appelé après chaque application, retrait et décompte.
    ///
    /// ─── POURQUOI PILOTER ET NON REMPLACER ───
    ///
    /// La FSM dit ce que le héros FAIT à l instant (Idle, Moving, Attacking,
    /// Trapped) ; le statut dit ce qu il SUBIT. Les deux restent, mais avec un
    /// seul sens de dépendance : le statut décide, la FSM obéit. Avant, le piège
    /// posait la phase lui-même, donc « le héros peut-il agir » avait deux
    /// réponses possibles selon qui on interrogeait.
    ///
    /// Rien ne change pour les lecteurs existants : HeroStateMachine.IsTrapped
    /// (phase == Trapped) répond exactement comme avant, et la boucle de
    /// débattement de HeroController continue de fonctionner telle quelle.
    ///
    /// ─── LIMITE ASSUMÉE ───
    ///
    /// La phase posée est toujours HeroPhase.Trapped, parce que c est la seule
    /// phase de blocage que la FSM connaisse aujourd hui. Un futur statut
    /// bloquant d une autre nature (gel, étourdissement) affichera donc « piégé ».
    /// Le jour où ça gêne, on ajoute un champ de phase à StatusEffectData — pas
    /// avant, pour ne pas inventer une donnée sur un cas qui n existe pas encore.
    ///
    /// Les ennemis ne passent pas par ici : EnemyBehaviour interroge
    /// EnemyInstance.IsTrapped, qui interroge ce porteur.
    /// </summary>
    private void RefreshActionLock()
    {
        bool shouldLock = BlocksAction;
        if (shouldLock == _lockHeld) return;    // rien n a changé

        // Seul le héros a une machine à états à verrouiller.
        if (GetComponent<HeroController>() == null) return;

        var fsm = HeroState.Instance;
        if (fsm == null) return;

        _lockHeld = shouldLock;
        fsm.SetLockedPhase(
            shouldLock,
            HeroPhase.Trapped,
            shouldLock ? "StatusHolder." + FirstBlockingId() : "StatusHolder.libere");
    }

    /// <summary>Identifiant du premier statut bloquant, pour la trace de SetLockedPhase.</summary>
    private string FirstBlockingId()
    {
        for (int i = 0; i < _active.Count; i++)
            if (_active[i].Data != null && _active[i].Data.blocksAction) return _active[i].Data.id;
        return "?";
    }

    /// <summary>
    /// Dégâts périodiques, routés vers le bon destinataire.
    ///
    /// Le héros passe par OnPlayerDamaged (en demi-cœurs), les ennemis par
    /// ReceiveTrapDamage, qui est déjà la voie utilisée par le piège à loup et qui
    /// gère la secousse et la mort. Un seul endroit à faire évoluer si un jour on
    /// veut des dégâts qui ignorent l armure.
    /// </summary>
    private void ApplyPeriodicDamage(int halfHearts)
    {
        if (halfHearts <= 0) return;

        var hc = GetComponent<HeroController>();
        if (hc != null)
        {
            EventBus.Publish(new OnPlayerDamaged { DamageHalfHearts = halfHearts });
            return;
        }

        var ei = GetComponent<EnemyInstance>();
        if (ei != null && !ei.IsDead) ei.ReceiveTrapDamage(halfHearts);
    }

    private void Publish(string id, bool applied, int remaining)
    {
        EventBus.Publish(new OnStatusChanged
        {
            Target = gameObject,
            Id = id,
            Applied = applied,
            RemainingTurns = remaining
        });
    }
}
