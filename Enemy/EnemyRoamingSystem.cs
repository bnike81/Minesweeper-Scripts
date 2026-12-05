using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// EnemyRoamingSystem — Systeme de ronde ennemie.
///
/// Les ennemis sur cases NON revelees se deplacent periodiquement
/// vers une case adjacente non revelee, simulant une patrouille invisible.
///
/// REGLES :
///   - Mode libre  : cycle tous les 3-5 clics de revelation du heros
///   - Mode combat : cycle tous les 7-10 tours de combat
///   - 15% des ennemis eligibles sont selectionnes aleatoirement par cycle
///   - Deplacement d'UNE case adjacente non revelee, sans chevauchement
///   - Animation shake feuillage sur la case de DEPART (foret/plage uniquement)
///   - Grotte : ronde active mais AUCUN feedback visuel
///   - Exclusion : buissons, cases frontieres foret/plage
///   - Ours : zone 2x2 shake special (3 hauteurs x 2 colonnes)
///
/// SETUP :
///   1. Creer un GameObject vide "EnemyRoamingSystem" dans la scene Core
///   2. Ajouter ce script
///   3. Assigner les 12 arrays de sprites shake dans l'Inspector
///
/// DEPENDANCES (patches a appliquer) :
///   - IGridContext.MoveEnemyOnGrid(fromX, fromY, toX, toY) — Option B, sur la grille ACTIVE
///   - ITreeLayer.TreeLayerRenderer { get; } — propriete exposee
///   - ForestCellView / BeachCellView : implementer TreeLayerRenderer
/// </summary>
public class EnemyRoamingSystem : MonoBehaviour
{
    // ─── Singleton ────────────────────────────────────────────────────────────
    public static EnemyRoamingSystem Instance { get; private set; }

    // ─── Inspector — Seuils ───────────────────────────────────────────────────

    [Header("=== Seuils de ronde ===")]
    [Tooltip("Actions min/max en mode libre avant un cycle de ronde")]
    [SerializeField] private int _freeMinActions = 3;
    [SerializeField] private int _freeMaxActions = 5;

    [Tooltip("Actions min/max en mode combat avant un cycle de ronde")]
    [SerializeField] private int _combatMinActions = 7;
    [SerializeField] private int _combatMaxActions = 10;

    [Header("=== Pourcentage de ronde ===")]
    [Tooltip("Pourcentage d'ennemis eligibles qui font leur ronde par cycle")]
    [SerializeField, Range(0.05f, 0.5f)] private float _roamPercent = 0.15f;

    // ─── Inspector — Shake Arbre Foret (2 sprites par array) ──────────────────

    [Header("=== Shake Arbre Foret ===")]
    [Tooltip("Tronc secoue (depart en bas de foret, case revelee en-dessous)")]
    [SerializeField] private Sprite[] _forestShakeTronc;

    [Tooltip("Cime secouee (depart en haut de foret, case revelee au-dessus)")]
    [SerializeField] private Sprite[] _forestShakeCime;

    [Tooltip("Canope bas : couche avant (cime) secoue, tronc arriere stable")]
    [SerializeField] private Sprite[] _forestShakeCanopeBas;

    [Tooltip("Canope haut : les deux couches secouent (cime devant + tronc derriere)")]
    [SerializeField] private Sprite[] _forestShakeCanopeHaut;

    [Tooltip("Canope ensemble : tout secoue — utilise pour zone ours 2x2")]
    [SerializeField] private Sprite[] _forestShakeCanopeEnsemble;

    [Tooltip("Buisson foret : secoue isole (1 case) — cible de tir arc")]
    [SerializeField] private Sprite[] _forestShakeBuisson;

    // ─── Inspector — Shake Palmier Plage (2 sprites par array) ────────────────

    [Header("=== Shake Palmier Plage ===")]
    [SerializeField] private Sprite[] _palmShakeTronc;
    [SerializeField] private Sprite[] _palmShakeCime;
    [SerializeField] private Sprite[] _palmShakeCanopeBas;
    [SerializeField] private Sprite[] _palmShakeCanopeHaut;
    [SerializeField] private Sprite[] _palmShakeCanopeEnsemble;

    [Tooltip("Buisson plage : secoue isole (1 case) — cible de tir arc")]
    [SerializeField] private Sprite[] _palmShakeBuisson;

    // ─── Inspector — Timing animation ─────────────────────────────────────────

    [Header("=== Animation ===")]
    [Tooltip("Duree par frame de l'animation shake (secondes)")]
    [SerializeField] private float _shakeFrameTime = 0.12f;

    [Tooltip("Nombre d'oscillations (1 oscillation = frame1 puis frame2)")]
    [SerializeField] private int _shakeOscillations = 2;

    [Header("=== Vagues de ronde ===")]
    [Tooltip("Nombre de vagues par cycle de ronde (les ennemis sont repartis en lots)")]
    [SerializeField, Range(2, 8)] private int _waveCount = 5;

    [Tooltip("Delai minimum entre deux vagues (secondes)")]
    [SerializeField] private float _waveDelayMin = 1f;

    [Tooltip("Delai maximum entre deux vagues (secondes)")]
    [SerializeField] private float _waveDelayMax = 3f;

    [Header("=== Debug ===")]
    [SerializeField] private bool _enableDebugLogs = false;

    // ─── Enum interne — type de shake ─────────────────────────────────────────

    private enum ShakeType
    {
        Tronc,            // Case de depart = bas de foret (Trunk)
        Cime,             // Case de depart = haut de foret (Cime)
        CanopeBas,        // Case au-dessus du depart : seule la couche avant secoue
        CanopeHaut,       // Case du depart ou en-dessous : les deux couches secouent
        CanopeEnsemble,   // Zone ours : tout secoue (les deux couches pleinement)
        Buisson           // Buisson isole (1 case, pas de propagation) — tir arc
    }

    // ─── Etat interne ─────────────────────────────────────────────────────────

    private int _actionCounter = 0;
    private int _currentThreshold;
    private int _lastActionFrame = -1; // debounce : 1 clic = 1 action
    private bool _isRoamingInProgress = false; // verrou anti-concurrence des vagues

    // Cooldown : position → cycles restants avant re-eligibilite
    private readonly Dictionary<(int x, int y), int> _roamCooldowns = new();

    [Header("=== Cooldown ronde ===")]
    [Tooltip("Nombre de cycles de ronde qu'un ennemi doit attendre avant de refaire une ronde")]
    [SerializeField] private int _roamCooldownCycles = 2;

    private static readonly (int dx, int dy)[] Directions =
    {
        (-1, -1), (0, -1), (1, -1),
        (-1,  0),          (1,  0),
        (-1,  1), (0,  1), (1,  1)
    };

    // Buffers reutilisables
    private readonly List<(int x, int y, CellContent content)> _eligibleBuffer = new(32);
    private readonly List<(int dx, int dy)> _validDirsBuffer = new List<(int, int)>(8);

    // =========================================================================
    // UNITY LIFECYCLE
    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnCellsRevealed>(OnCellsRevealed);
        EventBus.Subscribe<OnHeroActionComplete>(OnHeroAction);
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnCellsRevealed>(OnCellsRevealed);
        EventBus.Unsubscribe<OnHeroActionComplete>(OnHeroAction);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
    }

    private void OnRunStarted(OnRunStarted _)
    {
        _actionCounter = 0;
        _lastActionFrame = -1;
        _isRoamingInProgress = false;
        _roamCooldowns.Clear();
        StopAllCoroutines(); // arreter les vagues en cours si nouvelle partie
        RollThreshold();
    }

    // =========================================================================
    // COMPTAGE DES ACTIONS
    // =========================================================================

    /// <summary>
    /// Appelee par le TurnManager a la fin de chaque tour ennemi en combat.
    /// Compte comme une action pour le systeme de ronde.
    /// </summary>
    public void NotifyCombatTurnComplete()
    {
        IncrementAction();
    }

    /// <summary>
    /// Appelee quand le heros effectue une action validee (clic → deplacement,
    /// revelation, collecte, interaction).
    ///
    /// HORLOGE UNIFIEE (chantier ③, sous-etape 3a) : on ecoute desormais
    /// OnHeroActionComplete — l action TERMINEE — et non plus
    /// OnHeroActionPerformed, qui est publie au CLIC. Les ennemis caches partaient
    /// donc en ronde pendant que le heros marchait encore. Ils bougent maintenant
    /// une fois son action finie, sur la meme horloge que les statuts et les effets
    /// deposables : une seule regle de tour dans tout le jeu.
    ///
    /// L ETALEMENT EST PRESERVE : il ne depend pas de cet evenement. Il vient des
    /// vagues internes (_waveCount lots, delai aleatoire _waveDelayMin a
    /// _waveDelayMax entre chaque) et des cooldowns par case (_roamCooldowns). Cet
    /// evenement ne fait que LANCER le cycle ; la dispersion naturelle, elle, reste
    /// entierement dans ExecuteRoamingWaves.
    /// </summary>
    private void OnHeroAction(OnHeroActionComplete _)
    {
        // En combat, seul NotifyCombatTurnComplete compte
        if (TurnManager.Instance != null && TurnManager.Instance.IsActive)
            return;

        // 1 clic = 1 action : ignorer les doublons du meme frame
        if (Time.frameCount == _lastActionFrame) return;
        _lastActionFrame = Time.frameCount;

        IncrementAction();
    }

    /// <summary>
    /// OnCellsRevealed sert de filet de securite : si OnHeroActionPerformed
    /// n'a pas ete publie (ex: revelation declenchee par un autre systeme),
    /// on compte quand meme l'action.
    /// </summary>
    private void OnCellsRevealed(OnCellsRevealed evt)
    {
        if (evt.IsSummary) return;

        // En combat, seul NotifyCombatTurnComplete compte
        if (TurnManager.Instance != null && TurnManager.Instance.IsActive)
            return;

        // Si deja compte par OnHeroAction dans ce frame, ignorer
        if (Time.frameCount == _lastActionFrame) return;
        _lastActionFrame = Time.frameCount;

        IncrementAction();
    }

    private void IncrementAction()
    {
        _actionCounter++;

        if (_enableDebugLogs)
            Log($"Action {_actionCounter}/{_currentThreshold}");

        if (_actionCounter >= _currentThreshold)
        {
            _actionCounter = 0;
            ExecuteRoamingCycle();
            RollThreshold();
        }
    }

    private void RollThreshold()
    {
        bool inCombat = TurnManager.Instance != null && TurnManager.Instance.IsActive;
        int min = inCombat ? _combatMinActions : _freeMinActions;
        int max = inCombat ? _combatMaxActions : _freeMaxActions;
        _currentThreshold = Random.Range(min, max + 1);

        if (_enableDebugLogs)
            Log($"Nouveau seuil : {_currentThreshold} (combat={inCombat})");
    }

    // =========================================================================
    // CYCLE DE RONDE
    // =========================================================================

    private void ExecuteRoamingCycle()
    {
        // Empecher un nouveau cycle tant que le precedent n'est pas termine
        if (_isRoamingInProgress)
        {
            if (_enableDebugLogs) Log("Cycle ignore — vagues precedentes en cours");
            return;
        }

        // Grille ACTIVE, et non plus GridManager en dur (chantier ②, phase 2b).
        //
        // Avant, le cycle de ronde lisait toujours la grille de SURFACE : pendant
        // que le héros explorait une grotte, les rondes déplaçaient des ennemis
        // cachés de la carte d aventure. Silencieux, mais ça remaniait la surface
        // dans le dos du joueur. Le reste de ce système utilisait déjà
        // ActiveGrid.Current (lignes 473 et 613) — seul le cœur ne suivait pas.
        var gm = ActiveGrid.Current;
        if (gm == null) return;

        int w = gm.Width;
        int h = gm.Height;

        // 0. Tick des cooldowns : decrementer puis retirer les expires
        TickCooldowns();

        // 1. Parcourir TOUTE la grille pour trouver les ennemis caches
        //    (les ennemis non reveles n'ont pas d'EnemyInstance)
        _eligibleBuffer.Clear();

        int totalHidden = 0;
        int buissonCount = 0;
        int frontierCount = 0;
        int cooldownCount = 0;
        int noAdjacentCount = 0;

        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
            {
                var cell = gm.GetCell(x, y);
                if (cell == null) continue;
                if (cell.IsRevealed) continue;
                if (!cell.IsEnemy && !cell.IsBoss) continue;

                totalHidden++;

                // Exclusion : buissons (case isolee entre revelees)
                if (IsBuisson(gm, x, y)) { buissonCount++; continue; }

                // Exclusion : cases frontieres foret/plage
                if (IsFrontierCell(gm, x, y)) { frontierCount++; continue; }

                // Exclusion : cooldown (a deja fait sa ronde recemment)
                if (_roamCooldowns.ContainsKey((x, y))) { cooldownCount++; continue; }

                // Verifier qu'il y a au moins une case adjacente valide
                if (HasValidAdjacentCell(gm, x, y))
                    _eligibleBuffer.Add((x, y, cell.Content));
                else
                    noAdjacentCount++;
            }
        }

        if (_enableDebugLogs)
            Log($"Diagnostic : cachés={totalHidden}, buissons={buissonCount}, " +
                $"frontière={frontierCount}, cooldown={cooldownCount}, " +
                $"pas_adj={noAdjacentCount}, éligibles={_eligibleBuffer.Count}");

        if (_eligibleBuffer.Count == 0)
        {
            if (_enableDebugLogs) Log("Aucun ennemi eligible pour la ronde");
            return;
        }

        // 2. Selectionner 15% (minimum 1) avec DISPERSION spatiale
        int count = Mathf.Max(1, Mathf.RoundToInt(_eligibleBuffer.Count * _roamPercent));
        var selected = SelectDispersed(_eligibleBuffer, count);

        if (_enableDebugLogs)
            Log($"Ronde : {selected.Count}/{_eligibleBuffer.Count} ennemis selectionnes (disperses)");

        // 3. Repartir en vagues et lancer la coroutine echelonnee
        //    Copier la selection car le buffer sera reutilise
        var snapshot = new List<(int x, int y, CellContent content)>(selected);
        _isRoamingInProgress = true;
        StartCoroutine(ExecuteRoamingWaves(snapshot, gm));
    }

    /// <summary>
    /// Execute la ronde en plusieurs vagues decalees dans le temps.
    /// Chaque vague deplace un lot d'ennemis disperses, avec un delai
    /// aleatoire de 1 a 3 secondes entre chaque vague.
    /// </summary>
    private IEnumerator ExecuteRoamingWaves(
        List<(int x, int y, CellContent content)> enemies, IGridContext gm)
    {
        if (enemies.Count == 0) yield break;

        // Repartir les ennemis en vagues (min 1 ennemi par vague)
        int waves = Mathf.Min(_waveCount, enemies.Count);
        int baseSize = enemies.Count / waves;
        int remainder = enemies.Count % waves;

        int index = 0;
        for (int w = 0; w < waves; w++)
        {
            // Les premieres 'remainder' vagues prennent un ennemi de plus
            int waveSize = baseSize + (w < remainder ? 1 : 0);

            if (_enableDebugLogs)
                Log($"Vague {w + 1}/{waves} : {waveSize} ennemis");

            for (int i = 0; i < waveSize && index < enemies.Count; i++, index++)
            {
                var (ex, ey, content) = enemies[index];
                // Verifier que l'ennemi est toujours la (pas revele entre-temps)
                var cell = gm.GetCell(ex, ey);
                if (cell != null && !cell.IsRevealed && (cell.IsEnemy || cell.IsBoss))
                    MoveHiddenEnemy(ex, ey, content, gm);
            }

            // Delai aleatoire avant la prochaine vague (sauf apres la derniere)
            if (w < waves - 1)
            {
                float delay = Random.Range(_waveDelayMin, _waveDelayMax);
                yield return new WaitForSeconds(delay);
            }
        }

        _isRoamingInProgress = false;

        if (_enableDebugLogs)
            Log("Toutes les vagues de ronde terminees");
    }

    // =========================================================================
    // DEPLACEMENT D'UN ENNEMI
    // =========================================================================

    /// <summary>
    /// Deplace un ennemi CACHE (pas d'EnemyInstance, juste CellContent dans la grille).
    /// Swap le contenu via la grille active (IGridContext), puis lance l'animation shake.
    /// </summary>
    private void MoveHiddenEnemy(int oldX, int oldY, CellContent content, IGridContext gm)
    {
        // Trouver les cases adjacentes valides
        _validDirsBuffer.Clear();
        int w = gm.Width;
        int h = gm.Height;

        foreach (var (dx, dy) in Directions)
        {
            int nx = oldX + dx;
            int ny = oldY + dy;

            if (!MinesweeperLogic.IsInBounds(nx, ny, w, h)) continue;

            var targetCell = gm.GetCell(nx, ny);
            if (targetCell == null) continue;

            // La case cible doit etre : non revelee, vide
            if (targetCell.IsRevealed) continue;
            if (targetCell.IsEnemy || targetCell.IsBoss
                || targetCell.IsTrap || targetCell.IsTreasure) continue;
            if (targetCell.IsMountainReserved) continue;

            _validDirsBuffer.Add((dx, dy));
        }

        if (_validDirsBuffer.Count == 0) return;

        // Choisir une direction aleatoire
        var chosen = _validDirsBuffer[Random.Range(0, _validDirsBuffer.Count)];
        int newX = oldX + chosen.dx;
        int newY = oldY + chosen.dy;

        // ── 6g2 : l objet d abord, la donnee ensuite ──
        //
        // L ordre etait inverse : la grille bougeait, PUIS on cherchait l ennemi a
        // ses anciennes coordonnees pour le suivre. Entre les deux, la case
        // d arrivee portait un ennemi que personne ne reclamait — et si elle etait
        // revelee, son rafraichissement y creait un clone. La fenetre ne s ouvrait
        // presque jamais ici, parce qu une ronde mene le plus souvent sur une case
        // encore cachee, mais elle etait la. Le combat, lui, se joue entre cases
        // revelees : c est la qu elle a fini par se voir.
        //
        // On cherche donc l ennemi AVANT de toucher la grille, et MoveOnGrid fait
        // les deux dans le bon ordre.
        // 6h1 : la ronde travaille sur la grille ACTIVE, donc sa couche est la bonne.
        var ei = EnemyInstance.AliveAt(oldX, oldY, ActiveGrid.Layer);

        if (ei != null)
        {
            ei.MoveOnGrid(gm, newX, newY);
        }
        else
        {
            // Ennemi encore CACHE : aucun objet a deplacer, seule la donnee bouge.
            gm.MoveEnemyOnGrid(oldX, oldY, newX, newY);
        }

        // Enregistrer le cooldown sur la NOUVELLE position
        _roamCooldowns[(newX, newY)] = _roamCooldownCycles;

        // ── Animation shake feuillage sur la case de DEPART ──
        bool isBear = (content == CellContent.Enemy_Bear);
        TriggerFoliageShake(oldX, oldY, isBear, gm);

        if (_enableDebugLogs)
            Log($"{content} deplace ({oldX},{oldY}) -> ({newX},{newY})");
    }

    /// <summary>
    /// Cherche un EnemyInstance a une position donnee (pour les rares cas
    /// ou un ennemi revele serait eligible — par securite).
    /// </summary>
    // FindEnemyInstanceAt a ete SUPPRIMEE en 6g2 : c etait la quatrieme copie du
    // balayage « un ennemi vivant est-il sur cette case ? », et la seule qui
    // ignorait les ennemis depeuples. La question a maintenant un seul endroit,
    // EnemyInstance.AliveAt — meme principe qu EnemyStats au chantier ④.

    // =========================================================================
    // SHAKE — POINT D'ENTREE PUBLIC (tir d'arc)
    // =========================================================================

    /// <summary>
    /// Declenche un shake sur une case CIBLEE (ex: fleche d'arc sur un arbre cache).
    /// Reutilise exactement la logique de ronde (meme mapping tronc/cime/canope/buisson,
    /// memes exclusions), SANS deplacement ni revelation. Retourne true si un shake a
    /// ete declenche. Buisson inclus (le roaming les exclut, l'arc peut les shaker).
    /// </summary>
    public bool ShakeHiddenCell(int x, int y)
    {
        // Grille ACTIVE : aventure = GridManager, arene = ArenaGrid (via IGridContext).
        var grid = ActiveGrid.Current;
        if (grid == null) return false;
        if (!grid.IsInBounds(x, y)) return false;

        var cell = grid.GetCell(x, y);
        if (cell == null || cell.IsRevealed) return false;

        // Memes exclusions visuelles que la ronde
        if (CaveManager.Instance != null && CaveManager.Instance.IsInCave) return false;
        BiomeType biome = cell.Biome;
        if (biome != BiomeType.Forest && biome != BiomeType.Beach) return false;
        if (IsFrontierCell(grid, x, y)) return false;

        TriggerStandardShake(x, y, grid);
        return true;
    }

    // =========================================================================
    // SHAKE FEUILLAGE — DISPATCH
    // =========================================================================

    /// <summary>
    /// Point d'entree du shake. Determine si on joue un shake standard
    /// (2 cases) ou un shake ours (3 hauteurs x 2 colonnes).
    /// Aucun visuel en grotte.
    /// </summary>
    private void TriggerFoliageShake(int departX, int departY, bool isBear, IGridContext gm)
    {
        // Pas d'animation en grotte
        if (CaveManager.Instance != null && CaveManager.Instance.IsInCave)
            return;

        var departCell = gm.GetCell(departX, departY);
        if (departCell == null) return;

        BiomeType biome = departCell.Biome;
        if (biome != BiomeType.Forest && biome != BiomeType.Beach)
            return;

        if (isBear)
            TriggerBearShake(departX, departY, gm);
        else
            TriggerStandardShake(departX, departY, gm);
    }

    // =========================================================================
    // SHAKE STANDARD — 2 cases affectees
    // =========================================================================

    /// <summary>
    /// Shake standard (loup, bandit, etc.) : 2 cases affectees.
    ///
    /// Selon le TreeLayerType de la case de depart (2e case = sprite de SON type) :
    ///   Trunk  (bas de foret)  : y0 = Tronc ; y+1 = Cime si cime exposee sinon CanopeBas
    ///   Cime   (haut de foret) : y0 = Cime  ; y-1 = Tronc si tronc expose sinon CanopeHaut
    ///   Canopy (milieu foret)  : y0 = CanopeBas ; y-1 = Tronc si tronc expose sinon CanopeHaut
    ///   Buisson                : y0 = Buisson (1 case)
    /// </summary>
    private void TriggerStandardShake(int x, int y, IGridContext grid)
    {
        var layerType = ComputeTreeLayerType(grid, x, y);

        switch (layerType)
        {
            case ForestCellView.TreeLayerType.Trunk:
                // Tronc expose (revele dessous) : y0 = Tronc.
                // y+1 (la cime de cet arbre) prend le sprite de SON type :
                // Cime si cime exposee, sinon CanopeBas.
                PlayShakeOnCell(x, y, ShakeType.Tronc);
                PlayShakeOnCell(x, y + 1, UpperPropagationType(grid, x, y + 1));
                break;

            case ForestCellView.TreeLayerType.Cime:
                // Cime exposee (revele dessus) : y0 = Cime.
                // y-1 (le tronc de cet arbre) prend le sprite de SON type :
                // Tronc si tronc expose, sinon CanopeHaut.
                PlayShakeOnCell(x, y, ShakeType.Cime);
                PlayShakeOnCell(x, y - 1, LowerPropagationType(grid, x, y - 1));
                break;

            case ForestCellView.TreeLayerType.Canopy:
                // Milieu de foret : la case qui shake prend CanopeBas (couche
                // avant) ; celle EN-DESSOUS (y-1) prend le sprite de son type :
                // Tronc si tronc expose, sinon CanopeHaut.
                PlayShakeOnCell(x, y, ShakeType.CanopeBas);
                PlayShakeOnCell(x, y - 1, LowerPropagationType(grid, x, y - 1));
                break;

            case ForestCellView.TreeLayerType.Buisson:
                // Buisson isole : 1 seule case, pas de propagation.
                PlayShakeOnCell(x, y, ShakeType.Buisson);
                break;
        }
    }

    // =========================================================================
    // SHAKE OURS — zone 2x2, 3 hauteurs x 2 colonnes
    // =========================================================================

    /// <summary>
    /// Shake ours (Enemy_Bear) : zone 2x2 → 3 rangees de hauteur x 2 colonnes.
    ///   y+1 = canope bas   (les deux colonnes)
    ///   y0  = canope ensemble (les deux colonnes)
    ///   y-1 = canope haut  (les deux colonnes)
    /// Colonne 2 : x+1 si valide, sinon x-1.
    /// </summary>
    private void TriggerBearShake(int x, int y, IGridContext grid)
    {
        // Choisir la deuxieme colonne
        int x2;
        if (MinesweeperLogic.IsInBounds(x + 1, y, grid.Width, grid.Height))
            x2 = x + 1;
        else if (MinesweeperLogic.IsInBounds(x - 1, y, grid.Width, grid.Height))
            x2 = x - 1;
        else
            x2 = x; // Fallback : une seule colonne

        int[] columns = (x2 != x) ? new[] { x, x2 } : new[] { x };

        foreach (int col in columns)
        {
            PlayShakeOnCell(col, y + 1, ShakeType.CanopeBas);
            PlayShakeOnCell(col, y, ShakeType.CanopeEnsemble);
            PlayShakeOnCell(col, y - 1, ShakeType.CanopeHaut);
        }
    }

    // =========================================================================
    // SHAKE — ANIMATION SUR UNE CELLULE
    // =========================================================================

    /// <summary>
    /// Joue l'animation shake sur une cellule specifique.
    /// Accede au TreeLayerRenderer via ITreeLayer pour swapper les sprites.
    /// Determine le biome de la cellule elle-meme (pas celui du depart).
    /// </summary>
    private void PlayShakeOnCell(int x, int y, ShakeType shakeType)
    {
        // Grille ACTIVE (aventure = GridManager, arene = ArenaGrid) + couche-arbre
        // fournie par MainGrid (aventure) ou StageVisuals (arene). Unifie les deux modes.
        var grid = ActiveGrid.Current;
        if (grid == null) return;

        // Verifier les bornes
        if (!grid.IsInBounds(x, y)) return;

        // Verifier que la cellule est cachee
        var cell = grid.GetCell(x, y);
        if (cell == null || cell.IsRevealed) return;

        // Biome de CETTE cellule (peut etre different du depart pour l'ours)
        BiomeType cellBiome = cell.Biome;
        if (cellBiome != BiomeType.Forest && cellBiome != BiomeType.Beach)
            return;

        // Couche-arbre via le fournisseur de la grille active (MainGrid ou StageVisuals)
        var treeLayer = ResolveTreeLayer(x, y);
        if (treeLayer == null) return;

        var renderer = treeLayer.TreeLayerRenderer;
        if (renderer == null || !renderer.enabled) return;

        // Chaque case shake selon SON PROPRE type rendu. Trunk/Cime/Buisson sont
        // non-ambigus → ils PRIMENT sur le type demande par l'appelant (shake standard
        // OU ours). Seules les cases Canopy honorent le type canope demande
        // (CanopeBas/CanopeHaut/CanopeEnsemble) : la couche qui bouge depend de l'arbre
        // qui shake, direction connue seulement de l'appelant.
        ShakeType effectiveType = shakeType;
        switch (ComputeTreeLayerType(grid, x, y))
        {
            case ForestCellView.TreeLayerType.Trunk: effectiveType = ShakeType.Tronc; break;
            case ForestCellView.TreeLayerType.Cime: effectiveType = ShakeType.Cime; break;
            case ForestCellView.TreeLayerType.Buisson: effectiveType = ShakeType.Buisson; break;
                // Canopy : on conserve le type canope demande par l'appelant.
        }

        // Obtenir les 2 sprites de shake correspondants
        Sprite[] shakeSprites = GetShakeSprites(cellBiome, effectiveType);
        if (shakeSprites == null || shakeSprites.Length < 2) return;

        StartCoroutine(PlayShakeCoroutine(renderer, shakeSprites));
    }

    // Couche-arbre d'une case sur la grille ACTIVE :
    //   arene  -> StageVisuals (vues ForestCellView/BeachCellView du stage)
    //   sinon  -> MainGrid (vues de l'aventure)
    private static ITreeLayer ResolveTreeLayer(int x, int y)
    {
        if (ActiveGrid.Layer == GridLayer.Arena)
            return StageVisuals.Instance != null ? StageVisuals.Instance.GetTreeLayerAt(x, y) : null;
        var mg = MainGrid.Instance;
        return mg != null ? mg.GetCellView(x, y) as ITreeLayer : null;
    }

    /// <summary>
    /// Coroutine : oscille entre 2 sprites shake puis restaure l'original.
    /// Toutes les cellules affectees secouent en parallele (coroutines simultanees).
    /// </summary>
    private IEnumerator PlayShakeCoroutine(SpriteRenderer renderer, Sprite[] shakeSprites)
    {
        if (renderer == null) yield break;

        // Sauvegarder le sprite d'origine pour restauration
        Sprite originalSprite = renderer.sprite;

        // Oscillations : frame1 → frame2 → frame1 → frame2 → ...
        for (int i = 0; i < _shakeOscillations; i++)
        {
            if (renderer == null) yield break;
            renderer.sprite = shakeSprites[0];
            yield return new WaitForSeconds(_shakeFrameTime);

            if (renderer == null) yield break;
            renderer.sprite = shakeSprites[1];
            yield return new WaitForSeconds(_shakeFrameTime);
        }

        // Restaurer le sprite original
        if (renderer != null)
            renderer.sprite = originalSprite;
    }

    // ─── Selection des sprites shake par biome + type ─────────────────────────

    private Sprite[] GetShakeSprites(BiomeType biome, ShakeType type)
    {
        if (biome == BiomeType.Forest)
        {
            return type switch
            {
                ShakeType.Tronc => _forestShakeTronc,
                ShakeType.Cime => _forestShakeCime,
                ShakeType.CanopeBas => _forestShakeCanopeBas,
                ShakeType.CanopeHaut => _forestShakeCanopeHaut,
                ShakeType.CanopeEnsemble => _forestShakeCanopeEnsemble,
                ShakeType.Buisson => _forestShakeBuisson,
                _ => null
            };
        }

        if (biome == BiomeType.Beach)
        {
            return type switch
            {
                ShakeType.Tronc => _palmShakeTronc,
                ShakeType.Cime => _palmShakeCime,
                ShakeType.CanopeBas => _palmShakeCanopeBas,
                ShakeType.CanopeHaut => _palmShakeCanopeHaut,
                ShakeType.CanopeEnsemble => _palmShakeCanopeEnsemble,
                ShakeType.Buisson => _palmShakeBuisson,
                _ => null
            };
        }

        return null;
    }

    // =========================================================================
    // DETECTION DES TYPES DE CASES
    // =========================================================================

    /// <summary>
    /// Calcule le TreeLayerType d'une case cachee.
    /// Reproduit exactement la logique de MainGrid.RefreshTreeColumn.
    /// </summary>
    private ForestCellView.TreeLayerType ComputeTreeLayerType(IGridContext grid, int x, int y)
    {
        bool belowRevealed = (y == 0) || (grid.GetCell(x, y - 1)?.IsRevealed ?? false);
        bool aboveRevealed = (y >= grid.Height - 1) || (grid.GetCell(x, y + 1)?.IsRevealed ?? false);

        if (belowRevealed && aboveRevealed) return ForestCellView.TreeLayerType.Buisson;
        if (belowRevealed) return ForestCellView.TreeLayerType.Trunk;
        if (aboveRevealed) return ForestCellView.TreeLayerType.Cime;
        return ForestCellView.TreeLayerType.Canopy;
    }

    /// <summary>
    /// Sprite de la case AU-DESSUS d'un tronc qui shake (sa cime).
    /// Cime exposee -> Cime (couche avant pure) ; sinon canope -> CanopeBas
    /// (seule la couche avant secoue, tronc arriere stable).
    /// </summary>
    private ShakeType UpperPropagationType(IGridContext grid, int x, int yUp)
    {
        return (ComputeTreeLayerType(grid, x, yUp) == ForestCellView.TreeLayerType.Cime)
            ? ShakeType.Cime
            : ShakeType.CanopeBas;
    }

    /// <summary>
    /// Sprite de la case EN-DESSOUS d'une cime/canope qui shake (son tronc).
    /// Tronc expose -> Tronc (couche arriere pure) ; sinon canope -> CanopeHaut
    /// (les deux couches secouent).
    /// </summary>
    private ShakeType LowerPropagationType(IGridContext grid, int x, int yLow)
    {
        return (ComputeTreeLayerType(grid, x, yLow) == ForestCellView.TreeLayerType.Trunk)
            ? ShakeType.Tronc
            : ShakeType.CanopeHaut;
    }

    /// <summary>
    /// Detecte si la case est un buisson (isolee entre cases revelees).
    /// Les ennemis dans les buissons ne font pas de ronde.
    /// </summary>
    private bool IsBuisson(IGridContext grid, int x, int y)
    {
        return ComputeTreeLayerType(grid, x, y) == ForestCellView.TreeLayerType.Buisson;
    }

    /// <summary>
    /// Detecte si la case porte un sprite de transition canopee arbre↔palmier.
    /// Seules les transitions VERTICALES (y-1, y+1) produisent ces sprites
    /// (logique MainGrid.SetCanopyTransition). Les voisins horizontaux et
    /// diagonaux d'un biome different n'affectent pas les sprites canopee.
    /// Les ennemis sur ces cases ne font pas de ronde
    /// (les sprites de transition ne matchent pas les sprites shake).
    /// </summary>
    private bool IsFrontierCell(IGridContext grid, int x, int y)
    {
        var cell = grid.GetCell(x, y);
        if (cell == null) return false;

        BiomeType myBiome = cell.Biome;
        if (myBiome != BiomeType.Forest && myBiome != BiomeType.Beach)
            return false;

        // Verifier uniquement les voisins verticaux (y-1 et y+1)
        // C'est la que MainGrid genere les sprites de transition canopee
        var below = grid.GetCell(x, y - 1);
        if (below != null)
        {
            if (myBiome == BiomeType.Forest && below.Biome == BiomeType.Beach)
                return true;
            if (myBiome == BiomeType.Beach && below.Biome == BiomeType.Forest)
                return true;
        }

        var above = grid.GetCell(x, y + 1);
        if (above != null)
        {
            if (myBiome == BiomeType.Forest && above.Biome == BiomeType.Beach)
                return true;
            if (myBiome == BiomeType.Beach && above.Biome == BiomeType.Forest)
                return true;
        }

        return false;
    }

    // =========================================================================
    // UTILITAIRES
    // =========================================================================

    private bool HasValidAdjacentCell(IGridContext gm, int cx, int cy)
    {
        int w = gm.Width;
        int h = gm.Height;

        foreach (var (dx, dy) in Directions)
        {
            int nx = cx + dx;
            int ny = cy + dy;
            if (!MinesweeperLogic.IsInBounds(nx, ny, w, h)) continue;

            var cell = gm.GetCell(nx, ny);
            if (cell == null) continue;

            if (!cell.IsRevealed
                && !cell.IsEnemy && !cell.IsBoss
                && !cell.IsTrap && !cell.IsTreasure
                && !cell.IsMountainReserved)
                return true;
        }
        return false;
    }

    // ─── Selection dispersee ────────────────────────────────────────────────

    private readonly List<(int x, int y, CellContent content)> _selectedBuffer = new(16);

    /// <summary>
    /// Selectionne 'count' ennemis parmi les eligibles en maximisant
    /// la distance entre eux (algorithme glouton furthest-point).
    ///   1. Premier ennemi choisi au hasard
    ///   2. Chaque suivant = celui le plus eloigne de TOUS les deja choisis
    /// Resultat : repartition bien etalee sur toute la grille.
    /// </summary>
    private List<(int x, int y, CellContent content)> SelectDispersed(
        List<(int x, int y, CellContent content)> candidates, int count)
    {
        _selectedBuffer.Clear();
        if (candidates.Count == 0 || count <= 0) return _selectedBuffer;

        // 1. Premier au hasard
        int firstIdx = Random.Range(0, candidates.Count);
        _selectedBuffer.Add(candidates[firstIdx]);

        // Marquer les indices deja pris
        var used = new HashSet<int> { firstIdx };

        // 2. Chaque suivant = le plus eloigne de tous les selectionnes
        while (_selectedBuffer.Count < count && used.Count < candidates.Count)
        {
            int bestIdx = -1;
            float bestMinDist = -1f;

            for (int i = 0; i < candidates.Count; i++)
            {
                if (used.Contains(i)) continue;

                // Distance minimum vers le plus proche deja selectionne
                float minDist = float.MaxValue;
                foreach (var sel in _selectedBuffer)
                {
                    float dx = candidates[i].x - sel.x;
                    float dy = candidates[i].y - sel.y;
                    float dist = dx * dx + dy * dy; // distance au carre suffit
                    if (dist < minDist) minDist = dist;
                }

                // On veut celui dont la distance min est la PLUS GRANDE
                if (minDist > bestMinDist)
                {
                    bestMinDist = minDist;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0) break;
            _selectedBuffer.Add(candidates[bestIdx]);
            used.Add(bestIdx);
        }

        return _selectedBuffer;
    }

    /// <summary>
    /// Decremente tous les cooldowns de 1.
    /// Retire les entrees tombees a 0 (l'ennemi redevient eligible).
    /// Appelee au debut de chaque cycle de ronde.
    /// </summary>
    private void TickCooldowns()
    {
        if (_roamCooldowns.Count == 0) return;

        var expired = new List<(int, int)>();

        // Passe 1 : identifier les expires et decrementer les autres
        var keys = new List<(int x, int y)>(_roamCooldowns.Keys);
        foreach (var key in keys)
        {
            int remaining = _roamCooldowns[key] - 1;
            if (remaining <= 0)
                expired.Add(key);
            else
                _roamCooldowns[key] = remaining;
        }

        // Passe 2 : retirer les expires
        foreach (var key in expired)
            _roamCooldowns.Remove(key);

        if (_enableDebugLogs && expired.Count > 0)
            Log($"Cooldowns expirés : {expired.Count}, restants : {_roamCooldowns.Count}");
    }

    private void Log(string msg)
    {
        Debug.Log($"<color=#FF8800>[EnemyRoamingSystem]</color> {msg}");
    }
}
