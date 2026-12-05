using Newtonsoft.Json.Linq;

/// <summary>
/// ISaveable — ce qu un systeme doit savoir faire pour etre sauvegarde.
///
/// ─── POURQUOI UNE INTERFACE ET PAS UN GROS OBJET DE SAUVEGARDE ───
///
/// L etat de ce jeu est disperse dans 55 singletons. Un unique objet de sauvegarde
/// qui irait les lire tous devrait connaitre les champs prives de chacun, et il
/// faudrait le modifier a chaque fois qu un systeme change. Chaque systeme decrit
/// donc lui-meme ce qu il a a dire, et SaveSystem n assemble que des morceaux.
///
/// ─── L IDENTIFIANT EST UN TEXTE ───
///
/// SaveId est la cle dans le fichier. Comme pour les ennemis du chantier ④ et les
/// objets du ⑤, c est un TEXTE stable, jamais un index ni un nom de type : un nom
/// de classe se renomme au premier refactoring et toutes les sauvegardes
/// deviennent illisibles.
///
/// ─── CE QUE RestoreOrder RESOUT ───
///
/// Certains systemes ne peuvent se restaurer qu apres d autres : les objets au sol
/// ont besoin de la grille, les ennemis ont besoin des cases. L ordre d appel des
/// OnEnable d Unity n est pas garanti, donc on ne peut pas s y fier. Chaque systeme
/// declare son rang, et SaveSystem restaure du plus petit au plus grand.
/// </summary>
public interface ISaveable
{
    /// <summary>
    /// Cle de ce systeme dans le fichier de sauvegarde. TEXTE stable, en minuscules,
    /// par exemple « player.stats » ou « world.grid ». Ne jamais le changer sans
    /// prevoir une migration : les anciennes sauvegardes perdraient ce morceau.
    /// </summary>
    string SaveId { get; }

    /// <summary>
    /// Rang de restauration, du plus petit au plus grand. Les systemes sans
    /// dependance renvoient 0.
    ///
    /// Reperes prevus : 0 le joueur et les reglages, 10 le monde (grille, brouillard,
    /// zones), 20 les entites qui vivent dessus (inventaire, objets au sol, ennemis),
    /// 30 les quetes, qui peuvent avoir besoin de tout le reste.
    /// </summary>
    int RestoreOrder { get; }

    /// <summary>
    /// L etat a ecrire, sous forme d un objet simple — champs publics, types de base,
    /// listes. Pas de MonoBehaviour, pas de ScriptableObject, pas de Sprite : une
    /// reference d objet ne se serialise pas. Pour designer un contenu, utiliser son
    /// IDENTIFIANT TEXTE, comme EnemyRef le fait pour les ennemis.
    ///
    /// Renvoyer null pour « rien a sauvegarder cette fois ».
    /// </summary>
    object CaptureState();

    /// <summary>
    /// Relire l etat ecrit par CaptureState. Appele APRES que le systeme existe, et
    /// dans l ordre de RestoreOrder.
    ///
    /// L etat peut etre VIDE : sauvegarde plus ancienne que ce systeme, fichier
    /// corrompu, morceau absent. Un Restore doit donc toujours pouvoir ne rien faire
    /// sans casser. Verifier state.IsEmpty.
    /// </summary>
    void RestoreState(SaveState state);
}

/// <summary>
/// SaveState — le morceau de fichier d un systeme, avant conversion.
///
/// Une enveloppe fine autour de JObject, pour que **Newtonsoft ne soit connu que de
/// SaveSystem et de ce fichier**. Sans elle, les 15 systemes a sauvegarder auraient
/// chacun un « using Newtonsoft », et changer de bibliotheque JSON demanderait de
/// les rouvrir tous.
/// </summary>
public readonly struct SaveState
{
    private readonly JObject _json;

    internal SaveState(JObject json) { _json = json; }

    /// <summary>Aucun etat pour ce systeme dans le fichier. Toujours le tester d abord.</summary>
    public bool IsEmpty => _json == null;

    /// <summary>
    /// Convertit l etat dans le type attendu. Ne renvoie JAMAIS null : si le morceau
    /// est absent ou illisible, on obtient un T neuf, c est-a-dire les valeurs par
    /// defaut. L appelant n a donc pas a se proteger deux fois.
    /// </summary>
    public T As<T>() where T : class, new()
    {
        if (_json == null) return new T();
        try { return _json.ToObject<T>() ?? new T(); }
        catch (System.Exception e)
        {
            UnityEngine.Debug.LogWarning(
                $"[Save] Morceau illisible pour {typeof(T).Name} : {e.Message}. " +
                $"Valeurs par defaut utilisees.");
            return new T();
        }
    }
}
