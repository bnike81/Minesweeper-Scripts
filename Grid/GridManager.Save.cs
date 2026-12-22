using UnityEngine;
using System.Collections;
using System.Collections.Generic;

// R7 (A) : sauvegarde du monde extraite de GridManager en classe PARTIELLE.
// Meme classe (GridManager reste l'ISaveable) — zero changement de comportement.
public partial class GridManager
{
    // =========================================================================
    // Sauvegarde du MONDE (chantier 6b)
    // =========================================================================
    //
    // ─── POURQUOI L ETAT ET PAS LA GRAINE ───
    //
    // Voir l en-tete de SaveSystem : 73 tirages aleatoires repartis sur 9 strategies
    // de graine, dont deux non reproductibles. On ecrit donc le contenu REEL des cases.
    //
    // ─── POURQUOI DES TABLEAUX PARALLELES ───
    //
    // Un objet JSON par case donnerait des milliers d accolades et de noms de champs
    // repetes. Sept tableaux a plat, un par propriete, disent la meme chose en
    // beaucoup moins de place. L ordre est toujours x d abord puis y : index = x * height + y.
    //
    // ─── PAS DE TEMPETE D EVENEMENTS, ET POURQUOI ───
    //
    // Cell.Reveal, ForceReveal et ToggleFlag ne publient RIEN : ils posent l etat.
    // Ce sont GridManager.RevealCell et le FloodFill qui publient OnCellsRevealed.
    // Restaurer en ecrivant l etat des cases directement ne declenche donc aucun
    // evenement, et le gel redoute n a pas lieu d etre. On redessine ensuite en UNE
    // fois, par MainGrid.RefreshAllCellViews et FogOfWar.RefreshAll.
    //
    // ─── CE QUE 6b NE FAIT PAS ENCORE ───
    //
    // Seule la grille de SURFACE. Grottes, interieur et arene ont leur propre grille.
    // Les ennemis sont recrees par les vues depuis le contenu des cases, donc a
    // PLEINE VIE : leurs points de vie en cours sont du ressort de la 6c, comme
    // l inventaire et les objets au sol.

    /// <summary>Etat de la grille de surface, tel qu il est ecrit dans le fichier.</summary>
    [System.Serializable]
    public class GridSave
    {
        public int width;
        public int height;
        public int level;

        // Tableaux paralleles, index = x * height + y.
        public int[] content;            // CellContent
        public string[] enemyId;         // identifiant texte, null pour les 11 historiques
        public int[] state;              // CellState
        public int[] adjacent;           // AdjacentDangerCount
        public int[] terrain;            // TerrainType
        public int[] biome;              // BiomeType
        public int[] flags;              // bits : 1 montagne reservee, 2 plateau, 4 eau

        // 6m-2 : le premier clic a-t-il DÉJÀ été fait (dangers placés) ? Indispensable
        // pour la save auto initiale, prise AVANT le premier clic : sans ce champ,
        // _firstClickDone restait à true (hérité de la partie précédente) après un
        // « Continuer », et le clic suivant ne plaçait jamais les dangers → grille
        // corrompue (aucun danger) et héros jamais repositionné.
        public bool firstClickDone;
    }

    public string SaveId => "world.grid";

    /// <summary>10 : le monde, apres le joueur et avant les entites qui vivent dessus.</summary>
    public int RestoreOrder => 10;

    public object CaptureState()
    {
        if (_grid == null) return null;      // rien a dire : grille pas encore generee

        int w = _currentWidth, h = _currentHeight;
        int n = w * h;

        var d = new GridSave
        {
            width = w,
            height = h,
            level = _currentLevel,
            content = new int[n],
            enemyId = new string[n],
            state = new int[n],
            adjacent = new int[n],
            terrain = new int[n],
            biome = new int[n],
            flags = new int[n],
            firstClickDone = _firstClickDone
        };

        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
            {
                var c = _grid[x, y];
                int i = x * h + y;
                if (c == null) continue;

                d.content[i] = (int)c.Content;
                d.enemyId[i] = c.EnemyId;
                d.state[i] = (int)c.State;
                d.adjacent[i] = c.AdjacentDangerCount;
                d.terrain[i] = (int)c.Terrain;
                d.biome[i] = (int)c.Biome;
                d.flags[i] = (c.IsMountainReserved ? 1 : 0)
                           | (c.IsMountainPlateau ? 2 : 0)
                           | (c.IsCoastWater ? 4 : 0);
            }

        return d;
    }

    public void RestoreState(SaveState state)
    {
        if (state.IsEmpty) return;          // pas de grille dans ce fichier : ne rien casser

        var d = state.As<GridSave>();
        if (d.content == null || d.width <= 0 || d.height <= 0)
        {
            Debug.LogWarning("[Save] world.grid : morceau vide ou illisible, grille inchangee.");
            return;
        }

        // La grille doit exister ET avoir la bonne largeur. Le tableau est alloue a la
        // hauteur MAXIMALE, tous niveaux confondus, donc une hauteur sauvegardee plus
        // petite se restaure sans probleme ; une largeur differente, non.
        if (_grid == null)
        {
            Debug.LogError("[Save] world.grid : la grille n existe pas encore. Charger " +
                           "une partie avant que le monde soit genere n est pas encore gere.");
            return;
        }
        if (_grid.GetLength(0) != d.width || _grid.GetLength(1) < d.height)
        {
            Debug.LogError($"[Save] world.grid : taille incompatible. Sauvegarde " +
                           $"{d.width}x{d.height}, grille {_grid.GetLength(0)}x" +
                           $"{_grid.GetLength(1)}. Chargement du monde abandonne.");
            return;
        }

        // Aiguillage selon le TYPE de save. firstClickDone est le discriminant fiable :
        //  - autosave initiale : ecrite AVANT le 1er clic -> false -> « recommencer »
        //  - save manuelle / repos : ecrite APRES avoir joue -> true -> « reprendre »
        // (Pas de champ saveKind : CaptureState ne connait pas le declencheur de la
        //  sauvegarde, alors que firstClickDone le reflete fidelement.)
        if (d.firstClickDone) RestoreManualSave(d);
        else RestoreInitialAutosave(d);
    }

    /// <summary>
    /// « Reprendre » — save de progression (repos / F5). La grille est reconstruite telle
    /// qu'elle a ete sauvee (toutes les revelations) ; le heros reprend a sa position
    /// (via son propre RestoreState, hasAppeared=true).
    /// </summary>
    private void RestoreManualSave(GridSave d) => RebuildGridFromSave(d);

    /// <summary>
    /// « Recommencer » — autosave initiale vierge (prise avant le 1er clic, apres un game
    /// over). La grille est reconstruite vierge (le chunk initial n'a ni revelation ni
    /// dangers) ; le heros reste non apparu et surgit au 1er clic (hasAppeared=false).
    /// </summary>
    private void RestoreInitialAutosave(GridSave d) => RebuildGridFromSave(d);

    /// <summary>
    /// Socle commun : reconstruit la grille PROPREMENT sur le chemin canonique (teardown
    /// complet + re-spawn SYNCHRONE, comme GenerateGrid), au lieu d'ecrire PAR-DESSUS la
    /// grille persistante — ce « par-dessus » laissait des vues et des revelations stale
    /// au-dessus de la zone sauvee (le « Continuer » ne regenere pas la grille). Au-dessus
    /// de d.height : rien (vierge) ; ExtendGrid genere a la montee.
    /// </summary>
    private void RebuildGridFromSave(GridSave d)
    {
        _currentWidth = d.width;
        _currentHeight = d.height;
        _currentLevel = d.level > 0 ? d.level : 1;
        _firstClickDone = d.firstClickDone;

        // 1. Teardown des vues (reset complet ; _cellViews realloue par StartSpawning).
        MainGrid.Instance?.ClearVisuals();

        // 2. Despawn IMMEDIAT de tous les ennemis existants (partie precedente). Destroy
        //    etant differe par Unity, sans DespawnNow ils resteraient dans EnemyInstance.All
        //    et les vues sauteraient leur re-creation. DespawnNow les retire de All tout de
        //    suite ET detruit le GO ; les vues recreent les ennemis depuis le contenu des
        //    cases revelees (a pleine vie ; PV courants = ressort de la 6c). Remplace
        //    l'ancien ReconcileEnemies.
        var enemies = EnemyInstance.All;
        for (int i = enemies.Count - 1; i >= 0; i--)
            enemies[i]?.DespawnNow();

        // 3. Pieges et divers spawnes directement par GridManager.
        for (int i = transform.childCount - 1; i >= 0; i--)
            Destroy(transform.GetChild(i).gameObject);

        ClearReservedZones();

        // 4. Remplir les cellules de la zone sauvee (cellules NEUVES). On ne touche PAS
        //    _grid au-dessus de d.height (inerte, reecrit par ExtendGrid a la montee —
        //    ne jamais reset jusqu'au max, c'etait la cause d'un IndexOutOfRange).
        for (int x = 0; x < d.width; x++)
            for (int y = 0; y < d.height; y++)
            {
                int i = x * d.height + y;
                var c = new Cell(x, y, BiomeType.Forest);
                _grid[x, y] = c;

                c.Content = (CellContent)d.content[i];      // AVANT EnemyId (cf. Cell.Content)
                c.EnemyId = d.enemyId != null && i < d.enemyId.Length ? d.enemyId[i] : null;
                c.RestoreSavedState((CellState)d.state[i]);
                c.AdjacentDangerCount = d.adjacent != null ? d.adjacent[i] : 0;
                if (d.terrain != null) c.Terrain = (TerrainType)d.terrain[i];
                if (d.biome != null) c.Biome = (BiomeType)d.biome[i];

                int f = d.flags != null ? d.flags[i] : 0;
                c.IsMountainReserved = (f & 1) != 0;
                c.IsMountainPlateau = (f & 2) != 0;
                c.IsCoastWater = (f & 4) != 0;
            }

        // 4-bis. Signaler la restauration aux generateurs de biome (cote, montagne) AVANT
        //        les evenements de (re)generation. Leur flag persistant _generated n'est
        //        remis a zero que par OnRunStarted, qui ne se declenche PAS au « Continuer ».
        //        Le reset DOIT precéder OnGridGenerated (publie par StartSpawning ci-dessous) :
        //        la cote du chunk initial est spawnAtLevel==0, donc regeneree par
        //        OnGridGenerated — si _generated etait encore bloque a true a ce moment, elle
        //        ne se regenererait jamais (cote initiale perdue). Pour les niveaux
        //        superieurs, la regeneration passe par OnGridExtended (a la montee / au
        //        rattrapage), posterieur a ce reset. Jamais publie en partie fraiche.
        EventBus.Publish(new OnWorldRestored());

        // 5. Permettre aux spawners de zones de reserver (comme GenerateGrid).
        EventBus.Publish(new OnGridDataReady { Width = d.width, Height = d.height });

        // 6. Re-spawn SYNCHRONE des vues [0,d.height). StartSpawning publie OnGridGenerated
        //    en fin -> fog, decor (montagne/plage/cote) et ennemis (via les vues des cases
        //    revelees) se reconstruisent par leurs abonnements habituels. Au-dessus de
        //    d.height : aucune vue (vierge).
        MainGrid.Instance?.StartSpawning(0, d.height, true, _currentLevel);

        // 7. Objets de monde (maisons, campements, fermes) : relus dans les deux sens.
        int resynced = WorldObject.ResyncAll();

        // 8. Reproduire ce qu'OnRunStarted garantit en nouvelle partie — le « Continuer »
        //    ne le declenche PAS, et GridManager est persistant d'une partie a l'autre.
        //
        //    a) Lever le verrou d'extension. Si la partie morte avait grimpe (extension via
        //       ExtendGridSequence) et est morte pendant/juste apres, _isExtending est reste
        //       bloque a true -> le prochain OnLevelUp ferait « if (_isExtending) yield break »
        //       et n'etendrait JAMAIS la grille (coince au chunk courant). C'est precisement
        //       le cas « mort sur des chunks deja deployes par l'XP ».
        _isExtending = false;

        //    b) Rendre la grille FIDELE au niveau XP atteint. PlayerStats (RestoreOrder 0)
        //       est deja restaure. Si le joueur est au-dessus du niveau de grille, deployer
        //       les chunks manquants d'un coup (ExtendGridSequence les etale niveau par
        //       niveau). Au continue initial : PlayerStats niveau 1 -> aucun deploiement ;
        //       puis chaque montee publie OnLevelUp qui etend normalement.
        var ps = PlayerStats.Instance;
        if (ps != null && ps.CurrentLevel > _currentLevel)
            StartCoroutine(ExtendGridSequence(_currentLevel + 1, ps.CurrentLevel));

        Debug.Log($"[Save] world.grid reconstruit : {d.width}x{d.height}, niveau {_currentLevel}, " +
                  $"firstClick={_firstClickDone}, {resynced} objet(s) de monde realigne(s).");
    }

}
