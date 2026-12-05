using UnityEngine;

/// <summary>
/// EnemyDefaults — LA table de valeurs par defaut des ennemis integres.
///
/// ─── CE QU ELLE REMPLACE ───
///
/// Avant, « quelles sont les PV de cet ennemi » se resolvait a SIX endroits, chacun
/// avec son propre repli code en dur :
///
///   EnemyInstance.GetMaxHP          PV, en coeurs
///   EnemyInstance.GetAttackDamage   degats, en coeurs
///   EnemyInstance.GetXPValue        XP a la mort
///   EnemyInstance.GetEnemyName      nom affiche
///   Cell.XPValue                    XP a la REVELATION  (pas reglable par asset)
///   Cell.DamageOnReveal             degats a la REVELATION (pas reglable non plus)
///
/// Ces tables ne s accordaient pas entre elles, et chacune en oubliait d autres :
/// celle des PV ignorait Araignee, Chauve-souris et les Gobelins ; celle des degats
/// ignorait Loup, Mercenaire et les Bandits ; celles de Cell ignoraient les quatre
/// ennemis de grotte. Un ennemi absent d un asset recevait donc des valeurs fausses
/// EN SILENCE, et differentes selon la question posee.
///
/// ─── CE QUI EST ICI, ET CE QUI N Y EST PAS ───
///
/// Ces valeurs sont des DEFAUTS, pas la verite. EnemyStats interroge toujours
/// EnemyDatabase d abord ; cette table ne sert que pour un champ qu aucun asset ne
/// renseigne. C est un filet, et il previent en console quand il sert.
///
/// Les valeurs ci-dessous reproduisent EXACTEMENT celles du code d avant, zeros
/// compris, pour que la sous-etape 4b ne change rien en jeu. Deux consequences
/// assumees, qui etaient deja la :
///
///   - Araignee, Chauve-souris, Gobelin Lance et Gobelin Masse donnent 0 XP de
///     decouverte et 0 degat a la revelation, alors qu ils frappent le plus fort du
///     jeu (4, 3, 6 et 8). Ils n etaient tout simplement pas dans les tables de Cell.
///   - Le Crabe et le Boss s appellent « Ennemi » : ils manquaient au switch des
///     noms, qui retombait sur « Ennemi ».
///
/// Ce sont des decisions de jeu, pas des defauts d architecture. Elles se corrigent
/// maintenant en remplissant l asset, SANS toucher au code — c est precisement ce
/// que cette sous-etape rend possible.
///
/// ─── AJOUTER UN ENNEMI ───
///
/// On n ajoute PAS d entree ici. Cette table ne couvre que les onze ennemis
/// historiques, ceux qui ont une valeur d enum. Un ennemi cree apres le chantier ④
/// vit entierement dans son asset EnemyData, avec son identifiant texte.
/// </summary>
public static class EnemyDefaults
{
    /// <summary>Valeurs par defaut d un ennemi integre. Unites indiquees par champ.</summary>
    public struct Entry
    {
        /// <summary>Identifiant texte canonique (« enemy.loup »).</summary>
        public string Id;

        /// <summary>Valeur d enum historique.</summary>
        public CellContent Type;

        /// <summary>Nom affiche.</summary>
        public string DisplayName;

        /// <summary>Points de vie, en COEURS (doubles en demis par EnemyInstance).</summary>
        public int MaxHPHearts;

        /// <summary>Degats d attaque, en COEURS. Voir EnemyStats pour les deux unites.</summary>
        public int AttackHearts;

        /// <summary>XP gagnee en TUANT l ennemi.</summary>
        public int XpOnKill;

        /// <summary>
        /// XP gagnee en REVELANT sa case. Volontairement distincte de XpOnKill :
        /// dans ce jeu l experience se recupere par la decouverte, donc reveler et
        /// vaincre sont deux evenements qui ne valent pas la meme chose.
        /// </summary>
        public int XpOnReveal;

        /// <summary>Degats subis par le heros a la REVELATION de la case, en COEURS.</summary>
        public int DamageOnRevealHearts;

        /// <summary>
        /// Butin par defaut de cet ennemi, ou null s il ne lache rien.
        ///
        /// NON BRANCHE : LootSystem.RollEnemyDrop n a aucun appelant, donc ces
        /// valeurs ne produisent rien en jeu. Elles sont conservees parce qu elles
        /// portent une intention de reglage reelle — elles etaient dans six champs
        /// serialises de LootSystem — et serviront le jour ou le butin sera branche.
        /// </summary>
        public EnemyDropEntry[] Drops;
    }

    // =========================================================================
    // La table
    //
    // Colonnes :      id                    enum                        nom
    //                 PV   att   XP tue   XP revele   degat revele
    // =========================================================================

    private static readonly Entry[] _entries =
    {
        E("enemy.loup",          CellContent.Enemy_Wolf,         "Loup",          2, 1, 10,   5, 1,
          new[] { Drop(ItemID.SteackCru, 0.50f, 1), Drop(ItemID.PeauAnimal, 0.15f, 1) }),
        E("enemy.ours",          CellContent.Enemy_Bear,         "Ours",          6, 2, 30,  12, 2,
          new[] { Drop(ItemID.SteackCru, 0.65f, 1), Drop(ItemID.PeauAnimal, 0.25f, 1) }),
        E("enemy.mercenaire",    CellContent.Enemy_Mercenary,    "Mercenaire",    3, 1, 10,   7, 1,
          new[] { Drop(ItemID.PieceOr, 0.70f, 2) }),
        E("enemy.bandit_epee",   CellContent.Enemy_BanditSword,  "Bandit",        3, 1, 20,   7, 1,
          new[] { Drop(ItemID.PieceOr, 0.50f, 1) }),
        E("enemy.bandit_archer", CellContent.Enemy_BanditArcher, "Archer",        2, 1, 25,   8, 1),

        // Le Crabe manquait au switch des noms -> « Ennemi ». Reproduit tel quel.
        E("enemy.crabe",         CellContent.Enemy_Crab,         "Ennemi",        2, 1, 10,   8, 1),

        // Les quatre ennemis de grotte : absents des tables de Cell, donc 0 XP de
        // decouverte et 0 degat a la revelation. Reproduit tel quel (voir l en-tete).
        E("enemy.araignee",      CellContent.Enemy_Spider,       "Araignee",      2, 4, 15,   0, 0),
        E("enemy.chauve_souris", CellContent.Enemy_Bat,          "Chauve-Souris", 2, 3, 12,   0, 0),
        E("enemy.gobelin_lance", CellContent.Enemy_GoblinLance,  "Goblin Lance",  2, 6, 25,   0, 0),
        E("enemy.gobelin_masse", CellContent.Enemy_GoblinMasse,  "Goblin Masse",  2, 8, 30,   0, 0),

        // Le Boss : 2 PV, 1 degat et 10 XP a la mort ne sont pas des valeurs de boss
        // — c est ce que les replis donnaient, faute d entree pour lui. Reproduit tel
        // quel : si ton asset a une entree de boss, elle gagne et rien de ceci ne sert.
        E("enemy.boss",          CellContent.Enemy_Boss,         "Ennemi",        2, 1, 10, 100, 3),
    };

    /// <summary>Raccourci de lecture pour la table de butin ci-dessus.</summary>
    private static EnemyDropEntry Drop(ItemID item, float chance, int qty)
        => new EnemyDropEntry
        {
            item = item,
            chance = chance,
            minQuantity = qty,
            maxQuantity = qty
        };

    private static Entry E(string id, CellContent type, string name,
                           int hp, int atk, int xpKill, int xpReveal, int dmgReveal,
                           EnemyDropEntry[] drops = null)
        => new Entry
        {
            Id = id,
            Type = type,
            DisplayName = name,
            MaxHPHearts = hp,
            AttackHearts = atk,
            XpOnKill = xpKill,
            XpOnReveal = xpReveal,
            DamageOnRevealHearts = dmgReveal,
            Drops = drops
        };

    // =========================================================================
    // Acces — par valeur d enum ET par identifiant texte
    // =========================================================================
    //
    // POURQUOI LES DEUX PORTES. L identifiant texte est la cle d avenir (la plage
    // d enum 10..19 est pleine, cf. GameEnums). Mais le champ « id » d un asset peut
    // etre vide aujourd hui, alors que la valeur d enum est toujours la. La table
    // repond donc aux deux, et c est ELLE qui definit l identifiant canonique de
    // chacun des onze ennemis historiques.

    /// <summary>Defauts de cet ennemi, ou null s il n est pas un ennemi integre.</summary>
    public static Entry? Get(CellContent type)
    {
        for (int i = 0; i < _entries.Length; i++)
            if (_entries[i].Type == type) return _entries[i];
        return null;
    }

    /// <summary>Defauts de cet ennemi par identifiant texte, ou null.</summary>
    public static Entry? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        for (int i = 0; i < _entries.Length; i++)
            if (_entries[i].Id == id) return _entries[i];
        return null;
    }

    /// <summary>
    /// Defauts d un ennemi designe par EnemyRef — l identifiant d abord, la valeur
    /// d enum ensuite : exactement la meme regle de resolution que dans EnemyStats.
    ///
    /// Un ennemi cree APRES le chantier ④ n a aucune entree ici, et c est voulu : il
    /// vit entierement dans son asset. Get renvoie alors null, et EnemyStats retombe
    /// sur les valeurs neutres de ses propres methodes.
    /// </summary>
    public static Entry? Get(EnemyRef r)
    {
        if (r.HasId)
        {
            var byId = Get(r.Id);
            if (byId.HasValue) return byId;
        }
        return Get(r.Type);
    }

    /// <summary>
    /// Identifiant canonique d un ennemi historique (« enemy.loup »), ou null.
    /// C est ce qu il faut mettre dans le champ « Id » de son asset EnemyData.
    /// </summary>
    public static string IdFor(CellContent type)
    {
        var e = Get(type);
        return e.HasValue ? e.Value.Id : null;
    }

    /// <summary>Toutes les entrees — pour la validation d EnemyDatabase.</summary>
    public static Entry[] All => _entries;
}
