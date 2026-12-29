// GameEnums - Centralise tous les enums du projet.

// Etat global du jeu
public enum GameState
{
    MainMenu, ChapterSelect, Playing, Paused,
    LevelTransition, BossFight, GameOver, Victory, MetaShop
}

// Type de biome
public enum BiomeType
{
    None = 0, Forest = 1, Cave = 2, Beach = 3, Desert = 4, FirForest = 5, BossArena = 99
}

// Contenu d'une cellule
//
// ─── ATTENTION : LES VALEURS 10 A 19 SONT PLEINES (chantier ④) ───
//
// Les ennemis occupent 10..19, et 20 est deja Treasure_Chest. Il n'y a donc PLUS
// DE PLACE pour un 11e ennemi : en ajouter un obligerait a renumeroter les
// tresors, ce qui casserait toutes les valeurs deja serialisees dans les assets
// et dans les stages d'arene.
//
// C'est pour cela que le chantier ④ fait porter l'identite d'un ennemi par un
// IDENTIFIANT TEXTE sur EnemyData (« enemy.loup ») et non par une valeur d'enum.
// Les 11 valeurs ci-dessous restent lisibles pour ne rien casser ; les ennemis
// AJOUTES ENSUITE n'ont pas besoin de valeur propre.
//
// Noter aussi Enemy_Boss = 99, HORS de la plage 10..19. C'est ce qui rendait
// Cell.IsEnemy faux pour le boss. La reponse a « est-ce un ennemi » est
// maintenant unique : CellContentRules.IsEnemy, en bas de ce fichier.
public enum CellContent
{
    Empty = 0,
    Number = 1,
    Enemy_Wolf = 10,
    Enemy_Bear = 11,
    Enemy_Mercenary = 12,
    Enemy_BanditSword = 13,
    Enemy_BanditArcher = 14,
    Enemy_Crab = 15,
    Enemy_Spider = 16,
    Enemy_Bat = 17,
    Enemy_GoblinLance = 18,
    Enemy_GoblinMasse = 19,
    Enemy_Boss = 99,

    // ─── LA valeur des ennemis AJOUTES APRES LE CHANTIER ④ ───────────────────
    //
    // 50, volontairement loin de toutes les plages existantes : ennemis
    // historiques en 10..19, tresors en 20..24, piege a 30, boss a 99. Aucun
    // risque de collision avec un champ deja serialise.
    //
    // CE QUE CETTE VALEUR SIGNIFIE : « un ennemi, lequel est dit par
    // l identifiant texte ». Plusieurs ennemis differents la partagent donc, et
    // c est normal — leur identite est dans Cell.EnemyId, pas ici. Une case en
    // CellContent.Enemy SANS EnemyId est inutilisable, et EnemyDatabase le
    // signale.
    //
    // POURQUOI ELLE EXISTE : la plage 10..19 est pleine (20 est Treasure_Chest),
    // donc un onzieme ennemi ne peut plus avoir sa propre valeur. Et EnemyData
    // n est pas un ScriptableObject mais une classe imbriquee dans l asset
    // EnemyDatabase : on ne peut pas la referencer depuis un autre asset. Un
    // identifiant texte etait la seule designation possible.
    Enemy = 50,
    Treasure_Chest = 20,
    Treasure_Campfire = 21,
    Treasure_Flower = 22,
    Treasure_Fountain = 23,
    Treasure_Scroll = 24,
    Trap = 30
}

// Etat visuel d'une cellule
public enum CellState
{
    Hidden, Revealed, Flagged, Questioned
}

// enum EnemyType SUPPRIME en chantier ④ : code mort.
//
// Il listait Wolf, Bear, Mercenary, BanditSword, BanditArcher, CoralReef, Spider,
// Bat, GoblinLance, GoblinMasse, Boss — et n'etait utilise NULLE PART. Tout le
// projet type les ennemis par CellContent ; EnemyInstance.EnemyType est d'ailleurs
// un CellContent, pas cet enum.
//
// Il avait deja divergé : « CoralReef » ici contre « Enemy_Crab » dans CellContent.
// Deux listes du meme contenu qui se desynchronisent en silence, c'est exactement
// ce que l'identifiant texte supprime.

// Type de tresor
public enum TreasureType
{
    Chest, Campfire, Flower, Fountain, Scroll
}

// Capacites joueur
public enum AbilityType
{
    BasicFlag, ChordClick, ProbabilityDisplay, ZoneScan,
    EnemyRadar, MultiFlag, Compass, StoneAmulet,
    HunterScope, InvisibilityCloak, Pickaxe
}

// Direction
public enum Direction { Up, Down, Left, Right, UpLeft, UpRight, DownLeft, DownRight }

// Niveau de rarete
public enum Rarity { Common, Uncommon, Rare, Epic, Legendary }

// Resultat d'une revelation
public enum RevealResult
{
    Empty, Number, EnemyHit, TreasureFound,
    TrapTriggered, BossFound, AlreadyRevealed, Flagged
}

// Type d'objet inventaire
public enum ItemType
{
    Currency, Consumable, Material, QuestItem
}

// Identifiant unique de chaque objet
public enum ItemID
{
    None = 0,
    PieceOr = 1,
    Pomme = 2,
    Branche = 3,
    SteackCru = 4,
    SteackCuit = 5,
    PeauAnimal = 6,
    Fromage = 7,
    Fleur = 8,
    Parchemin = 9,

    // ── Forêt ────────────────────────
    FleurRouge = 10,

    // ── Cave ─────────────────────────
    Silex = 11,
    Cristal = 12,
    Champignon = 13,

    // ── Plage ────────────────────────
    NoixDeCoco = 14,
    FibreDePalme = 15,

    // ── Munitions ────────────────────
    Javelin = 16,

    // ── Forêt de sapin ───────────────
    Resine = 17,
    Framboise = 18,
}

// Cote du bord de grille pour la mer
public enum CoastSide
{
    South,      // bas — cote horizontale
    East,       // droite — cote verticale
    West,       // gauche — cote verticale
    RandomWE    // probabilite 50/50 entre West et East
}

// Slot d'equipement
public enum EquipSlot
{
    Weapon, Armor, Helmet, Ring
}

// Stats bonus equipement
public enum StatBonus
{
    AttackDamage, Defense, MaxHP, XPBonus, LootChance
}

// Type de notification HUD
public enum NotificationType
{
    Info, Item, Damage, LevelUp, Warning, XP,
    // Dialogue : lignes de PNJ/quete deja affichees dans la DialogueBox. Le toast (HUDView) les
    // montre encore, mais la ConsoleBox les IGNORE (pas de doublon des discussions dans le journal).
    Dialogue
}
// =============================================================================
// CellContentRules — LA definition de ce qu'est un ennemi (chantier ④, 4a)
// =============================================================================
//
// ─── POURQUOI CE BLOC EXISTE ───
//
// Avant, « est-ce un ennemi ? » avait QUATRE reponses dans le projet, dont deux
// fausses, et elles ne s'accordaient que sur 6 des 11 valeurs d'ennemi :
//
//   Cell.IsEnemy                 (int)Content >= 10 && < 20     boss EXCLU
//   UnderGroundCellView:149      meme test, recopie en ligne    boss EXCLU
//   CellView:226-232             liste de 7 case                Araignee, Chauve-
//                                                               souris et les deux
//                                                               Gobelins MANQUANTS
//   StageConfig.IsEnemyContent   plage + boss                   correcte
//
// Consequence mesuree : 5 ennemis sur 11 etaient classes differemment selon
// l'endroit du code qui posait la question. Le boss, lui, n'etait un ennemi pour
// personne sauf StageConfig et CellView — d'ou les 19 endroits qui ecrivent
// « IsEnemy || IsBoss » a la main, et les 22 qui ont oublie de le faire.
//
// ─── POURQUOI UNE LISTE ET PAS UNE PLAGE ───
//
// Une plage numerique est muette : elle ne dit pas quelles valeurs elle inclut, et
// elle inclut d'avance celles qui n'existent pas encore. C'est elle qui a avale le
// boss a 99 sans un mot. Une liste explicite se lit, et un ennemi oublie se voit.
//
// ─── CE QUI ARRIVE EN 4c ───
//
// L'autorite passera a EnemyData : « c'est un ennemi » voudra dire « la base a une
// entree pour ce contenu ». Ce bloc restera le repli pour la generation, qui
// tourne avant que la base soit forcement chargee.

public static class CellContentRules
{
    /// <summary>
    /// Ce contenu de case est-il un ennemi ? Boss COMPRIS — c'est la correction
    /// apportee par le chantier ④ : un boss est un ennemi, et quelque chose qui se
    /// bat n'a pas a etre traite comme une case inoffensive selon l'appelant.
    /// </summary>
    public static bool IsEnemy(CellContent c)
    {
        switch (c)
        {
            case CellContent.Enemy_Wolf:
            case CellContent.Enemy_Bear:
            case CellContent.Enemy_Mercenary:
            case CellContent.Enemy_BanditSword:
            case CellContent.Enemy_BanditArcher:
            case CellContent.Enemy_Crab:
            case CellContent.Enemy_Spider:
            case CellContent.Enemy_Bat:
            case CellContent.Enemy_GoblinLance:
            case CellContent.Enemy_GoblinMasse:
            case CellContent.Enemy_Boss:

            // Les ennemis definis par identifiant texte (chantier ④ 4e). Une seule
            // valeur pour tous : c est Cell.EnemyId qui dit lequel.
            case CellContent.Enemy:
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Ce contenu de case est-il un BOSS ? Distinct d'IsEnemy, et c'est voulu : un
    /// boss EST un ennemi, mais il occupe plusieurs cases et publie OnBossRevealed.
    ///
    /// ─── LIMITE CONNUE, ET CE QUI LA LEVE ───
    ///
    /// Enemy_Boss est UNE SEULE valeur pour TOUS les boss. Des que deux boss auront
    /// des comportements propres — deposables, effets, statuts — cette valeur ne
    /// pourra plus les distinguer.
    ///
    /// La reponse est celle du chantier ④ : l'identite d'un boss sera son
    /// IDENTIFIANT TEXTE (« enemy.ours_ancien », « enemy.roi_gobelin ») et le
    /// drapeau EnemyData.isBoss, pose des maintenant en 4a. Plusieurs boss pourront
    /// alors coexister SANS nouvelle valeur d'enum — ce qui est heureux, vu que la
    /// plage 10..19 est pleine.
    ///
    /// En 4c, cette methode interrogera EnemyData.isBoss et ne gardera la valeur
    /// d'enum que comme repli pour les stages deja enregistres.
    /// </summary>
    public static bool IsBoss(CellContent c) => c == CellContent.Enemy_Boss;
}
