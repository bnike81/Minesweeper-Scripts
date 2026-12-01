using UnityEngine;

/// <summary>
/// StatusEffectData — définition d un statut, en DONNÉES.
///
/// Un statut est ce qu une créature SUBIT pendant un certain nombre de tours :
/// entravée par un piège, aveuglée par un fumigène, empoisonnée, gelée…
///
/// ─── POURQUOI CE SYSTÈME (chantier ③) ───
///
/// Avant, chaque effet gérait son état à sa façon, et aucun ne ressemblait aux
/// autres :
///
///   - piège côté HÉROS   : une PHASE de machine à états (HeroPhase.Trapped) posée
///                          via HeroState.SetLockedPhase. Ni durée, ni cumul.
///   - piège côté ENNEMI  : deux champs sur EnemyInstance (_activeTrap,
///                          TrapStruggleCount), lus à un seul endroit. Mécanisme
///                          entièrement séparé du précédent, pour le MÊME effet.
///   - fumigène           : une propriété de la CASE, pas de la créature —
///                          SmokeEffect.IsBlinded(x,y) et IsHeroHidden(),
///                          interrogées depuis six endroits (cinq dans TurnManager,
///                          un dans EnemyBehaviour). Personne n « était » aveuglé :
///                          on l était tant qu on se tenait dans la fumée. Et ces
///                          deux fonctions mélangeaient DEUX mécaniques opposées —
///                          l ennemi qui ne voit plus, et le héros qu on ne voit
///                          plus.
///
/// Chaque nouvel effet — et les sorts en demanderont dès le premier — ajoutait
/// donc son propre mécanisme. Ce système en donne un seul : les trois mécaniques
/// du jeu (entrave, cécité, dissimulation) sont désormais des statuts.
///
/// ─── CE QUI N EST PAS ICI, VOLONTAIREMENT ───
///
/// La machine à états n est PAS dupliquée. La FSM dit ce que la créature FAIT à
/// l instant (Moving, Attacking, Trapped) ; le statut dit ce qu elle SUBIT et pour
/// combien de tours. Le statut PILOTE le verrou de la FSM, il ne le remplace pas —
/// sinon on aurait deux sources de vérité sur « le héros peut-il agir ».
///
/// Les effets sont décrits par des DRAPEAUX, pas par du script. Ça couvre
/// l entrave et la cécité, donc tout ce que le jeu a aujourd hui. Quand un sort
/// demandera un comportement propre, on ajoutera un crochet à ce moment-là, en
/// connaissant le cas réel plutôt qu en l imaginant.
///
/// SETUP : Assets → Create → MinesweeperRPG → Status Effect, un asset par statut.
/// </summary>
[CreateAssetMenu(fileName = "StatusEffect", menuName = "MinesweeperRPG/Status Effect")]
public class StatusEffectData : ScriptableObject
{
    [Header("=== Identité ===")]
    [Tooltip("Identifiant TEXTE stable, en minuscules : \"entrave\", \"cecite\", " +
             "\"poison\". C est lui qui sert de clé partout — jamais un index ni " +
             "le nom de l asset. Même principe que les chantiers ④ et ⑤ : un enum " +
             "se décale dès qu on supprime une valeur, un texte non.")]
    public string id = "statut";

    [Tooltip("Nom affiché au joueur.")]
    public string displayName = "Statut";

    [Tooltip("Icône pour l interface (facultatif en 3a : rien ne l affiche encore).")]
    public Sprite icon;

    [Header("=== Durée ===")]
    [Tooltip("Durée en TOURS. Un tour = une action du héros (déplacement, attaque, " +
             "révélation) — en combat comme en mode libre. Sélectionner une arme ou " +
             "poser un objet déposable ne consomme pas de tour, donc ne décompte pas. " +
             "0 = permanent jusqu à retrait explicite.")]
    [Min(0)] public int durationTurns = 3;

    [Tooltip("Si FAUX : réappliquer le statut remet sa durée à neuf (remarcher dans " +
             "la fumée relance le compteur). Si VRAI : les applications s empilent et " +
             "le nombre de piles est conservé, pour un effet qui s aggrave.")]
    public bool stackable = false;

    [Header("=== Effets ===")]
    [Tooltip("La créature ne peut pas agir pendant ce statut. C est l entrave du " +
             "piège à loup. Côté héros, c est ce qui pilotera SetLockedPhase.")]
    public bool blocksAction = false;

    [Tooltip("La créature ne perçoit plus le héros pendant ce statut. C est la " +
             "cécité du fumigène, côté ennemi.")]
    public bool blocksPerception = false;

    [Tooltip("La créature n est plus PERÇUE par les autres pendant ce statut. C est " +
             "la dissimulation du héros dans le fumigène.\n\n" +
             "C est l inverse exact de blocksPerception : l un empêche de VOIR, " +
             "l autre empêche d ÊTRE VU. Les deux existent parce que le fumigène fait " +
             "les deux à la fois, selon qui se tient dedans — un ennemi dans la fumée " +
             "est aveugle, le héros dans la fumée est invisible pour TOUS les ennemis, " +
             "où qu ils se trouvent sur la grille.")]
    public bool hidesBearer = false;

    [Tooltip("Dégâts infligés au porteur à chaque tour, en DEMI-cœurs (1 = 0,5 PV). " +
             "0 = aucun. Pour un poison ou une brûlure.")]
    [Min(0)] public int damagePerTurnHalfHearts = 0;

    /// <summary>Garde-fou : un identifiant vide rendrait le statut impossible à retirer.</summary>
    public bool IsValid => !string.IsNullOrWhiteSpace(id);
}
