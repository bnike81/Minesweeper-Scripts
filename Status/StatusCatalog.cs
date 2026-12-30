using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// StatusCatalog — les statuts intégrés au jeu, disponibles sans RIEN préparer.
///
/// ─── POURQUOI CE FICHIER ───
///
/// StatusEffectData est un ScriptableObject : normalement il faut créer un asset
/// et l assigner quelque part dans l Inspector. Pour l entrave du piège à loup
/// ce serait un asset à créer, à ne pas perdre, et à ré-assigner sur chaque
/// prefab de piège — alors que l entrave est une mécanique du jeu, pas un
/// réglage de contenu.
///
/// Ce catalogue fabrique donc ces statuts EN CODE, à la première demande. Le
/// piège fonctionne dès la compilation, sur tous les prefabs existants, sans
/// toucher à un seul Inspector.
///
/// ─── RÉGLER UN STATUT SANS TOUCHER AU CODE (facultatif) ───
///
/// Si un jour tu veux régler un statut intégré depuis l éditeur :
///
///   1. Assets → Create → MinesweeperRPG → Status Effect
///   2. le poser dans un dossier nommé exactement  Assets/Resources/Status/
///   3. nommer le FICHIER avec l identifiant du statut : « entrave.asset »
///   4. dans l asset, mettre le même texte dans le champ « id »
///
/// L asset prend alors la place de la version intégrée, en éditeur comme dans le
/// build. Tant qu il n existe pas, la version intégrée sert : c est le défaut, et
/// aucun avertissement n est émis.
///
/// Resources.Load est volontairement préféré à un auto-enregistrement depuis
/// StatusEffectData.OnEnable : un asset que rien ne référence N EST PAS chargé
/// dans un build, alors qu il l est souvent en éditeur. On aurait eu un statut
/// réglé qui marche dans l éditeur et pas dans l exe — exactement le genre de
/// différence qui se découvre trop tard.
///
/// ─── AJOUTER UN STATUT INTÉGRÉ ───
///
/// Une constante d identifiant + un cas dans BuildBuiltIn. Rien d autre : ni
/// asset, ni enum, ni liste à tenir à jour ailleurs.
/// </summary>
public static class StatusCatalog
{
    // =========================================================================
    // Identifiants — TEXTE, jamais un enum
    //
    // Même principe que les chantiers ④ et ⑤ : un enum se décale dès qu on
    // supprime une valeur, un texte non. C est aussi ce qui permettra de
    // sauvegarder les statuts en cours sans les casser au prochain patch.
    // =========================================================================

    /// <summary>Entravé : ne peut pas agir. C est le piège à loup, héros et ennemis.</summary>
    public const string Entrave = "entrave";

    /// <summary>Aveuglé : ne perçoit plus le héros. C est le fumigène, côté ennemi.</summary>
    public const string Cecite = "cecite";

    /// <summary>Dissimulé : n est plus perçu par les ennemis. C est le fumigène, côté héros.</summary>
    public const string Dissimulation = "dissimulation";

    /// <summary>Épuisé : plus d endurance (stamina 0). Ne peut plus agir — déplacement,
    /// attaque, esquive, parade, objets déployables — seuls les consommables restent
    /// (à brancher quand le système d items existera). C est StaminaManager qui pose et
    /// retire ce statut selon la valeur d endurance ; voir l en-tête de BuildBuiltIn.</summary>
    public const string Epuise = "epuise";

    /// <summary>Accroupi : MODE furtif (chantier C8). Ce n'est PAS un verrou (blocksAction=false) :
    /// seule l'ATTAQUE est interdite (gérée hors statut) ; déplacement et déployables restent
    /// permis. Posé/retiré par l'input CTRL en mode libre, et retiré d'office quand le héros est
    /// repéré (début de confrontation). L'occultation furtive (se cacher derrière un décor) sera
    /// branchée sur ce statut en C8.4, par ennemi, au point de perception.</summary>
    public const string Accroupi = "accroupi";

    // =========================================================================
    // Accès
    // =========================================================================

    private static readonly Dictionary<string, StatusEffectData> _cache
        = new Dictionary<string, StatusEffectData>();

    /// <summary>Définition de l entrave (piège à loup).</summary>
    public static StatusEffectData EntraveData => Get(Entrave);

    /// <summary>Définition de la cécité (fumigène, côté ennemi).</summary>
    public static StatusEffectData CeciteData => Get(Cecite);

    /// <summary>Définition de la dissimulation (fumigène, côté héros).</summary>
    public static StatusEffectData DissimulationData => Get(Dissimulation);

    /// <summary>Définition de l épuisement (endurance à 0).</summary>
    public static StatusEffectData EpuiseData => Get(Epuise);
    public static StatusEffectData AccroupiData => Get(Accroupi);

    /// <summary>
    /// Définition d un statut par son identifiant : l asset de
    /// Resources/Status/&lt;id&gt; s il existe, sinon la version intégrée.
    /// Le résultat est mis en cache — un seul chargement par partie.
    /// </summary>
    public static StatusEffectData Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        if (_cache.TryGetValue(id, out var cached) && cached != null) return cached;

        // 1) Un asset de réglage a-t-il été posé ? (facultatif, voir l en-tête)
        var asset = Resources.Load<StatusEffectData>("Status/" + id);
        if (asset != null)
        {
            if (asset.id != id)
            {
                Debug.LogWarning(
                    $"[Status] L asset Resources/Status/{id} déclare id='{asset.id}' au lieu " +
                    $"de '{id}'. L identifiant de l asset est corrigé en mémoire pour que le " +
                    $"retrait du statut fonctionne, mais corrige-le dans l asset.");
                asset.id = id;
            }
            _cache[id] = asset;
            return asset;
        }

        // 2) Sinon, la version intégrée, fabriquée en code.
        var built = BuildBuiltIn(id);
        if (built == null)
        {
            Debug.LogWarning(
                $"[Status] Statut '{id}' inconnu : ni asset dans Resources/Status/, ni " +
                $"version intégrée dans StatusCatalog.BuildBuiltIn.");
            return null;
        }

        _cache[id] = built;
        return built;
    }

    /// <summary>
    /// Vide le cache. Utile si on recharge des assets à chaud en éditeur ; sans
    /// effet en jeu, les définitions ne changeant pas en cours de partie.
    /// </summary>
    public static void ClearCache() => _cache.Clear();

    // =========================================================================
    // Les versions intégrées
    // =========================================================================

    private static StatusEffectData BuildBuiltIn(string id)
    {
        switch (id)
        {
            // ─── ENTRAVE : le piège à loup ────────────────────────────────────
            //
            // durationTurns = 0, donc PERMANENT jusqu au retrait explicite. Ce
            // n est pas un oubli : le piège n a pas de durée. Il se résout par un
            // débattement — jet de 50 % côté ennemi, clic côté héros — et c est ce
            // débattement qui retire le statut, pas un compte à rebours.
            //
            // Lui inventer une durée de « 2 tours » aurait donné un chiffre qui
            // ressemble à une règle sans en être une : la vraie règle est dans
            // WolfTrapEffect.ResolveStruggle, et elle y reste.
            //
            // damagePerTurnHalfHearts = 0 pour la même raison : les dégâts du
            // piège tombent à l arrivée et au débattement raté, pas à chaque tour.
            case Entrave:
                return Make(
                    id: Entrave,
                    displayName: "Entravé",
                    durationTurns: 0,
                    blocksAction: true,
                    blocksPerception: false);

            // ─── CÉCITÉ : le fumigène, côté ennemi ────────────────────────────
            //
            // durationTurns = 0, donc permanent jusqu au retrait — et c est le
            // RETRAIT qui porte toute la règle : le statut est posé quand la
            // créature entre dans la fumée, retiré quand elle en sort ou quand la
            // fumée se dissipe. C est SmokeEffect qui tient ce fil.
            //
            // POURQUOI PAS 3 TOURS. La durée du nuage est de 3 tours, mais la
            // cécité n a jamais eu de durée propre : aujourd hui elle se lit sur
            // la position, donc un ennemi qui sort du nuage revoit immédiatement.
            // Mettre 3 ici aurait fait de la fumée un applicateur de malus —
            // entrer une fois suffirait, et l aveuglement suivrait l ennemi
            // dehors. Changement d équilibrage non voulu : la 3c ne change rien au
            // jeu, elle déplace seulement la vérité au bon endroit.
            //
            // Le jour où tu voudras un reliquat (« il sort en titubant »), c est ce
            // 0 qui devient un 1, et rien d autre.
            case Cecite:
                return Make(
                    id: Cecite,
                    displayName: "Aveuglé",
                    durationTurns: 0,
                    blocksAction: false,
                    blocksPerception: true);

            // ─── DISSIMULATION : le fumigène, côté héros ──────────────────────
            //
            // Le héros dans la fumée n est plus perçu par AUCUN ennemi, où qu il
            // se trouve sur la grille. C était SmokeEffect.IsHeroHidden().
            //
            // C est bien un statut du HÉROS et non des ennemis : la fumée ne rend
            // pas les ennemis aveugles à distance, elle cache le héros. Confondre
            // les deux était exactement ce qui faisait tenir cette mécanique dans
            // une interrogation de zone au lieu d un état de créature.
            //
            // Même raisonnement que la cécité pour la durée : 0, piloté par la
            // position. Une cape ou un sort de dissimulation pourra poser ce même
            // statut avec une vraie durée, sans toucher au fumigène.
            case Dissimulation:
                return Make(
                    id: Dissimulation,
                    displayName: "Dissimulé",
                    durationTurns: 0,
                    blocksAction: false,
                    blocksPerception: false,
                    hidesBearer: true);

            // ─── ÉPUISÉ : endurance à 0 (chantier stamina S3) ─────────────────
            //
            // durationTurns = 0, donc PERMANENT jusqu au retrait explicite — et c est
            // le RETRAIT qui porte la règle, exactement comme la cécité/dissimulation :
            // StaminaManager POSE ce statut quand l endurance tombe à 0 (à la fin d une
            // action, point sûr hors déplacement) et le RETIRE dès qu un point est
            // régénéré (tour ennemi, timer libre, repos, futur consommable). La fatigue
            // ne s en va donc QU APRÈS avoir regagné de l endurance — ce qui est la règle
            // voulue, et non un compte à rebours.
            //
            // blocksAction = true : pilote le verrou de la FSM (HeroPhase.Trapped) via
            // StatusHolder.RefreshActionLock — déplacement, attaque, esquive, parade et
            // objets déployables bloqués d un seul coup. Les consommables (pommes…)
            // devront être autorisés malgré ce verrou quand ce système existera.
            case Epuise:
                return Make(
                    id: Epuise,
                    displayName: "Épuisé",
                    durationTurns: 0,
                    blocksAction: true,
                    blocksPerception: false);

            // ─── ACCROUPI : mode furtif (chantier C8) ─────────────────────────
            // durationTurns = 0 → permanent jusqu au retrait (input CTRL, ou relevé
            // d office si repéré). blocksAction = false : ce n est PAS un verrou — le
            // déplacement et les déployables restent permis ; seule l attaque est
            // bloquée, hors statut (HeroIsCrouched consulté dans RequestAttack/FireRanged).
            case Accroupi:
                return Make(
                    id: Accroupi,
                    displayName: "Accroupi",
                    durationTurns: 0,
                    blocksAction: false,
                    blocksPerception: false);

            default:
                return null;
        }
    }

    private static StatusEffectData Make(
        string id,
        string displayName,
        int durationTurns,
        bool blocksAction,
        bool blocksPerception,
        bool hidesBearer = false,
        bool stackable = false,
        int damagePerTurnHalfHearts = 0)
    {
        var d = ScriptableObject.CreateInstance<StatusEffectData>();
        d.name = "StatusEffect_" + id;      // nom lisible dans le profiler
        d.id = id;
        d.displayName = displayName;
        d.durationTurns = durationTurns;
        d.stackable = stackable;
        d.blocksAction = blocksAction;
        d.blocksPerception = blocksPerception;
        d.hidesBearer = hidesBearer;
        d.damagePerTurnHalfHearts = damagePerTurnHalfHearts;
        return d;
    }
}
