using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// EnemyStats — LE resolveur des statistiques d ennemi.
///
/// Une seule regle, un seul endroit : **l asset d abord, les defauts ensuite**.
///
///     EnemyDatabase.Instance.Get(type)   ->  si l entree existe, elle gagne
///     EnemyDefaults.Get(r)            ->  sinon, le filet
///
/// ─── POURQUOI CENTRALISER ───
///
/// Ce « si la donnee existe, sinon le repli » etait ecrit SIX fois, dans deux
/// fichiers, avec six replis differents qui ne s accordaient pas. Chaque nouvelle
/// question sur un ennemi ajoutait sa propre copie, et chaque copie oubliait des
/// ennemis — ceux de grotte n etaient dans aucune des tables de Cell.
///
/// Desormais EnemyInstance et Cell posent leur question ici, et nulle part ailleurs.
///
/// ─── LES AVERTISSEMENTS ───
///
/// Quand un defaut est servi, c est qu un asset est incomplet. On le dit en console,
/// mais UNE SEULE FOIS par ennemi : ces methodes sont appelees a chaque attaque et a
/// chaque revelation, et un avertissement par image noierait la console.
///
/// ─── LES DEUX UNITES DES DEGATS D ATTAQUE ───
///
/// Attention, ce n est pas une coquetterie : le jeu lit les degats d attaque dans
/// DEUX unites selon le type d attaque, et c etait deja le cas avant.
///
///     melee  -> AttackHalfHearts, en DEMI-coeurs. Respecte EnemyData.attackDamageHearts,
///               donc un ennemi peut infliger 0,5 coeur.
///     tir    -> AttackHearts, en COEURS. Lit EnemyData.attackDmg et IGNORE
///               attackDamageHearts (ProjectileLauncher publie OnPlayerDamaged.Damage,
///               qui est en coeurs).
///
/// Consequence concrete : un ennemi a distance regle avec attackDamageHearts = 1,5 et
/// attackDmg laisse a 1 frappe pour 1,5 coeur en melee mais pour 1 COEUR au javelot.
/// Les deux champs d EnemyData disent la meme chose et ne sont pas lus au meme endroit.
///
/// Les deux unites sont reproduites a l identique ici, volontairement : les unifier
/// changerait les degats a distance, ce qui n est pas le propos de cette sous-etape.
/// C est une decision de jeu, a prendre a part.
/// </summary>
public static class EnemyStats
{
    // Avertissements deja emis, pour n en emettre qu un par ennemi et par champ.
    private static readonly HashSet<string> _warned = new HashSet<string>();

    /// <summary>
    /// L entree d asset de cet ennemi, ou null. UNE seule regle de resolution dans
    /// tout le projet : l identifiant texte d abord, la valeur d enum ensuite.
    ///
    /// Le repli sur l enum n est pas un detail : un identifiant qui ne correspond a
    /// rien (faute de frappe, asset renomme) ne fait pas perdre l ennemi, il retombe
    /// sur son type. C est aussi ce qui fait qu un EnemyRef construit depuis un
    /// simple CellContent se comporte exactement comme avant la 4d.
    /// </summary>
    private static EnemyData Data(EnemyRef r)
    {
        var db = EnemyDatabase.Instance;
        if (db == null) return null;

        if (r.HasId)
        {
            var byId = db.Get(r.Id);
            if (byId != null) return byId;
        }
        return db.Get(r.Type);
    }

    /// <summary>
    /// Meme resolution, exposee pour les rares appelants qui ont besoin de l entree
    /// complete (perception, comportement, prefab) et pas d un champ isole.
    /// </summary>
    public static EnemyData DataOf(EnemyRef r) => Data(r);

    private static void WarnDefault(EnemyRef r, string champ)
    {
        string key = r.ToString() + "." + champ;
        if (!_warned.Add(key)) return;

        string id = EnemyDefaults.IdFor(r.Type);
        Debug.LogWarning(
            $"[EnemyStats] {r} : « {champ} » vient des valeurs par defaut, pas de " +
            $"l asset. Ajoute une entree pour cet ennemi dans EnemyDatabase" +
            (id != null ? $" avec l identifiant « {id} »" : "") +
            $". (Message unique pour ce champ.)");
    }

    /// <summary>Vide la memoire des avertissements — nouvelle partie, rechargement d assets.</summary>
    public static void ResetWarnings() => _warned.Clear();

    // =========================================================================
    // Les statistiques
    // =========================================================================

    /// <summary>Points de vie maximum, en COEURS.</summary>
    public static int MaxHPHearts(EnemyRef r)
    {
        var d = Data(r);
        if (d != null) return d.maxHP;

        var def = EnemyDefaults.Get(r);
        if (!def.HasValue) return 2;            // etait le « _ => 2 » de GetMaxHP
        WarnDefault(r, "maxHP");
        return def.Value.MaxHPHearts;
    }

    /// <summary>
    /// Degats d attaque en COEURS — l unite du TIR (ProjectileLauncher).
    /// Lit attackDmg et ignore attackDamageHearts, exactement comme avant.
    /// </summary>
    public static int AttackHearts(EnemyRef r)
    {
        var d = Data(r);
        if (d != null) return d.attackDmg;

        var def = EnemyDefaults.Get(r);
        if (!def.HasValue) return 1;            // etait le « _ => 1 » de GetAttackDamage
        WarnDefault(r, "attackDmg");
        return def.Value.AttackHearts;
    }

    /// <summary>
    /// Degats d attaque en DEMI-coeurs — l unite de la MELEE.
    /// Priorite a attackDamageHearts (qui autorise 0,5), sinon attackDmg x 2.
    /// Minimum 1 demi : un ennemi qui attaque ne fait jamais 0.
    /// </summary>
    public static int AttackHalfHearts(EnemyRef r)
    {
        var d = Data(r);
        if (d != null)
        {
            if (d.attackDamageHearts > 0f)
                return Mathf.Max(1, Mathf.RoundToInt(d.attackDamageHearts * 2f));
            return Mathf.Max(1, d.attackDmg) * 2;
        }

        // Sans asset : exactement l ancien repli, « max(1, degats en coeurs) x 2 ».
        return Mathf.Max(1, AttackHearts(r)) * 2;
    }

    /// <summary>XP gagnee en TUANT l ennemi.</summary>
    public static int XpOnKill(EnemyRef r)
    {
        var d = Data(r);
        if (d != null) return d.xpReward;

        var def = EnemyDefaults.Get(r);
        if (!def.HasValue) return 10;           // etait le « _ => 10 » de GetXPValue
        WarnDefault(r, "xpReward");
        return def.Value.XpOnKill;
    }

    /// <summary>
    /// XP gagnee en REVELANT la case de l ennemi.
    ///
    /// Distincte de XpOnKill, et c est voulu : dans ce jeu l experience se recupere
    /// par la decouverte, donc reveler et vaincre ne valent pas la meme chose.
    ///
    /// Nouveau champ d asset, c etait auparavant code dans Cell.XPValue sans aucun
    /// moyen de le regler. Il n est lu que si EnemyData.overrideDiscovery est coche :
    /// un asset enregistre avant l existence de ces champs se relit donc forcement
    /// a « ne pas remplacer », et garde ses valeurs actuelles.
    /// </summary>
    public static int XpOnReveal(EnemyRef r)
    {
        var d = Data(r);
        if (d != null && d.overrideDiscovery) return d.xpOnReveal;

        var def = EnemyDefaults.Get(r);
        if (!def.HasValue) return 0;            // etait le « _ => 0 » de Cell.XPValue
        return def.Value.XpOnReveal;            // pas d avertissement : champ tout neuf,
                                                // personne ne l a encore rempli.
    }

    /// <summary>
    /// Degats subis par le heros a la REVELATION de la case, en COEURS.
    /// Publie comme OnPlayerDamaged.Damage, donc bien en coeurs.
    ///
    /// Nouveau champ d asset, meme interrupteur que XpOnReveal.
    /// </summary>
    public static int DamageOnRevealHearts(EnemyRef r)
    {
        var d = Data(r);
        if (d != null && d.overrideDiscovery) return d.damageOnReveal;

        var def = EnemyDefaults.Get(r);
        if (!def.HasValue) return 0;            // etait le « _ => 0 » de Cell.DamageOnReveal
        return def.Value.DamageOnRevealHearts;
    }

    /// <summary>Nom affiche de l ennemi.</summary>
    public static string DisplayName(EnemyRef r)
    {
        var d = Data(r);
        if (d != null && !string.IsNullOrEmpty(d.displayName)) return d.displayName;

        var def = EnemyDefaults.Get(r);
        if (!def.HasValue) return "Ennemi";     // etait le « _ => "Ennemi" » de GetEnemyName
        WarnDefault(r, "displayName");
        return def.Value.DisplayName;
    }

    /// <summary>
    /// Icone affichee SUR LA CASE avant que l ennemi n apparaisse (chantier ④ 4c).
    /// Renvoie null si l asset n en fournit pas : l appelant retombe alors sur son
    /// propre sprite serialise.
    ///
    /// ─── POURQUOI CE N EST PAS UN CHAMP NOUVEAU ───
    ///
    /// EnemyData.gridIcon existait DEJA, avec exactement cette description, et n
    /// etait lu par PERSONNE : seul AssetPreLoader le prechargeait. Pendant ce temps
    /// CellView portait six Sprite serialises qui disaient la meme chose.
    ///
    /// Le doublon avait un cout visible : la table de CellView ne couvrait que six
    /// ennemis, donc le Crabe, l Araignee, la Chauve-souris et les deux Gobelins n
    /// avaient AUCUNE icone de case en surface. Le champ de donnees peut les couvrir
    /// tous, sans ligne de code.
    ///
    /// ─── ET LES QUATRE AUTRES VUES DE CASE ───
    ///
    /// Grotte, plage, foret et stage n ont pas besoin de ceci : elles instancient
    /// EnemyData.prefab, qui porte son propre SpriteRenderer. Seule la surface
    /// affiche une icone de case AVANT l apparition de l ennemi.
    /// </summary>
    public static Sprite GridIcon(EnemyRef r)
    {
        var d = Data(r);
        if (d != null && d.gridIcon != null) return d.gridIcon;

        // Pas d avertissement ici : seul l appelant sait s il possede un repli utile.
        return null;
    }

    /// <summary>
    /// Previent une seule fois qu un ennemi n a pas de gridIcon dans l asset et
    /// qu on est donc retombe sur un sprite serialise de la vue. Appele par la vue,
    /// qui est la seule a savoir si son repli a servi.
    /// </summary>
    public static void WarnMissingGridIcon(EnemyRef r)
        => WarnDefault(r, "gridIcon");

    /// <summary>
    /// Ce que lache cet ennemi en mourant. Jamais null — un tableau vide signifie
    /// « rien ».
    ///
    /// Resolution habituelle : l asset d abord — mais seulement si son interrupteur
    /// overrideDrops est coche — les defauts ensuite. L interrupteur est ce qui
    /// permet de dire « cet ennemi ne lache rien » sans que ce soit confondu avec
    /// « champ non rempli ».
    ///
    /// ─── NON BRANCHE AUJOURD HUI ───
    ///
    /// LootSystem.RollEnemyDrop, seul consommateur de cette methode, n a AUCUN
    /// appelant : les ennemis ne lachent rien en jeu. Les donnees sont pretes, le
    /// branchement est une decision de jeu qui reste a prendre.
    /// </summary>
    public static EnemyDropEntry[] Drops(EnemyRef r)
    {
        var d = Data(r);
        if (d != null && d.overrideDrops)
            return d.drops ?? System.Array.Empty<EnemyDropEntry>();

        var def = EnemyDefaults.Get(r);
        if (def.HasValue && def.Value.Drops != null) return def.Value.Drops;

        return System.Array.Empty<EnemyDropEntry>();
    }
}
