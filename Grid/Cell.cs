using UnityEngine;

/// <summary>
/// Cell — Données pures d'une cellule de la grille.
/// Modèle de données (pas de MonoBehaviour).
/// Contient tout ce qui définit une case : position, contenu, état, biome.
/// </summary>
[System.Serializable]
public class Cell
{
    // ─── Position ─────────────────────────────────────────────────────────────
    public int X { get; private set; }
    public int Y { get; private set; }

    // ─── Contenu & État ───────────────────────────────────────────────────────

    private CellContent _content;

    /// <summary>
    /// Contenu de la case. Affecter autre chose qu un ennemi EFFACE EnemyId.
    ///
    /// ─── POURQUOI CET EFFACEMENT (chantier ④ 4d) ───
    ///
    /// Sans lui, un identifiant survivrait a la mort de son ennemi. La case repasse
    /// a Empty mais garde « enemy.loup », puis un autre ennemi s y installe et
    /// herite d une identite qui n est pas la sienne. Le bug serait rare, tardif et
    /// tres difficile a relier a sa cause.
    ///
    /// CONSEQUENCE POUR LES DEPLACEMENTS : il faut affecter Content AVANT EnemyId,
    /// sinon l affectation de Content efface l identifiant qu on vient de poser.
    /// Les trois endroits concernes (GridManager.MoveEnemyOnGrid,
    /// UndergroundGrid.MoveEnemyOnGrid, ArenaGrid.SyncEnemyContents) le font dans
    /// cet ordre, et le disent en commentaire.
    /// </summary>
    public CellContent Content
    {
        get => _content;
        set
        {
            _content = value;
            if (!CellContentRules.IsEnemy(value)) EnemyId = null;
        }
    }

    /// <summary>
    /// Identifiant texte de l ennemi occupant cette case, ou null (chantier ④ 4d).
    ///
    /// Vide pour les onze ennemis historiques, qui se designent par leur valeur
    /// d enum. Renseigne pour un ennemi cree ensuite, qui n a PAS de valeur d enum
    /// propre — la plage CellContent.Enemy_* (10 a 19) etant pleine.
    /// </summary>
    public string EnemyId
    {
        get => _enemyId;

        // ─── POURQUOI CE SETTER NORMALISE (chantier ⑥ 6f) ───
        //
        // « Pas d identifiant » doit s ecrire d UNE seule facon. Il s en ecrivait
        // deux : null, pose par le setter de Content et par EnemyRef(CellContent), et
        // la chaine VIDE, parce que SpawnEntry.enemyId vaut "" — un champ texte
        // d inspecteur Unity n est jamais null, il est vide.
        //
        // Les deux se lisent pareil a l oeil et par HasId, mais "" == null est FAUX.
        // La sauvegarde a rendu la difference visible : la case restauree portait ""
        // (venu de la table de spawn), l ennemi en scene portait null (venu de la
        // conversion implicite depuis CellContent), la reconciliation concluait
        // « ce n est pas le meme ennemi » et detruisait tous les ennemis vivants.
        //
        // Normaliser ici plutot que comparer prudemment partout : il y a un seul
        // setter, il y aura beaucoup de comparaisons.
        set => _enemyId = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private string _enemyId;

    /// <summary>
    /// Designation complete de l ennemi de cette case : identifiant si elle en a un,
    /// valeur d enum sinon. C est ce qu il faut passer a EnemyStats, jamais Content
    /// seul — sinon un ennemi defini par identifiant perdrait ses statistiques.
    /// </summary>
    public EnemyRef Enemy => new EnemyRef(_content, EnemyId);

    public CellState State { get; private set; }
    public BiomeType Biome { get; set; }

    // ─── Chiffre d'adjacence (1-8, 0 = aucun) ────────────────────────────────
    public int AdjacentDangerCount { get; set; }

    // ─── Flags ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Cette case contient-elle un ennemi ? Boss COMPRIS depuis le chantier ④.
    ///
    /// ─── CE QUI A CHANGE, ET POURQUOI C EST IMPORTANT ───
    ///
    /// C'etait : (int)Content >= 10 && (int)Content < 20.
    ///
    /// Or Enemy_Boss = 99, HORS de cette plage : un boss n'etait donc PAS un ennemi
    /// pour cette propriete, ni pour IsDangerous. D'ou les 19 endroits du projet qui
    /// ecrivent « IsEnemy || IsBoss » a la main — et les 22 qui ont oublie de le
    /// faire, et traitaient donc un boss comme une case inoffensive.
    ///
    /// La definition est maintenant unique (CellContentRules.IsEnemy) et par liste
    /// explicite, pas par plage. Les « || IsBoss » restants sont devenus redondants ;
    /// ils sont inoffensifs et laisses en place pour ne pas gonfler le diff.
    /// </summary>
    public bool IsEnemy => CellContentRules.IsEnemy(Content);

    public bool IsTreasure => (int)Content >= 20 && (int)Content < 30;
    public bool IsTrap => Content == CellContent.Trap;

    /// <summary>
    /// Cette case contient-elle un boss ? Reste distinct d'IsEnemy : un boss EST un
    /// ennemi (IsEnemy est vrai), mais il occupe plusieurs cases et publie
    /// OnBossRevealed. Deviendra pilote par EnemyData.isBoss en 4c, ce qui
    /// permettra plusieurs boss distincts sans nouvelle valeur d'enum.
    /// </summary>
    public bool IsBoss => CellContentRules.IsBoss(Content);

    public bool IsDangerous => IsEnemy || IsTrap;
    public bool IsEmpty => Content == CellContent.Empty;
    public bool IsNumber => Content == CellContent.Number;
    public bool IsHidden => State == CellState.Hidden;
    public bool IsRevealed => State == CellState.Revealed;
    public bool IsMountainReserved { get; set; } = false;
    /// <summary>True = intérieur plateau (HighGrid fog). False = silhouette (MainGrid fog).</summary>
    public bool IsMountainPlateau { get; set; } = false;
    /// <summary>True = cellule eau/côtière — bloque spawn, révélation, mouvement héros.</summary>
    public bool IsCoastWater { get; set; } = false;

    // ─── Terrain (chantier Stage Arena, etape 1) ──────────────────────────────
    /// <summary>
    /// Type de terrain de la case. Sol par defaut : l aventure n est pas modifiee.
    /// Les stages le renseignent via TerrainRules.Apply, qui met aussi a jour
    /// IsCoastWater / IsMountainReserved pour que pathfinder, flood fill et vues
    /// existants reagissent sans modification.
    /// </summary>
    public TerrainType Terrain { get; set; } = TerrainType.Sol;
    /// <summary>True = case infranchissable et non revelable (eau, montagne, mur).</summary>
    public bool IsObstacle => Terrain != TerrainType.Sol || IsMountainReserved || IsCoastWater;
    public bool IsFlagged => State == CellState.Flagged;

    // ─── Danger (pour génération et logique) ──────────────────────────────────
    // Etait « IsDangerous || IsBoss ». Le « || IsBoss » compensait l exclusion du
    // boss par l ancien IsEnemy ; il est devenu inutile.
    public bool CountsAsAdjacentDanger => IsDangerous;

    // ─── XP accordée à la révélation ──────────────────────────────────────────
    //
    // Chantier ④ 4b : les ENNEMIS sont partis d ici. Leurs sept valeurs étaient
    // codées dans ce switch, donc impossibles à régler par asset — et les quatre
    // ennemis de grotte n y figuraient même pas, d où leurs 0 XP de découverte.
    //
    // Les trésors, le piège, la case vide et le chiffre RESTENT : ce ne sont pas des
    // ennemis, ils n ont pas d EnemyData, et leur place est bien ici.
    public int XPValue
    {
        get
        {
            if (IsEmpty) return 1;
            if (IsNumber) return 0; // XP accordée seulement pour les cases vides/ennemis
            if (IsEnemy) return EnemyStats.XpOnReveal(Enemy);   // 4d : Enemy, pas Content
            return Content switch
            {
                CellContent.Treasure_Campfire => 10,
                CellContent.Treasure_Flower => 10,
                CellContent.Treasure_Chest => 15,
                CellContent.Treasure_Fountain => 20,
                CellContent.Treasure_Scroll => 12,
                CellContent.Trap => 3,
                _ => 0
            };
        }
    }

    // ─── Dégâts infligés si révélé ────────────────────────────────────────────
    /// <summary>
    /// Dégâts subis par le héros à la révélation de cette case, en COEURS
    /// (publié comme OnPlayerDamaged.Damage, qui est bien en cœurs).
    ///
    /// Chantier ④ 4b : même déplacement que XPValue — les ennemis passent par
    /// EnemyStats, le piège reste ici.
    /// </summary>
    public int DamageOnReveal
    {
        get
        {
            if (IsEnemy) return EnemyStats.DamageOnRevealHearts(Enemy);   // 4d : Enemy, pas Content
            return Content switch
            {
                CellContent.Trap => 1,
                _ => 0
            };
        }
    }

    // ─── Constructeur ─────────────────────────────────────────────────────────
    public Cell(int x, int y, BiomeType biome = BiomeType.Forest)
    {
        X = x;
        Y = y;
        Biome = biome;
        Content = CellContent.Empty;
        State = CellState.Hidden;
        AdjacentDangerCount = 0;
    }

    // ─── Mutations d'état ─────────────────────────────────────────────────────
    public void Reveal()
    {
        if (State == CellState.Flagged) return; // Ne peut pas révéler une case flaggée
        State = CellState.Revealed;
    }

    public void ForceReveal()
    {
        State = CellState.Revealed; // Révélation forcée (capacité spéciale, fin de partie)
    }

    public void ToggleFlag()
    {
        if (State == CellState.Hidden) State = CellState.Flagged;
        else if (State == CellState.Flagged) State = CellState.Hidden;
    }

    /// <summary>
    /// Repose l etat de cette case tel qu il a ete sauvegarde. RESERVE A LA
    /// SAUVEGARDE (chantier ⑥ 6b).
    ///
    /// ─── POURQUOI UNE METHODE A PART ───
    ///
    /// State a volontairement un setter prive : on ne change l etat d une case que
    /// par Reveal, ForceReveal ou ToggleFlag, qui portent chacun une regle — on ne
    /// revele pas une case drapeautee, par exemple. Une restauration n a pas a
    /// repasser par ces regles : elle REPOSE un etat deja valide, et le faire via
    /// ToggleFlag demanderait de deviner combien de bascules appliquer.
    ///
    /// Ne pas s en servir pour autre chose : contourner les regles ailleurs ferait
    /// exactement le genre de bug que le setter prive evite.
    /// </summary>
    public void RestoreSavedState(CellState state) => State = state;

    public void Reset()
    {
        Content = CellContent.Empty;
        State = CellState.Hidden;
        AdjacentDangerCount = 0;
    }

    // ─── Debug ────────────────────────────────────────────────────────────────
    public override string ToString()
        => $"Cell({X},{Y}) [{Biome}] {Content} | {State} | adj:{AdjacentDangerCount}";
}
