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
///   - Ajouter une entree ici avec le prefab
///   - Zero code supplementaire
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
    private void OnEnable() => Instance = this;

    public EnemyData Get(CellContent type)
    {
        if (_enemies == null) return null;
        foreach (var e in _enemies)
            if (e != null && e.enemyType == type) return e;
        return null;
    }

    // Exposer tous les ennemis pour préchargement dans AssetPreloader
    public EnemyData[] All => _enemies;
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
    public CellContent enemyType;
    public string displayName = "Ennemi";

    [Header("Prefab")]
    [Tooltip("GO avec SpriteRenderer + EnemyInstance + Collider")]
    public GameObject prefab;

    [Header("Stats de base")]
    public int maxHP = 3;

    [Tooltip("Degats LEGACY en COEURS entiers. Utilise seulement si attackDamageHearts = 0.")]
    public int attackDmg = 1;

    [Tooltip("Degats en COEURS avec demi-coeur (pas de 0.5). 0 = utiliser attackDmg (legacy). " +
             "Ex : 0.5 = demi-coeur (chauve-souris rapide), 1 = un coeur, 1.5 = un coeur et demi, " +
             "2 = deux coeurs. Converti en demi-coeurs : round(valeur x 2).")]
    public float attackDamageHearts = 0f;

    public int xpReward = 10;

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