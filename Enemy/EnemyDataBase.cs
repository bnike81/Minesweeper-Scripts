using UnityEngine;

/// <summary>
/// EnemyDatabase - ScriptableObject central pour tous les ennemis.
/// 
/// SETUP :
///   1. Project -> Create -> MinesweeperRPG -> Enemy Database
///   2. Configurer les entrees (une par type d ennemi)
///   3. Assigner l asset sur le GO GameManager dans le champ Enemy Database
/// 
/// AJOUTER UN ENNEMI :
///   - Creer son prefab (SpriteRenderer + EnemyInstance configure)
///   - Ajouter une entree ici avec le prefab ET un identifiant texte (« enemy.xxx »)
///   - Zero code supplementaire
///
/// ─── CHANTIER ④ 4a : L IDENTIFIANT TEXTE ───
///
/// Chaque EnemyData porte maintenant un champ « id ». C est la cle d avenir, parce
/// que la plage d enum CellContent.Enemy_* (10 a 19) est PLEINE — 20 est deja
/// Treasure_Chest. Un 11e ennemi ne peut donc plus avoir de valeur propre sans
/// renumeroter les tresors et casser tout ce qui est deja serialise.
///
/// Get(CellContent) reste pour les onze ennemis existants ; Get(string) est la voie
/// pour les suivants.
///
/// Au chargement, la base se VALIDE et ecrit en console ce qu elle couvre vraiment :
/// ennemis sans entree, identifiants manquants ou dupliques. C est le livrable
/// visible de cette sous-etape, et le prerequis de la 4b, qui supprimera les tables
/// de repli d EnemyInstance — ces replis masquent aujourd hui une base incomplete.
/// </summary>
[CreateAssetMenu(fileName = "EnemyDatabase",
    menuName = "MinesweeperRPG/Enemy Database")]
public class EnemyDatabase : ScriptableObject
{
    public static EnemyDatabase Instance { get; private set; }

    [SerializeField] private EnemyData[] _enemies;

    [Header("Barre de vie en CŒURS (global, tous les ennemis)")]
    [Tooltip("Mêmes sprites que la HP bar du héros. Si Full+Empty sont assignés, les ennemis " +
             "affichent des cœurs (plein/demi/vide) au lieu de la barre verte. Sinon : barre legacy.")]
    public Sprite heartFull;
    public Sprite heartHalf;
    public Sprite heartEmpty;
    [Tooltip("Taille d un cœur ennemi, en fraction de case (petit). Défaut 0.16.")]
    [Range(0.05f, 0.5f)] public float enemyHeartSize = 0.16f;

    [Tooltip("Hauteur de la barre de vie (cœurs / barre legacy) au-dessus de l ennemi, en " +
             "fraction de case. Monter la valeur = barre plus haute. Défaut 0.52.")]
    [Range(0f, 1.5f)] public float enemyHeartHeight = 0.52f;

    [Tooltip("Hauteur du texte de nom (« énoncé ») au-dessus de l ennemi, en unités locales. " +
             "Monter la valeur = texte plus haut. Défaut 0.6.")]
    [Range(0f, 2f)] public float enemyLabelHeight = 0.6f;

    [Tooltip("Durée (s) pendant laquelle la barre de cœurs reste visible après un dégât " +
             "si on ne survole pas l ennemi. Défaut 1.2.")]
    [Range(0f, 5f)] public float enemyHeartDamageFlash = 1.2f;

    [Tooltip("Couleur du « ! » de SURPRISE (ennemi touché à distance sans nous avoir repérés, " +
             "tour d enquête). Défaut = rouge de l alerte ; à ajuster après test si besoin.")]
    public Color investigationStartledColor = new Color(1f, 0.2f, 0.2f);

    // Appele automatiquement quand l asset est charge
    private void OnEnable()
    {
        Instance = this;
        BuildIdIndex();
        Validate();
    }

    public EnemyData Get(CellContent type)
    {
        if (_enemies == null) return null;
        foreach (var e in _enemies)
            if (e != null && e.enemyType == type) return e;
        return null;
    }

    // =========================================================================
    // Acces par IDENTIFIANT TEXTE (chantier ④ 4a)
    // =========================================================================

    private System.Collections.Generic.Dictionary<string, EnemyData> _byId;

    private void BuildIdIndex()
    {
        _byId = new System.Collections.Generic.Dictionary<string, EnemyData>();
        if (_enemies == null) return;
        foreach (var e in _enemies)
        {
            if (e == null || string.IsNullOrWhiteSpace(e.id)) continue;
            if (!_byId.ContainsKey(e.id)) _byId[e.id] = e;
        }
    }

    /// <summary>
    /// Ennemi par son identifiant texte (« enemy.loup »), ou null.
    ///
    /// C'est la voie d'avenir : un ennemi ajoute apres le chantier ④ n'aura pas de
    /// valeur d'enum propre — la plage 10..19 est pleine — et ne sera donc joignable
    /// que par ici. Get(CellContent) reste pour les onze ennemis existants et pour
    /// les stages deja enregistres.
    /// </summary>
    public EnemyData Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (_byId == null) BuildIdIndex();
        return _byId.TryGetValue(id, out var e) ? e : null;
    }

    // Exposer tous les ennemis pour préchargement dans AssetPreloader
    public EnemyData[] All => _enemies;

    // =========================================================================
    // Validation — dit en console ce que la base couvre vraiment
    // =========================================================================
    //
    // POURQUOI MAINTENANT. La 4b va supprimer les quatre tables de repli
    // d'EnemyInstance (PV, degats, XP, nom) et les branches ennemis de
    // Cell.XPValue / Cell.DamageOnReveal. Ces replis masquent aujourd hui une base
    // incomplete : un ennemi absent recoit silencieusement des valeurs par defaut
    // au lieu de signaler le probleme. Et ils ne s'accordent meme pas entre eux —
    // la table des PV ignore Araignee/Chauve-souris/Gobelins, celle des degats
    // ignore Loup/Mercenaire/Bandits.
    //
    // Avant de retirer ces filets, il faut SAVOIR ce qui manque. Cette validation
    // est donc le livrable visible de la 4a : elle te le dit, une fois, au
    // chargement de l'asset.
    //
    // Elle reste en place ensuite : elle protege chaque ajout d'ennemi.

    private void Validate()
    {
        if (_enemies == null || _enemies.Length == 0)
        {
            Debug.LogWarning("[EnemyDatabase] Aucune entree. Tous les ennemis " +
                             "tomberont sur les valeurs de repli.");
            return;
        }

        var seenIds = new System.Collections.Generic.HashSet<string>();
        var seenTypes = new System.Collections.Generic.HashSet<CellContent>();
        int sansId = 0;

        foreach (var e in _enemies)
        {
            if (e == null) continue;

            if (string.IsNullOrWhiteSpace(e.id))
            {
                sansId++;
                Debug.LogWarning($"[EnemyDatabase] '{e.displayName}' ({e.enemyType}) n'a pas " +
                                 $"d'identifiant. Renseigne le champ « Id » (ex. « enemy.loup ») : " +
                                 $"c'est lui qui servira de cle une fois la plage d'enum pleine.");
            }
            else if (!seenIds.Add(e.id))
            {
                Debug.LogError($"[EnemyDatabase] Identifiant DUPLIQUE : « {e.id} ». " +
                               $"Seule la premiere entree sera jointe par Get(string).");
            }

            // CellContent.Enemy est PARTAGE par tous les ennemis definis par
            // identifiant texte (chantier ④ 4e) : un doublon y est normal, et ce
            // serait une erreur de le signaler. En revanche une entree en
            // CellContent.Enemy SANS identifiant est inutilisable — rien ne pourrait
            // la distinguer des autres.
            if (e.enemyType == CellContent.Enemy)
            {
                if (string.IsNullOrWhiteSpace(e.id))
                    Debug.LogError($"[EnemyDatabase] '{e.displayName}' est en " +
                                   $"CellContent.Enemy sans identifiant : INUTILISABLE. " +
                                   $"CellContent.Enemy ne dit que « un ennemi », c'est " +
                                   $"l'identifiant qui dit lequel.");
            }
            else if (!seenTypes.Add(e.enemyType))
            {
                Debug.LogError($"[EnemyDatabase] Valeur d'enum DUPLIQUEE : {e.enemyType}. " +
                               $"Get(CellContent) renverra la premiere entree.");
            }
        }

        // Quels ennemis du jeu n'ont AUCUNE entree ?
        //
        // CellContent.Enemy est exclu : ce n'est pas un ennemi, c'est « un ennemi
        // designe par identifiant ». Ne pas avoir d'entree pour cette valeur est
        // l'etat normal tant qu'on n'a pas cree d'ennemi par identifiant.
        var manquants = new System.Collections.Generic.List<string>();
        foreach (CellContent c in System.Enum.GetValues(typeof(CellContent)))
        {
            if (!CellContentRules.IsEnemy(c)) continue;
            if (c == CellContent.Enemy) continue;
            if (!seenTypes.Contains(c)) manquants.Add(c.ToString());
        }

        if (manquants.Count > 0)
            Debug.LogWarning($"[EnemyDatabase] {manquants.Count} ennemi(s) sans entree : " +
                             $"{string.Join(", ", manquants)}. Ils utilisent les valeurs de repli " +
                             $"d'EnemyInstance, qui sont partielles et incoherentes entre elles. " +
                             $"A completer avant la sous-etape 4b, qui retire ces replis.");

        if (manquants.Count == 0 && sansId == 0)
            Debug.Log($"[EnemyDatabase] {seenTypes.Count} ennemis, tous avec entree et " +
                      $"identifiant. La 4b peut retirer les replis sans risque.");
    }
}

// ─── Type de comportement general ────────────────────────────────────────────

public enum EnemyBehaviorType
{
    Melee,      // loup, ours, bandit epee — corps a corps
    Ranged,     // archer, goblin lance — attaque a distance
    FlyingMelee, // chauve-souris, harpie — vol rapide, pique/mord au contact (flying ranged viendra)
    Magic,      // futur : mage, sorcier
    Passive     // futur : animal neutre qui fuit
}

// ─── Donnees par ennemi ───────────────────────────────────────────────────────

[System.Serializable]
public class EnemyData
{
    [Header("Identite")]
    [Tooltip("IDENTIFIANT TEXTE stable, en minuscules : « enemy.loup », « enemy.ours ». " +
             "C est la cle d avenir.\n\n" +
             "POURQUOI PAS L ENUM. Les valeurs CellContent.Enemy_* occupent 10 a 19, et 20 est " +
             "deja Treasure_Chest : la plage est PLEINE. Un 11e ennemi obligerait a renumeroter " +
             "les tresors, donc a casser toutes les valeurs deja serialisees dans les assets et " +
             "les stages. Un identifiant texte ne se decale jamais, survit a un reordonnancement, " +
             "et pourra etre sauvegarde tel quel au chantier ⑥.\n\n" +
             "Laisse vide, l ennemi reste joignable par son enum mais pas par Get(string), et la " +
             "console le signale au chargement.")]
    public string id = "";

    [Tooltip("Valeur d enum historique. Conservee pour les onze ennemis existants et pour les " +
             "stages deja enregistres. Les ennemis AJOUTES ensuite n en ont pas besoin : ils " +
             "s identifient par le champ Id ci-dessus.")]
    public CellContent enemyType;

    public string displayName = "Ennemi";

    [Tooltip("Cet ennemi est-il un BOSS ? Occupe plusieurs cases et publie OnBossRevealed.\n\n" +
             "POSE DES MAINTENANT, PAS ENCORE LU. Aujourd hui « est-ce un boss » se demande a la " +
             "valeur d enum, et Enemy_Boss est UNE SEULE valeur pour TOUS les boss : elle ne peut " +
             "donc pas les distinguer. Des que deux boss auront des comportements propres — " +
             "deposables, effets, statuts — c est ce drapeau plus l identifiant texte qui les " +
             "separeront (« enemy.ours_ancien », « enemy.roi_gobelin »), sans nouvelle valeur " +
             "d enum. Branche en sous-etape 4c.")]
    public bool isBoss = false;

    [Header("Prefab")]
    [Tooltip("GO avec SpriteRenderer + EnemyInstance + Collider")]
    public GameObject prefab;

    [Header("Stats de base")]
    public int maxHP = 3;

    [Tooltip("Degats en COEURS entiers.\n\n" +
             "ATTENTION — CE CHAMP EST LU PAR LE TIR. La melee utilise " +
             "attackDamageHearts quand il est non nul, mais le TIR " +
             "(ProjectileLauncher) lit toujours celui-ci et ignore l autre, parce " +
             "qu il publie des COEURS. Un ennemi a distance regle avec " +
             "attackDamageHearts = 1,5 et attackDmg laisse a 1 frappe donc pour " +
             "1,5 coeur en melee mais pour 1 COEUR au javelot.\n\n" +
             "Pour un ennemi a distance, c est CE champ qui compte. " +
             "Unifier les deux changerait les degats a distance : decision de jeu, " +
             "volontairement pas prise par le chantier ④.")]
    public int attackDmg = 1;

    [Tooltip("Degats de MELEE en COEURS, demi-coeurs autorises. 0 = utiliser attackDmg. " +
             "Ex : 0.5 = demi-coeur (chauve-souris rapide), 1 = un coeur, 1.5 = un coeur et demi. " +
             "Converti en demi-coeurs : round(valeur x 2). Non lu par le tir, voir ci-dessus.")]
    public float attackDamageHearts = 0f;

    [Tooltip("XP gagnee en TUANT cet ennemi.")]
    public int xpReward = 10;

    [Header("Decouverte (chantier ④ 4b)")]
    [Tooltip("COCHER pour que les deux champs ci-dessous remplacent les valeurs par defaut " +
             "d EnemyDefaults.\n\n" +
             "POURQUOI UN INTERRUPTEUR ET PAS UNE VALEUR SENTINELLE. Les assets EnemyDatabase " +
             "existants ont ete enregistres AVANT que ces champs n existent : leur fichier ne " +
             "les contient pas. Un booleen absent se relit toujours a « faux », donc a « ne pas " +
             "remplacer » — quelle que soit la facon dont Unity traite les champs ajoutes. Avec " +
             "une sentinelle du genre -1, un champ relu a 0 aurait voulu dire « zero XP » et " +
             "chaque ennemi aurait perdu son XP de decouverte en silence.\n\n" +
             "Decoche, cet ennemi garde exactement les valeurs qu il a aujourd hui.")]
    public bool overrideDiscovery = false;

    [Tooltip("XP gagnee en REVELANT la case de cet ennemi. Lu seulement si l interrupteur " +
             "ci-dessus est coche.\n\n" +
             "Distincte de xpReward, et c est voulu : dans ce jeu l experience se recupere par " +
             "la DECOUVERTE, donc reveler et vaincre ne valent pas la meme chose.\n\n" +
             "Etait code en dur dans Cell.XPValue, sans aucun moyen de le regler — et les quatre " +
             "ennemis de grotte (Araignee, Chauve-souris, Gobelins) n y figuraient meme pas, donc " +
             "ils donnent 0 XP de decouverte.")]
    public int xpOnReveal = 0;

    [Tooltip("Degats subis par le heros a la REVELATION de cette case, en COEURS. Lu seulement " +
             "si l interrupteur ci-dessus est coche.\n\n" +
             "Etait code en dur dans Cell.DamageOnReveal. Les quatre ennemis de grotte n y " +
             "figuraient pas non plus : ils infligent 0 degat a la revelation alors qu ils " +
             "frappent le plus fort du jeu (4, 3, 6 et 8 coeurs), la ou un loup a 1 coeur en " +
             "infligeait 1.")]
    public int damageOnReveal = 0;

    [Header("Butin (chantier ④ 4f)")]
    [Tooltip("COCHER pour que la liste ci-dessous remplace la table de butin par defaut " +
             "d EnemyDefaults.\n\n" +
             "Meme raison que l interrupteur de decouverte : un asset enregistre avant " +
             "l existence de ce champ se relit forcement a « faux », donc a « ne pas " +
             "remplacer ». Et cocher avec une liste VIDE est une facon explicite de dire " +
             "« cet ennemi ne lache rien », que l on ne pourrait pas distinguer d un champ " +
             "oublie si l interrupteur n existait pas.")]
    public bool overrideDrops = false;

    [Tooltip("Ce que lache cet ennemi en mourant. Lu seulement si l interrupteur ci-dessus " +
             "est coche.\n\n" +
             "ATTENTION : le butin d ennemi n est PAS BRANCHE aujourd hui. " +
             "LootSystem.RollEnemyDrop n a aucun appelant — les ennemis ne lachent rien en " +
             "jeu. Ces donnees sont pretes pour le jour ou on le branchera ; les remplir ne " +
             "change rien tant que ce n est pas fait.")]
    public EnemyDropEntry[] drops;

    [Header("Taille")]
    [Tooltip("Nombre de cases occupees : 1 (normal), 2 (large), 4 (boss)")]
    [Range(1, 4)] public int cellSize = 1;

    [Header("Comportement")]
    public EnemyBehaviorType behavior = EnemyBehaviorType.Melee;

    [Tooltip("Portee d attaque : 1 = corps a corps, 2+ = distance. " +
             "Pour un ranged, portee max de tir en LOSANGE (Manhattan).")]
    [Range(1, 8)] public int attackRange = 1;

    [Tooltip("RANGED uniquement — distance minimale souhaitee (losange). Si le heros " +
             "est plus proche que ca, l ennemi RECULE pour eviter le corps a corps. " +
             "Ex : 2 = garde au moins 2 cases entre lui et le heros.")]
    [Range(1, 6)] public int preferredMinDistance = 2;

    [Tooltip("RANGED uniquement — type de projectile tire. Archer = Arrow, " +
             "goblin lance = Javelin. Lu par ProjectileDatabase.")]
    public ProjectileType projectileType = ProjectileType.Arrow;

    [Tooltip("RANGED — a UNE case sous la distance mini (bord interne), probabilite de " +
             "RECULER plutot que tirer. 0.5 = 50%/50%. 0 = tire toujours, 1 = recule toujours.")]
    [Range(0f, 1f)] public float nearMinRetreatChance = 0.5f;

    [Tooltip("RANGED — a la portee MAX de tir (bord externe), probabilite d AVANCER " +
             "plutot que tirer. 0.3 = 30% avance / 70% tir. 0 = tire toujours.")]
    [Range(0f, 1f)] public float maxRangeAdvanceChance = 0.3f;

    [Tooltip("RANGED — INITIATIVE a la revelation (eclaireur) : nombre MINI de cases " +
             "adjacentes (sur 8) devant etre revelees pour qu il nous repere et tire. " +
             "Logique de clairiere : en foret dense (peu de cases ouvertes) il ne voit pas. " +
             "3 = il faut une petite clairiere. 2 = plus sensible. Bords/coins : moins de " +
             "voisins donc moins de chances (voulu).")]
    [Range(1, 8)] public int revealedNeighborsRequired = 3;

    [Header("Flying (comportement volant)")]
    [Tooltip("FLYING — nombre de deplacements d UNE case par tour (le vol est plus rapide " +
             "que la marche). 2 = 2 pas + 1 attaque. Sert aussi de portee de replacement.")]
    [Range(1, 4)] public int flyMoveSteps = 2;

    [Tooltip("FLYING — a distance 2 : probabilite d AVANCER au contact, attaquer puis reculer " +
             "d une case. Sinon ORBITE. 0.6 = 60% avance+attaque / 40% orbite.")]
    [Range(0f, 1f)] public float flyAdvanceAttackChance = 0.6f;

    [Tooltip("FLYING — a distance 3 : probabilite d ORBITER (se replacer sans attaquer). Sinon " +
             "PLONGE au contact et attaque. 0.7 = 70% orbite / 30% plongee+attaque.")]
    [Range(0f, 1f)] public float flyOrbitChance = 0.7f;

    [Tooltip("FLYING — en orbite, probabilite de viser la distance EXTERNE (flyOrbitFarDist) " +
             "plutot que l interne. 0.7 = 70% loin (d3) / 30% pres (d2).")]
    [Range(0f, 1f)] public float flyOrbitFarChance = 0.7f;

    [Tooltip("FLYING — distance d orbite EXTERNE, en cases (Chebyshev). Defaut 3.")]
    [Range(1, 6)] public int flyOrbitFarDist = 3;

    [Tooltip("FLYING — distance d orbite INTERNE, en cases (Chebyshev). Defaut 2.")]
    [Range(1, 6)] public int flyOrbitNearDist = 2;

    [Tooltip("Seuil de fuite : 0 = jamais, 0.3 = fuit a 30 pourcent HP")]
    [Range(0f, 1f)] public float fleeThreshold = 0f;

    [Header("Perception et Territoire")]
    [Tooltip("Rayon de vue — au dela l ennemi perd le heros de vue. " +
             "Melee/Ranged = LOSANGE (Manhattan). FLYING = carre CHEBYSHEV de ce rayon avec " +
             "les 4 coins extremes coupes (ex. 3 = carre 7x7 sans les coins (±3,±3)).")]
    [Range(1, 10)] public int perceptionRadius = 3;

    [Tooltip("Rayon de ronde quand cache (etat Errant)")]
    [Range(1, 8)] public int territoryRadius = 3;

    [Tooltip("Couleur du fog affiche au hover sur les cases du rayon de perception")]
    public Color perceptionFogColor = new Color(1f, 0f, 0f, 0.15f);

    [Header("Icone grille (case non revelee)")]
    [Tooltip("Sprite affiche sur la case avant que l ennemi apparaisse")]
    public Sprite gridIcon;
}

// ─── Une entree de butin d ennemi (chantier ④ 4f) ────────────────────────────

/// <summary>
/// Un objet que peut lacher un ennemi, avec sa probabilite et sa quantite.
///
/// ─── POURQUOI PAS LootEntry, QUI EXISTE DEJA ───
///
/// LootEntry (World/LootTable.cs) a presque la bonne forme, mais son champ chance
/// porte [Range(0f, 0.5f)] : il est PLAFONNE A 50 %. Or le steak d ours est a 65 %
/// et les pieces de mercenaire a 70 %. Le reutiliser aurait rogne ces valeurs en
/// silence des la premiere ouverture de l Inspector — un bug invisible dans le code
/// et introuvable autrement qu en comparant les chiffres.
///
/// Le butin de biome (par case revelee) et le butin d ennemi (par mort) n ont pas
/// les memes ordres de grandeur ; deux types valent mieux qu une plage elargie qui
/// laisserait mettre 70 % de chance sur chaque case de foret.
/// </summary>
[System.Serializable]
public class EnemyDropEntry
{
    [Tooltip("L objet lache.")]
    public ItemID item;

    [Tooltip("Probabilite que cet objet tombe, de 0 a 1 (0.5 = une fois sur deux). " +
             "Chaque entree est tiree independamment : un ennemi peut tout lacher, " +
             "ou rien.")]
    [Range(0f, 1f)] public float chance = 0.5f;

    [Tooltip("Quantite minimum si l objet tombe.")]
    [Min(1)] public int minQuantity = 1;

    [Tooltip("Quantite maximum. Egale au minimum = quantite fixe.")]
    [Min(1)] public int maxQuantity = 1;
}
