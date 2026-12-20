using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// EnemyBehaviour - IA et actions des ennemis sur le monde.
/// Futur : loup qui suit, bandit qui fuit, ours qui d�truit arbres, etc.
/// Separe de EnemyInstance (stats/HP) et EnemyAnimator (animations).
/// </summary>
[RequireComponent(typeof(EnemyInstance))]
public class EnemyBehaviour : MonoBehaviour
{
    // =========================================================================
    // Acces donnees centralisees (EnemyDatabase)
    // =========================================================================

    /// <summary>Lit les donnees depuis EnemyDatabase pour ce type d ennemi.</summary>
    /// 6k1b : passe par l ARBITRE (EnemyStats : identifiant d abord, enum
    /// ensuite). Get(EnemyType) renvoyait la PREMIERE entree du type, donc les
    /// donnees de la variante n1 pour toutes les autres. Ce seul point alimente
    /// AttackRange, Behavior ET PerceptionRadius : c est le « perception » que
    /// TakeTurn compare a la distance avant d afficher « ? » et de passer son
    /// tour. Un ennemi au rayon sous-evalue restait donc muet a portee.
    private EnemyData GetData()
        => EnemyStats.DataOf(_ei.Enemy);

    /// <summary>Portee d attaque (1 = melee, 2+ = distance, losange). Fallback = 1.</summary>
    public int AttackRange => GetData()?.attackRange ?? 1;

    /// <summary>Type de comportement. Fallback = Melee.</summary>
    public EnemyBehaviorType Behavior => GetData()?.behavior ?? EnemyBehaviorType.Melee;

    /// <summary>Ranged : distance mini souhaitee (recule si plus proche). Fallback = 2.</summary>
    public int PreferredMinDistance => GetData()?.preferredMinDistance ?? 2;

    /// <summary>Ranged : type de projectile tire. Fallback = Arrow.</summary>
    public ProjectileType ProjType => GetData()?.projectileType ?? ProjectileType.Arrow;

    /// <summary>Ranged : proba de reculer au bord interne (D = min-1). Fallback = 0.5.</summary>
    public float NearMinRetreatChance => GetData()?.nearMinRetreatChance ?? 0.5f;

    /// <summary>Ranged : proba d avancer a la portee max (D = range). Fallback = 0.3.</summary>
    public float MaxRangeAdvanceChance => GetData()?.maxRangeAdvanceChance ?? 0.3f;

    /// <summary>Flying : nombre de pas d une case par tour. Fallback = 2.</summary>
    public int FlyMoveSteps => GetData()?.flyMoveSteps ?? 2;

    /// <summary>Flying : proba (a D=2) d avancer+attaquer+reculer. Fallback = 0.6.</summary>
    public float FlyAdvanceAttackChance => GetData()?.flyAdvanceAttackChance ?? 0.6f;

    /// <summary>Flying : proba (a D=3) d orbiter plutot que plonger. Fallback = 0.7.</summary>
    public float FlyOrbitChance => GetData()?.flyOrbitChance ?? 0.7f;

    /// <summary>Flying : en orbite, proba de viser la distance externe. Fallback = 0.7.</summary>
    public float FlyOrbitFarChance => GetData()?.flyOrbitFarChance ?? 0.7f;

    /// <summary>Flying : distance d orbite externe (cases). Fallback = 3.</summary>
    public int FlyOrbitFarDist => GetData()?.flyOrbitFarDist ?? 3;

    /// <summary>Flying : distance d orbite interne (cases). Fallback = 2.</summary>
    public int FlyOrbitNearDist => GetData()?.flyOrbitNearDist ?? 2;

    /// <summary>Seuil de fuite (0 = jamais). Fallback = 0.</summary>
    public float FleeThreshold => GetData()?.fleeThreshold ?? 0f;

    /// <summary>Rayon de perception. Fallback = 3.</summary>
    public int PerceptionRadius => GetData()?.perceptionRadius ?? 3;

    /// <summary>Rayon de territoire (ronde Errant). Fallback = 3.</summary>
    public int TerritoryRadius => GetData()?.territoryRadius ?? 3;

    // Huit directions (orthogonales + diagonales) partagees par tous les deplacements.
    // Directions 8 (partagé entre stratégies de comportement). Exposé pour FlyingBehaviour.
    internal static Vector2Int[] Dirs8 => _dirs8;
    private static readonly Vector2Int[] _dirs8 =
    {
        new Vector2Int( 0, 1), new Vector2Int( 0,-1),
        new Vector2Int( 1, 0), new Vector2Int(-1, 0),
        new Vector2Int( 1, 1), new Vector2Int(-1, 1),
        new Vector2Int( 1,-1), new Vector2Int(-1,-1)
    };

    /// <summary>
    /// Le heros est-il PERCU par un ennemi de ce comportement, a l ecart (dx,dy) ?
    ///  • Melee / Ranged / autres : LOSANGE Manhattan (|dx|+|dy| ≤ perceptionRadius).
    ///  • FLYING : carre CHEBYSHEV de rayon perceptionRadius avec les 4 coins extremes
    ///    coupes — max(|dx|,|dy|) ≤ R ET |dx|+|dy| ≤ 2R-1. Pour R=3 : carre 7x7 sans
    ///    les coins (±3,±3) — exactement la forme de perception dessinee.
    /// Partage par EnemyBehaviour (FlyingTurn) et TurnManager (activation/perte de vue).
    /// </summary>
    public static bool InPerception(EnemyBehaviorType behavior, int dx, int dy, int perceptionRadius)
    {
        int adx = Mathf.Abs(dx), ady = Mathf.Abs(dy);
        if (behavior == EnemyBehaviorType.FlyingMelee)
        {
            int cheby = Mathf.Max(adx, ady);
            int manh = adx + ady;
            return cheby <= perceptionRadius && manh <= (2 * perceptionRadius - 1);
        }
        return (adx + ady) <= perceptionRadius; // losange Manhattan
    }

    // =========================================================================
    // Mouvement de jet (ranged sans anim de sprites dediee)
    // =========================================================================

    [Header("=== Jet (ranged sans anim de sprites) ===")]
    [Tooltip("Recul d armement avant le jet (cases)")]
    [SerializeField, Range(0f, 0.6f)] private float _throwWindup = 0.22f;
    [Tooltip("Elan vers le heros au moment du jet (cases)")]
    [SerializeField, Range(0.1f, 0.8f)] private float _throwLunge = 0.3f;
    [Tooltip("Duree de la phase d armement (s)")]
    [SerializeField, Range(0.05f, 0.5f)] private float _throwWindupTime = 0.18f;
    [Tooltip("Duree de la phase de jet (s)")]
    [SerializeField, Range(0.1f, 0.6f)] private float _throwForwardTime = 0.22f;

    // =========================================================================
    // References
    // =========================================================================

    private EnemyInstance _ei;
    private EnemyAnimator _anim;

    private void Awake()
    {
        _ei = GetComponent<EnemyInstance>();
        _anim = GetComponent<EnemyAnimator>();

        // Tier 2 : indicateurs de perception (!/?) dans un composant dédié.
        _indicators = GetComponent<EnemyIndicators>();
        if (_indicators == null) _indicators = gameObject.AddComponent<EnemyIndicators>();

        // Tier 2 (Axe B) : logique des ennemis à distance dans une stratégie dédiée.
        _ranged = GetComponent<RangedBehaviour>();
        if (_ranged == null) _ranged = gameObject.AddComponent<RangedBehaviour>();
        _ranged.Init(this);

        // Tier 2 (Axe B) : logique des ennemis volants dans une stratégie dédiée.
        _flying = GetComponent<FlyingBehaviour>();
        if (_flying == null) _flying = gameObject.AddComponent<FlyingBehaviour>();
        _flying.Init(this);

        // Tier 2 (Axe B) : tour d'enquête dans une stratégie dédiée.
        _investigation = GetComponent<InvestigationBehaviour>();
        if (_investigation == null) _investigation = gameObject.AddComponent<InvestigationBehaviour>();
        _investigation.Init(this);
    }

    private EnemyIndicators _indicators;
    private RangedBehaviour _ranged;
    private FlyingBehaviour _flying;
    private InvestigationBehaviour _investigation;

    // Contexte exposé aux stratégies de comportement (même assembly, pattern Stratégie).
    internal EnemyInstance Ei => _ei;
    internal EnemyAnimator Anim => _anim;
    internal EnemyIndicators Indicators => _indicators;

    // =========================================================================
    // API publique
    // =========================================================================

    /// <summary>Lancer le comportement initial selon le type d ennemi.</summary>
    public void StartBehaviour()
    {
        // Si combat tour par tour actif, ne pas lancer les attaques legacy
        // Le TurnManager gerera les attaques via TakeTurn()
        bool combatMode = (GameModeConfig.Instance != null && GameModeConfig.Instance.CombatEnabled)
                       || TurnManager.Instance != null;

        switch (_ei.EnemyType)
        {
            case CellContent.Enemy_Wolf:
                _anim?.ApplyWolfIdle();
                if (!combatMode) StartCoroutine(WolfBehaviour());
                break;

            case CellContent.Enemy_BanditSword:
                _anim?.ApplySwordIdle();
                if (!combatMode) StartCoroutine(BanditSwordBehaviour());
                break;

            case CellContent.Enemy_BanditArcher:
                _anim?.ApplyArcherIdle();
                // Initiative a la revelation : ArcherWatcher devoile puis TurnManager joue le
                // tour (ennemi d abord). Rien a declencher ici.
                break;

            default:
                // Les ranged (goblin lance) et les flying passent par le tour par tour,
                // pas par GenericAttackDelay.
                if (!combatMode
                    && Behavior != EnemyBehaviorType.Ranged
                    && Behavior != EnemyBehaviorType.FlyingMelee)
                    StartCoroutine(GenericAttackDelay());
                break;
        }
    }

    /// <summary>Riposte apres avoir recu des degats.
    /// Les degats sont inclus dans les animations (frame specifique).
    /// </summary>
    public IEnumerator CounterAttack()
    {
        yield return new WaitForSeconds(0.3f);
        if (_ei.IsDead) yield break;

        switch (_ei.EnemyType)
        {
            case CellContent.Enemy_Wolf:
                // WolfAlertThenAttack inclut les degats a la frame 6
                if (_anim != null)
                {
                    yield return StartCoroutine(_anim.WolfAlertThenAttack());
                }
                else
                {
                    yield return new WaitForSeconds(0.3f);
                }
                break;
            case CellContent.Enemy_BanditSword:
                // BanditSwordAttackAnim inclut les degats a la frame 8
                if (_anim != null)
                {
                    yield return StartCoroutine(_anim.BanditSwordAttackAnim());
                }
                else
                {
                    yield return new WaitForSeconds(0.3f);
                }
                break;
            case CellContent.Enemy_BanditArcher:
                // ArcherAttackAnim tire la fleche a la frame 11
                if (_anim != null)
                {
                    yield return StartCoroutine(_anim.ArcherAttackAnim(FireArrow));
                }
                else
                {
                    yield return new WaitForSeconds(0.3f);
                }
                break;
            default:
                // Vérifier si c'est un ennemi cave avec CaveEnemyBehaviour
                var caveBeh = GetComponent<CaveEnemyBehaviour>();
                if (caveBeh != null)
                {
                    yield return StartCoroutine(caveBeh.CounterAttack());
                }
                else if (_anim != null)
                {
                    yield return StartCoroutine(
                        _anim.AttackLungeAnim(() => _ei.EnemyAttackDamage()));
                }
                else
                {
                    yield return new WaitForSeconds(0.3f);
                    _ei.EnemyAttackDamage();
                }
                break;
        }
    }

    // =========================================================================
    // Initiative a la revelation (eclaireur)
    // =========================================================================
    //
    // ArcherWatcher devoile l ennemi cache quand les 2 conditions de RangedInitiative sont
    // vraies (fenetre de tir + clairiere), puis POSE un marqueur d initiative sur l instance.
    // TurnManager, a l activation, joue ENNEMI D ABORD si au moins un ennemi actif porte ce
    // marqueur, puis le CONSOMME quand l ennemi a joue → une seule attaque, sequencee, jamais
    // de double meme a plusieurs ennemis reveles. Marqueur PAR ENNEMI (deterministe) et non
    // un flag global : robuste quand plusieurs ennemis (initiative ou non) interagissent.

    private bool _revealInitiative = false;

    /// Cet ennemi vient de se devoiler en eclaireur et n a pas encore joue son tour d initiative.
    public bool HasRevealInitiative => _revealInitiative;

    /// Pose par ArcherWatcher au devoilement (2 conditions remplies).
    public void MarkRevealInitiative() { _revealInitiative = true; }

    /// Consomme par TurnManager quand l ennemi a joue son tour → plus jamais re-declenche.
    public void ConsumeRevealInitiative() { _revealInitiative = false; }

    // ─── Tour d ENQUÊTE (touché à distance sans nous avoir repérés) ───
    // Quand le héros tire sur un ennemi HORS de la perception de celui-ci, l ennemi est
    // "surpris" : il joue un unique tour d enquête (« ! », pas d alerte) au lieu de son
    // comportement — fuir l origine du tir, ou s en approcher pour nous trouver, ou subir
    // bloqué. Un seul tour : le marqueur est consommé ensuite et l ennemi redevient dormant.
    private bool _investigate = false;
    private Vector2Int _shotOrigin;

    /// Cet ennemi a été touché à distance sans nous voir et doit jouer un tour d enquête.
    public bool HasInvestigation => _investigate;

    /// Posé par EnemyInstance quand un tir touche alors que le héros est hors perception.
    public void MarkInvestigation(Vector2Int shotOrigin)
    {
        _investigate = true;
        _shotOrigin = shotOrigin;
    }

    /// Consommé après le tour d enquête → l ennemi redevient dormant (une seule enquête).
    public void ConsumeInvestigation() { _investigate = false; }

    /// Origine du dernier tir subi hors perception (lue par InvestigationBehaviour).
    internal Vector2Int ShotOrigin => _shotOrigin;

    /// Conserve pour les appels existants (riposte, archer legacy). Route vers FireProjectile.
    private void FireArrow() => FireProjectile();

    // Projectiles encore en vol tires par CET ennemi. Les degats (donc le flinch du heros)
    // ne partent qu a l atterrissage (vol proportionnel a la distance), donc l attaque ranged
    // attend que ce compteur revienne a 0 avant de rendre la main → le flinch a le temps de
    // demarrer et n est plus coupe par la fin du tour (flinch rogne a distance = corrige).
    private int _projectilesInFlight = 0;
    private void OnProjectileLanded() { _projectilesInFlight = Mathf.Max(0, _projectilesInFlight - 1); }

    internal IEnumerator WaitProjectilesLanded()
    {
        float t = 0f;
        while (_projectilesInFlight > 0 && t < 3f) { t += Time.deltaTime; yield return null; }
    }

    /// Tir generique d un projectile vers le heros. Le TYPE vient de EnemyData
    /// (archer = Arrow, goblin lance = Javelin...). Distance en LOSANGE (Manhattan).
    /// Positions = monde reel (transform du tireur → transform du heros) → fonctionne
    /// en aventure comme en arene sans calcul de grille specifique.
    internal void FireProjectile()
    {
        var hero = HeroController.Instance;
        if (hero == null) return;

        // Portee en CASES (Chebyshev, diagonale = 1) — coherent avec RangedTurn.
        int dist = Mathf.Max(Mathf.Abs(hero.GridPosition.x - _ei.GridX),
                             Mathf.Abs(hero.GridPosition.y - _ei.GridY));
        if (dist > AttackRange) return;

        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        Vector3 from = transform.position; from.y += cs * 0.3f; from.z = 0f;
        Vector3 to = hero.transform.position; to.y += cs * 0.1f; to.z = 0f;

        Debug.Log("[Ranged] " + _ei.EnemyType + " tire " + ProjType + " dist=" + dist);
        _projectilesInFlight++;
        ProjectileLauncher.Fire(ProjType, from, to, _ei.GetDamage(), OnProjectileLanded);
    }

    // =========================================================================
    // Comportements existants (loup, bandit)
    // =========================================================================

    private IEnumerator WolfBehaviour()
    {
        if (_anim != null)
        {
            yield return StartCoroutine(_anim.WolfAlertThenAttack());
        }
        else
        {
            yield return new WaitForSeconds(0.3f);
        }
    }

    private IEnumerator BanditSwordBehaviour()
    {
        if (_anim != null)
        {
            yield return StartCoroutine(_anim.BanditSwordAlertThenAttack());
        }
        else
        {
            yield return new WaitForSeconds(0.3f);
        }
    }

    private IEnumerator GenericAttackDelay()
    {
        yield return new WaitForSeconds(0.5f);
        if (!_ei.IsDead) _ei.EnemyAttackDamage();
    }

    // =========================================================================
    // Indicateurs visuels de perception (! et ?)
    // =========================================================================


    /// Animation alert avant combat. v10/v11 : alerte generique pour les
    /// ennemis sans animation specifique (crabe, ours, etc.)

    public IEnumerator PlayAlertPose()
    {
        switch (_ei.EnemyType)
        {
            case CellContent.Enemy_Wolf:
                _ei.UpdateFacing();
                if (_anim != null)
                    yield return StartCoroutine(_anim.WolfAlertAnim());
                break;

            case CellContent.Enemy_BanditSword:
                _ei.UpdateFacing();
                if (_anim != null)
                    yield return StartCoroutine(_anim.BanditSwordAlertAnim());
                break;

            default:
                // v10/v11 : alerte generique (petit tremblement)
                _ei.UpdateFacing();
                yield return StartCoroutine(GenericAlertShake());
                break;
        }
    }

    ///Tremblement rapide generique pour l alerte.
    private IEnumerator GenericAlertShake()
    {
        var orig = _ei.OriginalPos;
        float amp = 0.04f;
        for (int i = 0; i < 4; i++)
        {
            transform.position = orig + new Vector3(amp, 0f, 0f);
            yield return new WaitForSeconds(0.04f);
            transform.position = orig + new Vector3(-amp, 0f, 0f);
            yield return new WaitForSeconds(0.04f);
        }
        transform.position = orig;
    }


    // Façades indicateurs — le rendu vit dans EnemyIndicators ; ces entrées
    // existent pour les appelants externes (TurnManager, SmokeEffect) et passent
    // l'état IA nécessaire (investigation).
    public IEnumerator ShowIntroIndicatorAndWait() => _indicators.ShowIntroAndWait(_investigate);
    public IEnumerator ShowLostIndicatorAndWait() => _indicators.ShowLostAndWait();
    public void ShowSmokeSurprise() => _indicators.ShowSmokeSurprise();

    // =========================================================================
    // Tour par tour — action de l ennemi
    // =========================================================================

    /// Action de l ennemi pendant son tour.
    /// Adjacent → attaque. Dans perception → avance. Hors perception → "?".
    /// v11 : logs detailles pour diagnostic distance.

    public IEnumerator TakeTurn()
    {
        if (_ei.IsDead) yield break;

        // --- PIEGE (piege a loup) : debattement prioritaire sur tout le reste ---
        if (_ei.IsTrapped)
        {
            var trap = _ei.ActiveTrap as WolfTrapEffect;
            bool freed = trap == null || trap.ResolveStruggle(_ei);
            if (!freed)
            {
                if (trap != null) yield return StartCoroutine(trap.PlayStruggleFeedback());
                yield break; // tour passif : l'ennemi se debat
            }
            // libere -> piege casse, l'ennemi agit normalement ce tour
        }

        // --- PERTE DE PERCEPTION, DANS LES DEUX SENS. ---
        //   Cet ennemi est AVEUGLE (statut « cecite ») : il ne voit plus.
        //   Ou le HEROS est DISSIMULE (statut « dissimulation ») : il ne se voit plus.
        //   Dans les deux cas : AUCUNE reaction ce tour (ni "!", ni deplacement, ni attaque).
        //   Surprise "?" (couleur reglable, violet) UNE SEULE FOIS, au moment ou l'ennemi
        //   se retrouve pris dans le brouillard.
        //
        // Chantier ③ 3c : on interroge les STATUTS, plus la zone de fumee. C'etait
        // SmokeEffect.IsBlinded(_ei.GridX, _ei.GridY) et SmokeEffect.IsHeroHidden().
        // Le fumigene reste la seule chose qui pose ces statuts aujourd'hui, mais ce
        // bloc n'a plus besoin de le savoir : un sort de cecite ou une cape de
        // dissimulation passeront ici sans qu'on y retouche.
        bool blindedSelf = _ei.IsBlinded;
        if (!blindedSelf) _indicators.SmokeSurpriseShown = false;   // plus aveugle -> rearme la surprise
        if (blindedSelf || StatusHolder.HeroIsHidden)
        {
            if (blindedSelf && !_indicators.SmokeSurpriseShown)
            {
                _indicators.SmokeSurpriseShown = true;
                yield return StartCoroutine(_indicators.ShowIndicator("?", _indicators.SmokeSurpriseColor));
            }
            yield break; // aucune reaction
        }

        var hero = HeroController.Instance;
        if (hero == null) yield break;
        var heroPos = hero.GridPosition;

        int manhattan = Mathf.Abs(heroPos.x - _ei.GridX)
                      + Mathf.Abs(heroPos.y - _ei.GridY);
        int chebyshev = Mathf.Max(
            Mathf.Abs(heroPos.x - _ei.GridX),
            Mathf.Abs(heroPos.y - _ei.GridY));
        int perception = PerceptionRadius;

        // ─── TOUR D ENQUÊTE (touché à distance sans nous avoir repérés) ───
        // Prioritaire sur le comportement normal : un seul tour, puis marqueur consommé.
        if (_investigate)
        {
            yield return StartCoroutine(_investigation.InvestigationTurn(heroPos));
            ConsumeInvestigation();
            yield break;
        }

        // v11 : log detaille
        Debug.Log("[EnemyBeh] " + _ei.EnemyType + " TakeTurn"
            + " Grid=(" + _ei.GridX + "," + _ei.GridY + ")"
            + " Hero=(" + heroPos.x + "," + heroPos.y + ")"
            + " Manhattan=" + manhattan + " Chebyshev=" + chebyshev
            + " Perception=" + perception
            + " World=" + transform.position);

        // ─── RANGED : logique de kiting dediee (losange) ───
        if (Behavior == EnemyBehaviorType.Ranged)
        {
            yield return StartCoroutine(_ranged.RangedTurn(heroPos, manhattan, chebyshev, perception));
            yield break;
        }

        // ─── FLYING : vol rapide + pique/morsure au contact ───
        if (Behavior == EnemyBehaviorType.FlyingMelee)
        {
            yield return StartCoroutine(_flying.FlyingTurn(heroPos, manhattan, chebyshev, perception));
            yield break;
        }

        // Hors perception
        if (manhattan > perception)
        {
            yield return StartCoroutine(
                _indicators.ShowIndicator("?", new Color(0.4f, 0.7f, 1f)));
            yield break;
        }

        // Adjacent → attaque
        if (chebyshev <= 1)
        {
            _ei.UpdateFacing();
            Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → ATTAQUE (cheby=" + chebyshev + ")");
            yield return StartCoroutine(TurnAttack());
            yield break;
        }

        // Dans perception mais pas adjacent → deplacement
        Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → DEPLACEMENT");
        yield return StartCoroutine(MoveTowardHero(heroPos));
    }

    /// Attaque pure pour le tour par tour — sans animation alert.
    /// L animation alert joue a la decouverte (avec le "!"), pas a chaque tour.
    public IEnumerator TurnAttack()
    {
        if (_ei.IsDead) yield break;

        switch (_ei.EnemyType)
        {
            case CellContent.Enemy_Wolf:
                if (_anim != null)
                    yield return StartCoroutine(_anim.WolfAttackAnim());
                else
                { yield return new WaitForSeconds(0.3f); _ei.EnemyAttackDamage(); }
                break;

            case CellContent.Enemy_BanditSword:
                if (_anim != null)
                    yield return StartCoroutine(_anim.BanditSwordAttackAnim());
                else
                { yield return new WaitForSeconds(0.3f); _ei.EnemyAttackDamage(); }
                break;

            case CellContent.Enemy_BanditArcher:
                if (_anim != null)
                    yield return StartCoroutine(_anim.ArcherAttackAnim(FireArrow));
                else
                { yield return new WaitForSeconds(0.3f); _ei.EnemyAttackDamage(); }
                break;

            default:
                var caveBeh = GetComponent<CaveEnemyBehaviour>();
                if (caveBeh != null)
                    yield return StartCoroutine(caveBeh.CounterAttack());
                else if (_anim != null)
                {
                    yield return StartCoroutine(
                        _anim.AttackLungeAnim(() => _ei.EnemyAttackDamage()));
                }
                else
                {
                    yield return new WaitForSeconds(0.3f);
                    _ei.EnemyAttackDamage();
                }
                break;
        }
    }

    internal IEnumerator MoveTowardHero(Vector2Int heroPos)
    {
        // ─── v13 FIX : utiliser ActiveGrid.Current (IGridContext) ───
        // Fonctionne pour MainGrid, UndergroundGrid et ArenaGrid sans distinction.
        var grid = ActiveGrid.Current;
        if (grid == null) yield break;

        int gridW = grid.Width;
        int gridH = grid.Height;

        // Trouver la meilleure case adjacente revelee
        Vector2Int bestCell = new Vector2Int(-1, -1);
        int bestDist = int.MaxValue;

        var dirs = new Vector2Int[]
        {
            new Vector2Int( 0, 1), new Vector2Int( 0,-1),
            new Vector2Int( 1, 0), new Vector2Int(-1, 0),
            new Vector2Int( 1, 1), new Vector2Int(-1, 1),
            new Vector2Int( 1,-1), new Vector2Int(-1,-1)
        };

        foreach (var d in dirs)
        {
            int nx = _ei.GridX + d.x;
            int ny = _ei.GridY + d.y;
            if (nx < 0 || ny < 0 || nx >= gridW || ny >= gridH) continue;

            // Verifier que la case est revelee
            Cell cell = grid.GetCell(nx, ny);
            if (cell == null || !cell.IsRevealed) continue;

            // Ne pas bouger sur la case du heros
            if (nx == heroPos.x && ny == heroPos.y) continue;

            // Verifier mur cave (UndergroundGrid)
            if (grid is UndergroundGrid ug && !ug.IsFloor(nx, ny)) continue;

            // Verifier montagne/eau (MainGrid)
            if (cell.IsMountainReserved || cell.IsCoastWater) continue;

            // Verifier qu il n y a pas un autre ennemi dessus
            bool occupied = false;
            foreach (var other in EnemyInstance.All)
            {
                if (other == _ei || other.IsDead) continue;
                if (other.GridX == nx && other.GridY == ny)
                { occupied = true; break; }
            }
            if (occupied) continue;

            // Distance Manhattan au heros
            int d2 = Mathf.Abs(heroPos.x - nx) + Mathf.Abs(heroPos.y - ny);
            if (d2 < bestDist)
            {
                bestDist = d2;
                bestCell = new Vector2Int(nx, ny);
            }
        }

        // Aucune case valide → reste sur place
        if (bestCell.x < 0) yield break;

        // ─── v13 FIX : utiliser grid.GridToWorld pour appliquer l offset ───
        Vector3 from = transform.position;
        Vector3 to = grid.GridToWorld(bestCell.x, bestCell.y, from.z);

        // Orienter vers la direction de deplacement
        _ei.UpdateFacing();

        float duration = 0.2f;
        float t = 0f;
        while (t < duration)
        {
            t += Time.deltaTime;
            transform.position = Vector3.Lerp(from, to, t / duration);
            yield return null;
        }
        transform.position = to;

        // ─── 6g : LA DONNEE DOIT SUIVRE L OBJET ───
        //
        // Cette methode ne deplacait que l EnemyInstance. La case de depart gardait
        // donc « ennemi » a vie, et plus rien ne l en delogeait : a la mort, c est la
        // case d ARRIVEE qu on vide (EnemyInstance.Die appelle OnEnemyDefeated avec
        // les coordonnees courantes). L ennemi reapparaissait donc sur la case ou il
        // avait ete revele la premiere fois, et cette case restait infranchissable et
        // faussait les chiffres d adjacence autour.
        //
        // L arene vivait avec ca grace a ArenaGrid.SyncEnemyContents, qui realigne le
        // contenu des cases sur les ennemis vivants a chaque changement — d ou son
        // commentaire qui decrit exactement ce defaut. L aventure n a pas de
        // rattrapage equivalent, donc on corrige a la source.
        //
        // 6g2 : un seul appel, qui fait les deux dans le bon ordre. La 6g appelait
        // la grille puis SetGridPosition : entre les deux, la case d arrivee portait
        // un ennemi que personne ne reclamait, et la vue en creait un clone.
        // MoveOnGrid fait voyager Content ET EnemyId, vide la case de depart,
        // recalcule les adjacences et rafraichit les deux voisinages.
        // En arene l implementation de la grille est vide, donc rien n y change.
        _ei.MoveOnGrid(grid, bestCell.x, bestCell.y);

        Debug.Log($"<color=#FF8800>[EnemyBeh]</color> {_ei.EnemyType} " +
                  $"deplace vers ({bestCell.x},{bestCell.y})");
    }

    // =========================================================================
    // Tour par tour — ennemis a distance (ranged / kiting)
    // =========================================================================

    /// Mouvement de JET autonome (sans dependance a EnemyAnimator) : armement (petit recul
    /// a l oppose du heros) puis jet (elan vers le heros). Le projectile part au pic avant
    /// (onThrow). Pur deplacement du transform → marche avec le sprite actuel, sans feuille
    /// d animation. A remplacer par une vraie anim de sprites quand elles existeront.
    internal IEnumerator ThrowLunge(System.Action onThrow)
    {
        Vector3 basePos = _ei.OriginalPos;
        Vector3 dir = ThrowDir(basePos);

        // Phase 1 — armement : recul doux vers l arriere.
        Vector3 windupPos = basePos - dir * _throwWindup;
        float t = 0f;
        while (t < 1f)
        {
            if (_ei.IsDead) { transform.position = basePos; yield break; }
            t += Time.deltaTime / Mathf.Max(0.01f, _throwWindupTime);
            transform.position = Vector3.Lerp(basePos, windupPos, Mathf.Sin(Mathf.Clamp01(t) * Mathf.PI * 0.5f));
            yield return null;
        }

        // Phase 2 — jet : elan windupPos → pic (vers le heros) → retour. Tir au pic.
        Vector3 peakPos = basePos + dir * _throwLunge;
        t = 0f;
        bool thrown = false;
        while (t < 1f)
        {
            if (_ei.IsDead) { transform.position = basePos; yield break; }
            t += Time.deltaTime / Mathf.Max(0.01f, _throwForwardTime);
            float c = Mathf.Clamp01(t);
            transform.position = c < 0.5f
                ? Vector3.Lerp(windupPos, peakPos, c / 0.5f)
                : Vector3.Lerp(peakPos, basePos, (c - 0.5f) / 0.5f);
            if (!thrown && c >= 0.5f) { thrown = true; onThrow?.Invoke(); }
            yield return null;
        }

        transform.position = basePos;
    }

    /// Direction normalisee vers le heros depuis la position de repos de l ennemi.
    private Vector3 ThrowDir(Vector3 basePos)
    {
        var hero = HeroController.Instance;
        if (hero == null) return Vector3.right;
        Vector3 d = hero.transform.position - basePos;
        if (Mathf.Abs(d.x) < 0.0001f && Mathf.Abs(d.y) < 0.0001f) return Vector3.right;
        return d.normalized;
    }

    /// Deplace l ennemi vers une case (anim de glisse + maj position grille).
    internal IEnumerator MoveTo(Vector2Int cell)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) yield break;

        Vector3 from = transform.position;
        Vector3 to = grid.GridToWorld(cell.x, cell.y, from.z);

        _ei.UpdateFacing();

        float duration = 0.2f, t = 0f;
        while (t < duration)
        {
            t += Time.deltaTime;
            transform.position = Vector3.Lerp(from, to, t / duration);
            yield return null;
        }
        transform.position = to;

        // 6g2 : voir MoveTowardHero. Ce chemin sert aux ennemis a distance et aux
        // volants ; il laissait la meme case fantome derriere lui.
        _ei.MoveOnGrid(grid, cell.x, cell.y);
    }

    // =========================================================================
    // Helpers de vol partagés (FlyingBehaviour + tour d enquête)
    // =========================================================================

    /// Terrain FRANCHISSABLE en vol : dans la grille, pas un mur de grotte, pas une montagne.
    /// Le vol IGNORE l etat revele et PEUT passer/se poser sur la MER (contrairement au sol).
    private bool IsFlyingPassable(IGridContext grid, int x, int y)
    {
        if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) return false;
        if (grid is UndergroundGrid ug && !ug.IsFloor(x, y)) return false; // mur de grotte
        Cell cell = grid.GetCell(x, y);
        if (cell != null && cell.IsMountainReserved) return false;         // montagne
        return true; // mer + cases non revelees : OK en vol
    }

    /// Atterrissage VALIDE : franchissable, pas la case du heros, pas un autre ennemi.
    internal bool IsFlyingLanding(IGridContext grid, int x, int y, Vector2Int heroPos)
    {
        if (!IsFlyingPassable(grid, x, y)) return false;
        if (x == heroPos.x && y == heroPos.y) return false;
        foreach (var other in EnemyInstance.All)
        {
            if (other == _ei || other.IsDead) continue;
            if (other.GridX == x && other.GridY == y) return false;
        }
        return true;
    }

    // =========================================================================
    // Futurs comportements (squelette)
    // =========================================================================

    // FUTUR - EnemyRoamingSystem lira territoryRadius et perceptionRadius
    // FUTUR - EnemyTrait flags pour comportements bonus (CanFlee, BreaksTrees...)

}
