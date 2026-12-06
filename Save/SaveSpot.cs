using UnityEngine;

/// <summary>
/// SaveSpot — un objet du monde ou le heros peut se reposer, et donc enregistrer.
///
/// ─── POURQUOI UN COMPOSANT, ET PAS UN APPEL DIRECT A SaveSystem ───
///
/// La sauvegarde cesse d etre une touche pour devenir un GESTE DE JEU : on s arrete
/// quelque part, on se repose, la partie est enregistree. Ce quelque part sera un feu
/// de camp, puis un sac de couchage, puis un lit. Tous font la meme chose, et aucun
/// n a besoin de savoir comment.
///
/// Ce composant porte donc cette chose-la, une fois, et chaque objet qui l accueille
/// devient un point de repos sans une ligne de plus. CampfireUI en est le premier
/// hote ; les suivants ne demanderont qu un bouton.
///
/// ─── POURQUOI IL NE FAIT PRESQUE RIEN ───
///
/// Il n a pas a enregistrer la position : le heros est deja la ou il est, et
/// hero.position s en charge. Il n a pas a soigner ni a remettre le monde en ordre —
/// c est une decision de jeu, et elle est prise : le repos ne change rien d autre
/// que le droit d enregistrer. La vie reste la vie, les ennemis blesses restent
/// blesses, les morts restent morts, le brouillard reste decouvert.
///
/// Si ce choix changeait un jour, Rest() est l endroit, et le seul.
///
/// ─── POURQUOI IL NE CONNAIT PAS LES RAISONS DE REFUS ───
///
/// Il demande a SaveGuard, par SaveSystem.CanSaveNow. Un point de repos ne doit pas
/// avoir sa propre idee de ce qu est un etat propre : il y en a une seule, et elle
/// vaut aussi pour la touche de developpement. En revanche l hote peut avoir SES
/// objections — une cuisson en cours, par exemple — et c est a lui de les poser,
/// parce que lui seul les connait.
/// </summary>
public class SaveSpot : MonoBehaviour
{
    [Header("Identite")]
    [Tooltip("Nom montre au joueur : « feu de camp », « sac de couchage », « lit »...")]
    [SerializeField] private string _spotName = "point de repos";

    [Tooltip("Emplacement de sauvegarde. Un seul pour l instant : chaque repos " +
             "remplace le precedent, comme un point de passage.")]
    [SerializeField] private int _slot = 0;

    public string SpotName =>
        string.IsNullOrWhiteSpace(_spotName) ? "point de repos" : _spotName;

    public int Slot => _slot;

    /// <summary>
    /// Le point de repos de cet objet, cree s il n y en a pas.
    ///
    /// Meme idiome que StatusHolder.For : zero pose en scene. Rendre un objet
    /// reposable ne doit pas demander de se souvenir d ajouter un composant — c est
    /// le genre d oubli qui se decouvre en jeu, trois semaines plus tard.
    /// </summary>
    /// <param name="nameIfCreated">
    /// Nom a donner au point de repos s il faut le creer. Ignore s il existe deja :
    /// un nom pose a la main dans l inspecteur ne doit pas se faire ecraser par du
    /// code appele a chaque ouverture de panneau.
    /// </param>
    public static SaveSpot For(GameObject go, string nameIfCreated = null)
    {
        if (go == null) return null;

        var s = go.GetComponent<SaveSpot>();
        if (s != null) return s;

        s = go.AddComponent<SaveSpot>();
        if (!string.IsNullOrWhiteSpace(nameIfCreated)) s._spotName = nameIfCreated;
        return s;
    }

    /// <summary>
    /// Le repos est-il possible maintenant ? Sert a griser le bouton AVANT que le
    /// joueur clique : un bouton qui refuse apres coup est plus desagreable qu un
    /// bouton eteint qui dit pourquoi.
    /// </summary>
    public bool CanRest(out string raison) => SaveSystem.CanSaveNow(out raison);

    /// <summary>
    /// Se reposer ici. <paramref name="message"/> est toujours renseigne, et
    /// montrable au joueur tel quel — qu on ait reussi ou non.
    /// </summary>
    public bool Rest(out string message)
    {
        if (!SaveSystem.CanSaveNow(out string refus))
        {
            message = refus;
            return false;
        }

        if (!SaveSystem.Save(_slot))
        {
            // Save a deja dit pourquoi en console. Ici on reste court : le joueur n a
            // pas a lire une erreur d ecriture de fichier dans un panneau de jeu.
            message = "L enregistrement a echoue.";
            return false;
        }

        message = $"Partie enregistree — {SpotName}.";
        return true;
    }
}
