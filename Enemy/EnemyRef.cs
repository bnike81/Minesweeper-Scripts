/// <summary>
/// EnemyRef — DESIGNE un ennemi, par identifiant texte ou par valeur d enum.
///
/// ─── POURQUOI CE TYPE EXISTE ───
///
/// Jusqu ici, « quel ennemi ? » se repondait toujours par un CellContent. Ca ne peut
/// plus durer : les valeurs CellContent.Enemy_* occupent 10 a 19 et 20 est deja
/// Treasure_Chest, donc **la plage est pleine** et un onzieme ennemi n aurait aucune
/// valeur disponible (cf. l en-tete de CellContent dans GameEnums).
///
/// La cle d avenir est l identifiant texte porte par EnemyData (« enemy.loup »).
/// Mais les onze ennemis existants, les assets ArenaConfig et les tables de spawn
/// parlent encore en valeurs d enum, et on ne va pas tout convertir d un coup.
///
/// EnemyRef porte donc LES DEUX, et une seule regle de resolution :
///
///     l identifiant d abord, la valeur d enum ensuite.
///
/// ─── POURQUOI CA NE CASSE RIEN ───
///
/// La conversion implicite depuis CellContent fait qu un appel existant du genre
/// EnemyStats.MaxHPHearts(_enemyType) continue de compiler et de se comporter
/// exactement comme avant : l identifiant est alors vide, donc seule la valeur
/// d enum compte. C est ce qui permet a la sous-etape 4d de ne rien changer en jeu
/// tout en ouvrant la voie aux ennemis sans valeur d enum.
///
/// ─── POURQUOI PAS UNE REFERENCE A EnemyData DIRECTEMENT ───
///
/// Parce qu une reference d objet ne se sauvegarde pas. Le chantier ⑥ devra ecrire
/// l etat du monde dans un fichier JSON : un identifiant texte s y ecrit et se relit
/// tel quel, une reference de ScriptableObject non. Le meme raisonnement a conduit
/// aux identifiants texte des chantiers ④ et ⑤.
/// </summary>
public readonly struct EnemyRef
{
    /// <summary>Valeur d enum historique. Toujours renseignee.</summary>
    public readonly CellContent Type;

    /// <summary>Identifiant texte, ou null/vide si cet ennemi n en a pas encore.</summary>
    public readonly string Id;

    public EnemyRef(CellContent type, string id = null)
    {
        Type = type;
        Id = id;
    }

    /// <summary>Cet ennemi est-il designe par un identifiant texte ?</summary>
    public bool HasId => !string.IsNullOrWhiteSpace(Id);

    /// <summary>
    /// Un CellContent seul designe un ennemi sans identifiant. Implicite exprès :
    /// tous les appels ecrits avant la 4d continuent de fonctionner a l identique.
    /// </summary>
    public static implicit operator EnemyRef(CellContent c) => new EnemyRef(c, null);

    /// <summary>Pour les messages de console et les cles de cache.</summary>
    public override string ToString() => HasId ? Id : Type.ToString();
}
