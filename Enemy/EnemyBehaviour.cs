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
    }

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

    /// Conserve pour les appels existants (riposte, archer legacy). Route vers FireProjectile.
    private void FireArrow() => FireProjectile();

    // Projectiles encore en vol tires par CET ennemi. Les degats (donc le flinch du heros)
    // ne partent qu a l atterrissage (vol proportionnel a la distance), donc l attaque ranged
    // attend que ce compteur revienne a 0 avant de rendre la main → le flinch a le temps de
    // demarrer et n est plus coupe par la fin du tour (flinch rogne a distance = corrige).
    private int _projectilesInFlight = 0;
    private void OnProjectileLanded() { _projectilesInFlight = Mathf.Max(0, _projectilesInFlight - 1); }

    private IEnumerator WaitProjectilesLanded()
    {
        float t = 0f;
        while (_projectilesInFlight > 0 && t < 3f) { t += Time.deltaTime; yield return null; }
    }

    /// Tir generique d un projectile vers le heros. Le TYPE vient de EnemyData
    /// (archer = Arrow, goblin lance = Javelin...). Distance en LOSANGE (Manhattan).
    /// Positions = monde reel (transform du tireur → transform du heros) → fonctionne
    /// en aventure comme en arene sans calcul de grille specifique.
    private void FireProjectile()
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

    // Provisoire : TMPro texte — sera remplace par sprites pixel art
    private GameObject _indicatorGO;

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


    /// Affiche un "!" bondissant au-dessus de l ennemi (detection). Fire-and-forget.
    public void ShowAlertIndicator()
    {
        StartCoroutine(ShowIndicatorCoroutine("!", new Color(1f, 0.2f, 0.2f)));
    }

    /// Coroutine "!" — peut etre yieldee pour attendre la fin.
    public IEnumerator ShowAlertIndicatorAndWait()
    {
        yield return StartCoroutine(
            ShowIndicatorCoroutine("!", new Color(1f, 0.2f, 0.2f)));
    }

    /// Indicateur d INTRODUCTION au combat : "!" ROUGE normal, SAUF si l ennemi joue un tour
    /// d ENQUÊTE (touché hors perception) → "!" couleur enquête (orange réglable). Affiché UNE
    /// fois à l intro (pendant le shake) ; le tour d enquête ne remontre donc pas de "!".
    public IEnumerator ShowIntroIndicatorAndWait()
    {
        Color c = _investigate ? StartledColor() : new Color(1f, 0.2f, 0.2f);
        yield return StartCoroutine(ShowIndicatorCoroutine("!", c));
    }

    /// Affiche un "?" au-dessus de l ennemi (perte de vue). Fire-and-forget.
    public void ShowLostIndicator()
    {
        StartCoroutine(ShowIndicatorCoroutine("?", new Color(0.4f, 0.7f, 1f)));
    }

    /// Coroutine "?" — peut etre yieldee pour attendre la fin.
    public IEnumerator ShowLostIndicatorAndWait()
    {
        yield return StartCoroutine(
            ShowIndicatorCoroutine("?", new Color(0.4f, 0.7f, 1f)));
    }

    private IEnumerator ShowIndicatorCoroutine(string symbol, Color color)
    {
        // Detruire l ancien si encore visible
        if (_indicatorGO != null) Destroy(_indicatorGO);

        float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;

        _indicatorGO = new GameObject("PerceptionIndicator");
        _indicatorGO.transform.SetParent(transform, false);

        var tmp = _indicatorGO.AddComponent<TMPro.TextMeshPro>();
        tmp.text = symbol;
        tmp.fontSize = 8f;
        tmp.alignment = TMPro.TextAlignmentOptions.Center;
        tmp.color = color;
        tmp.fontStyle = TMPro.FontStyles.Bold;
        tmp.enableWordWrapping = false;

        // Sorting au dessus de tout
        var mr = _indicatorGO.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.sortingLayerName = "CellContent";
            mr.sortingOrder = 20;
        }

        // Animation : bondit vers le haut puis fade
        float startY = cs * 0.8f;
        float peakY = cs * 1.6f;
        float duration = 0.7f;
        float t = 0f;

        while (t < duration)
        {
            t += Time.deltaTime;
            float progress = t / duration;

            // Courbe de rebond : monte vite, petit rebond, stabilise
            float bounce;
            if (progress < 0.3f)
            {
                // Montee rapide
                bounce = Mathf.Lerp(startY, peakY, progress / 0.3f);
            }
            else if (progress < 0.5f)
            {
                // Petit retour
                float sub = (progress - 0.3f) / 0.2f;
                bounce = Mathf.Lerp(peakY, peakY - cs * 0.15f, sub);
            }
            else
            {
                // Stabilise + fade
                float sub = (progress - 0.5f) / 0.5f;
                bounce = Mathf.Lerp(peakY - cs * 0.15f, peakY - cs * 0.1f, sub);
                tmp.color = new Color(color.r, color.g, color.b, 1f - sub);
            }

            _indicatorGO.transform.localPosition = new Vector3(0f, bounce, -0.1f);

            // Scale pop
            float scale = progress < 0.15f
                ? Mathf.Lerp(0f, 1.3f, progress / 0.15f)
                : progress < 0.3f
                    ? Mathf.Lerp(1.3f, 1f, (progress - 0.15f) / 0.15f)
                    : 1f;
            _indicatorGO.transform.localScale = Vector3.one * scale;

            yield return null;
        }

        if (_indicatorGO != null) Destroy(_indicatorGO);
        _indicatorGO = null;
    }

    // =========================================================================
    // Tour par tour — action de l ennemi
    // =========================================================================

    /// Action de l ennemi pendant son tour.
    /// Adjacent → attaque. Dans perception → avance. Hors perception → "?".
    /// v11 : logs detailles pour diagnostic distance.
    [Header("Fumigene")]
    [Tooltip("Couleur de l'interrogation-surprise quand l'ennemi est pris dans le brouillard (violet par defaut).")]
    [SerializeField] private Color _smokeSurpriseColor = new Color(0.6f, 0.2f, 0.9f, 1f);
    private bool _smokeSurpriseShown = false;

    /// <summary>Affiche la surprise "?" violette UNE SEULE FOIS. Appele par SmokeEffect des que la
    /// fumee apparait sur un ennemi deja present (sans attendre son tour).</summary>
    public void ShowSmokeSurprise()
    {
        if (_smokeSurpriseShown) return;
        _smokeSurpriseShown = true;
        StartCoroutine(ShowIndicatorCoroutine("?", _smokeSurpriseColor));
    }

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
        if (!blindedSelf) _smokeSurpriseShown = false;   // plus aveugle -> rearme la surprise
        if (blindedSelf || StatusHolder.HeroIsHidden)
        {
            if (blindedSelf && !_smokeSurpriseShown)
            {
                _smokeSurpriseShown = true;
                yield return StartCoroutine(ShowIndicatorCoroutine("?", _smokeSurpriseColor));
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
            yield return StartCoroutine(InvestigationTurn(heroPos));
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
            yield return StartCoroutine(RangedTurn(heroPos, manhattan, chebyshev, perception));
            yield break;
        }

        // ─── FLYING : vol rapide + pique/morsure au contact ───
        if (Behavior == EnemyBehaviorType.FlyingMelee)
        {
            yield return StartCoroutine(FlyingTurn(heroPos, manhattan, chebyshev, perception));
            yield break;
        }

        // Hors perception
        if (manhattan > perception)
        {
            yield return StartCoroutine(
                ShowIndicatorCoroutine("?", new Color(0.4f, 0.7f, 1f)));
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

    private IEnumerator MoveTowardHero(Vector2Int heroPos)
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

    /// Tour d un ennemi a distance. Distances en LOSANGE (Manhattan). Une action par tour.
    ///   D > perception                 → perd de vue ("?")
    ///   D < min-1                       → trop pres : recule (si bloque : tire si en portee)
    ///   D == min-1 (bord interne)       → nearMinRetreatChance : recule, sinon tire
    ///   min ≤ D < range (zone confort)  → tire
    ///   D == range (bord externe)       → maxRangeAdvanceChance : avance, sinon tire
    ///   D > range (≤ perception)        → avance
    /// Ex. min=3, range=4 : D1 recule · D2 50/50 recul/tir · D3 tir · D4 70/30 tir/avance · D5 avance.
    /// Modele HYBRIDE :
    ///  • PERCEPTION = losange (MANHATTAN) : hors du losange perceptionRadius, l ennemi ne
    ///    voit pas le heros et n agit pas ("?"). C est le champ de vision / zone d aggro.
    ///  • DECISION = CASES (CHEBYSHEV, diagonale = 1) : une fois le heros dans le losange,
    ///    les bandes recul/tir/avance se decident en Chebyshev.
    /// Effet : en diagonale, Manhattan grimpe 2x plus vite que Chebyshev → le heros peut
    /// s approcher en diagonale en restant HORS du losange de perception (l ennemi reste
    /// aveugle) : la diagonale est le point faible des ranged.
    private IEnumerator RangedTurn(Vector2Int heroPos, int manhattan, int cheby, int perception)
    {
        int range = AttackRange;             // portee max de tir (cases, Chebyshev)
        int minDist = PreferredMinDistance;  // distance mini souhaitee (cases, Chebyshev)

        // Hors perception LOSANGE (Manhattan) → ne voit pas / n agit pas → "?"
        if (manhattan > perception)
        {
            yield return StartCoroutine(
                ShowIndicatorCoroutine("?", new Color(0.4f, 0.7f, 1f)));
            yield break;
        }

        // ── Dans le losange : decisions en Chebyshev (cheby) ──

        // Trop pres (sous le bord interne) → recule ; si bloque et en portee → tire.
        if (cheby < minDist - 1)
        {
            yield return StartCoroutine(RetreatOrFire(heroPos, cheby, range));
            yield break;
        }

        // Bord interne (D = min-1) → proba de recul, sinon tir. JAMAIS d avance ici.
        if (cheby == minDist - 1)
        {
            if (Random.value < NearMinRetreatChance)
            {
                Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → bord interne, RECUL (cheby=" + cheby + ")");
                yield return StartCoroutine(RetreatOrFire(heroPos, cheby, range));
            }
            else
            {
                Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → bord interne, TIR (cheby=" + cheby + ")");
                yield return StartCoroutine(FireInPlace());
            }
            yield break;
        }

        // Bord externe (D = portee max) → proba d avance, sinon tir.
        if (cheby == range)
        {
            if (Random.value < MaxRangeAdvanceChance)
            {
                Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → bord externe, AVANCE (cheby=" + cheby + ")");
                yield return StartCoroutine(MoveTowardHero(heroPos));
            }
            else
            {
                Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → bord externe, TIR (cheby=" + cheby + ")");
                yield return StartCoroutine(FireInPlace());
            }
            yield break;
        }

        // Chebyshev au-dela de la portee mais toujours dans le losange → avance.
        if (cheby > range)
        {
            Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → APPROCHE (cheby=" + cheby + ")");
            yield return StartCoroutine(MoveTowardHero(heroPos));
            yield break;
        }

        // Zone de tir confortable (min ≤ cheby < range) → tire sur place. JAMAIS d avance ici.
        Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → TIR (cheby=" + cheby + ")");
        yield return StartCoroutine(FireInPlace());
    }

    /// Recule d une case (max distance). Si acule et en portee de tir, tire a la place.
    private IEnumerator RetreatOrFire(Vector2Int heroPos, int dist, int range)
    {
        bool moved = false;
        yield return StartCoroutine(MoveAwayFromHero(heroPos, r => moved = r));
        if (!moved && dist <= range)
        {
            Debug.Log("[EnemyBeh] " + _ei.EnemyType + " → ACCULE, tire (D=" + dist + ")");
            yield return StartCoroutine(FireInPlace());
        }
    }

    /// Oriente vers le heros et tire.
    private IEnumerator FireInPlace()
    {
        _ei.UpdateFacing();
        yield return StartCoroutine(RangedAttack());
    }

    /// Joue l animation d attaque a distance puis tire le projectile au bon moment.
    /// Archer (avec animator) = anim d arc dediee ; tout autre ranged = mouvement de JET
    /// autonome (ThrowLunge) qui fonctionne MEME sans EnemyAnimator sur l ennemi.
    private IEnumerator RangedAttack()
    {
        if (_ei.IsDead) yield break;

        // Archer : anim d arc si un EnemyAnimator est present ; sinon mouvement de jet.
        if (_ei.EnemyType == CellContent.Enemy_BanditArcher && _anim != null)
            yield return StartCoroutine(_anim.ArcherAttackAnim(FireProjectile));
        else
            yield return StartCoroutine(ThrowLunge(FireProjectile)); // goblin lance, etc.

        // Attendre que le projectile ait ATTERRI (degats appliques → flinch du heros demarre)
        // AVANT de rendre la main. Sinon la sequence de tour passe a WaitHeroFlinchDone alors
        // que la fleche vole encore, puis le cleanup coupe le flinch → flinch rogne a distance.
        yield return StartCoroutine(WaitProjectilesLanded());
    }

    /// Mouvement de JET autonome (sans dependance a EnemyAnimator) : armement (petit recul
    /// a l oppose du heros) puis jet (elan vers le heros). Le projectile part au pic avant
    /// (onThrow). Pur deplacement du transform → marche avec le sprite actuel, sans feuille
    /// d animation. A remplacer par une vraie anim de sprites quand elles existeront.
    private IEnumerator ThrowLunge(System.Action onThrow)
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

    /// Recule vers la case revelee valide qui MAXIMISE la distance (losange) au heros.
    /// N accepte qu une case strictement plus eloignee ; sinon ne bouge pas (bloque).
    /// onResult(true) si un deplacement a eu lieu, (false) si bloque.
    private IEnumerator MoveAwayFromHero(Vector2Int heroPos, System.Action<bool> onResult)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        // Distance en CASES (Chebyshev) — coherent avec RangedTurn : un recul = +1 exactement.
        int curD = Mathf.Max(Mathf.Abs(heroPos.x - _ei.GridX), Mathf.Abs(heroPos.y - _ei.GridY));

        var dirs = new Vector2Int[]
        {
            new Vector2Int( 0, 1), new Vector2Int( 0,-1),
            new Vector2Int( 1, 0), new Vector2Int(-1, 0),
            new Vector2Int( 1, 1), new Vector2Int(-1, 1),
            new Vector2Int( 1,-1), new Vector2Int(-1,-1)
        };

        Vector2Int best = new Vector2Int(-1, -1);
        int bestD = curD; // il faut faire STRICTEMENT mieux que la distance actuelle

        foreach (var d in dirs)
        {
            int nx = _ei.GridX + d.x;
            int ny = _ei.GridY + d.y;
            if (!IsValidStep(grid, nx, ny, heroPos)) continue;

            int d2 = Mathf.Max(Mathf.Abs(heroPos.x - nx), Mathf.Abs(heroPos.y - ny));
            if (d2 > bestD) { bestD = d2; best = new Vector2Int(nx, ny); }
        }

        if (best.x < 0) { onResult?.Invoke(false); yield break; } // acule

        yield return StartCoroutine(MoveTo(best));
        onResult?.Invoke(true);
    }

    /// Case franchissable : dans la grille, revelee, pas le heros, pas un mur/montagne/eau,
    /// pas occupee par un autre ennemi. Commun approche/recul, tous contextes de grille.
    private bool IsValidStep(IGridContext grid, int nx, int ny, Vector2Int heroPos)
    {
        if (nx < 0 || ny < 0 || nx >= grid.Width || ny >= grid.Height) return false;

        Cell cell = grid.GetCell(nx, ny);
        if (cell == null || !cell.IsRevealed) return false;
        if (nx == heroPos.x && ny == heroPos.y) return false;
        if (grid is UndergroundGrid ug && !ug.IsFloor(nx, ny)) return false;
        if (cell.IsMountainReserved || cell.IsCoastWater) return false;

        foreach (var other in EnemyInstance.All)
        {
            if (other == _ei || other.IsDead) continue;
            if (other.GridX == nx && other.GridY == ny) return false;
        }
        return true;
    }

    /// Deplace l ennemi vers une case (anim de glisse + maj position grille).
    private IEnumerator MoveTo(Vector2Int cell)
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
    // Tour par tour — ennemis volants (flying melee)
    // =========================================================================
    //
    // Volant mele : pique/mord au CONTACT (adjacent uniquement). Vole VITE : plusieurs pas
    // d UNE case par tour (FlyMoveSteps, def. 2) + 1 attaque. TRAVERSE et se pose sur les
    // cases NON REVELEES et la MER ; BLOQUE par les murs de grotte et les montagnes. Pas
    // d eclaireur (revelation normale). Perception = forme dessinee (carre Chebyshev rayon R,
    // coins coupes) via InPerception. D = distance en CASES (Chebyshev).
    //
    //   hors perception  → "?"
    //   D = 1 (colle)    → attaque, puis recule (FlyMoveSteps pas) vers la distance externe
    //   D = 2            → FlyAdvanceAttackChance : avance 1 / attaque / recule 1 ; sinon orbite
    //   D = 3            → FlyOrbitChance : orbite ; sinon plonge (jusqu au contact) + attaque
    //   D > R (si R>3)   → approche puis attaque si au contact
    //
    // Orbite : se replace sur une AUTRE case, a la distance EXTERNE (FlyOrbitFarChance) ou
    // INTERNE, atteignable en <= FlyMoveSteps pas. Pas d attaque pendant l orbite.
    private IEnumerator FlyingTurn(Vector2Int heroPos, int manhattan, int cheby, int perception)
    {
        // Hors perception (forme volante) → "?"
        int dx0 = heroPos.x - _ei.GridX, dy0 = heroPos.y - _ei.GridY;
        if (!InPerception(EnemyBehaviorType.FlyingMelee, dx0, dy0, perception))
        {
            yield return StartCoroutine(
                ShowIndicatorCoroutine("?", new Color(0.4f, 0.7f, 1f)));
            yield break;
        }

        // D = 1 (colle) : attaque puis recule vers la distance externe.
        if (cheby <= 1)
        {
            Debug.Log("[Flying] " + _ei.EnemyType + " → D=1 ATTAQUE puis recul");
            yield return StartCoroutine(FlyingBite());
            yield return StartCoroutine(FlyRetreatSteps(heroPos, FlyOrbitFarDist, FlyMoveSteps));
            yield break;
        }

        // D = 2 : avance+attaque+recul (proba) sinon orbite.
        if (cheby == 2)
        {
            if (Random.value < FlyAdvanceAttackChance)
            {
                Debug.Log("[Flying] " + _ei.EnemyType + " → D=2 AVANCE+ATTAQUE+RECUL");
                yield return StartCoroutine(FlyStepTowardHero(heroPos));
                if (ChebyToHero(heroPos) <= 1)
                    yield return StartCoroutine(FlyingBite());
                yield return StartCoroutine(FlyRetreatSteps(heroPos, FlyOrbitNearDist, 1));
            }
            else
            {
                Debug.Log("[Flying] " + _ei.EnemyType + " → D=2 ORBITE");
                yield return StartCoroutine(FlyOrbit(heroPos));
            }
            yield break;
        }

        // D = 3 : orbite (proba) sinon plonge au contact + attaque.
        if (cheby == 3)
        {
            if (Random.value < FlyOrbitChance)
            {
                Debug.Log("[Flying] " + _ei.EnemyType + " → D=3 ORBITE");
                yield return StartCoroutine(FlyOrbit(heroPos));
            }
            else
            {
                Debug.Log("[Flying] " + _ei.EnemyType + " → D=3 PLONGEE+ATTAQUE");
                yield return StartCoroutine(FlyStepsTowardHero(heroPos, FlyMoveSteps));
                if (ChebyToHero(heroPos) <= 1)
                    yield return StartCoroutine(FlyingBite());
            }
            yield break;
        }

        // D > R (seulement si perception configuree > 3) : approche puis attaque au contact.
        Debug.Log("[Flying] " + _ei.EnemyType + " → APPROCHE (cheby=" + cheby + ")");
        yield return StartCoroutine(FlyStepsTowardHero(heroPos, FlyMoveSteps));
        if (ChebyToHero(heroPos) <= 1)
            yield return StartCoroutine(FlyingBite());
    }

    /// Distance en CASES (Chebyshev) de l ennemi au heros (position grille courante).
    private int ChebyToHero(Vector2Int heroPos)
        => Mathf.Max(Mathf.Abs(heroPos.x - _ei.GridX), Mathf.Abs(heroPos.y - _ei.GridY));

    /// Pique/morsure au contact : elan vers le heros avec degats au pic. Autonome (sans
    /// EnemyAnimator) via ThrowLunge → marche avec le sprite actuel. N est appele qu au contact.
    private IEnumerator FlyingBite()
    {
        if (_ei.IsDead) yield break;
        _ei.UpdateFacing();
        yield return StartCoroutine(ThrowLunge(() =>
        {
            if (!_ei.IsDead) _ei.EnemyAttackDamage();
        }));
    }

    /// Un pas d UNE case qui RAPPROCHE le plus du heros (Chebyshev), sans se poser sur le heros.
    private IEnumerator FlyStepTowardHero(Vector2Int heroPos, System.Action<bool> onResult = null)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        int curD = ChebyToHero(heroPos);
        Vector2Int best = new Vector2Int(-1, -1);
        int bestD = curD;

        foreach (var d in _dirs8)
        {
            int nx = _ei.GridX + d.x, ny = _ei.GridY + d.y;
            if (!IsFlyingLanding(grid, nx, ny, heroPos)) continue;
            int d2 = Mathf.Max(Mathf.Abs(heroPos.x - nx), Mathf.Abs(heroPos.y - ny));
            if (d2 < bestD) { bestD = d2; best = new Vector2Int(nx, ny); }
        }

        if (best.x < 0) { onResult?.Invoke(false); yield break; }
        yield return StartCoroutine(MoveTo(best));
        onResult?.Invoke(true);
    }

    /// Jusqu a maxSteps pas vers le heros. S arrete au contact (l attaque suit) ou si bloque.
    private IEnumerator FlyStepsTowardHero(Vector2Int heroPos, int maxSteps)
    {
        for (int s = 0; s < maxSteps; s++)
        {
            if (ChebyToHero(heroPos) <= 1) yield break; // au contact → on laisse la place a l attaque
            bool moved = false;
            yield return StartCoroutine(FlyStepTowardHero(heroPos, r => moved = r));
            if (!moved) yield break;
        }
    }

    /// Jusqu a maxSteps pas qui ELOIGNENT vers targetDist (cases, Chebyshev). Stoppe une fois
    /// la distance atteinte ou si aucun pas n ameliore.
    private IEnumerator FlyRetreatSteps(Vector2Int heroPos, int targetDist, int maxSteps)
    {
        for (int s = 0; s < maxSteps; s++)
        {
            if (ChebyToHero(heroPos) >= targetDist) yield break;
            bool moved = false;
            yield return StartCoroutine(FlyStepToBand(heroPos, targetDist, r => moved = r));
            if (!moved) yield break;
        }
    }

    /// Un pas d UNE case qui rapproche la distance au heros de la bande targetDist (Chebyshev).
    /// N accepte qu un pas qui AMELIORE strictement l ecart a la bande ; sinon ne bouge pas.
    /// Depart aleatoire entre candidats egaux → variete d orbite.
    private IEnumerator FlyStepToBand(Vector2Int heroPos, int targetDist, System.Action<bool> onResult = null)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        int curErr = Mathf.Abs(ChebyToHero(heroPos) - targetDist);
        var cands = new List<Vector2Int>();
        int bestErr = curErr;

        foreach (var d in _dirs8)
        {
            int nx = _ei.GridX + d.x, ny = _ei.GridY + d.y;
            if (!IsFlyingLanding(grid, nx, ny, heroPos)) continue;
            int nd = Mathf.Max(Mathf.Abs(heroPos.x - nx), Mathf.Abs(heroPos.y - ny));
            int err = Mathf.Abs(nd - targetDist);
            if (err < bestErr) { bestErr = err; cands.Clear(); cands.Add(new Vector2Int(nx, ny)); }
            else if (err == bestErr && err < curErr) cands.Add(new Vector2Int(nx, ny));
        }

        if (cands.Count == 0) { onResult?.Invoke(false); yield break; }
        var pick = cands[Random.Range(0, cands.Count)];
        yield return StartCoroutine(MoveTo(pick));
        onResult?.Invoke(true);
    }

    /// Orbite : vise la distance externe (FlyOrbitFarChance) ou interne, choisit une case
    /// ALEATOIRE a cette distance atteignable en <= FlyMoveSteps pas, et s y rend (chemin BFS).
    private IEnumerator FlyOrbit(Vector2Int heroPos)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) yield break;

        int targetDist = (Random.value < FlyOrbitFarChance) ? FlyOrbitFarDist : FlyOrbitNearDist;

        Dictionary<Vector2Int, Vector2Int> parent;
        var reach = FlyingReachable(grid, heroPos, FlyMoveSteps, out parent);
        if (reach.Count == 0) yield break;

        // Candidats exactement a la distance cible ; sinon, les plus proches de la cible.
        var atTarget = new List<Vector2Int>();
        var fallback = new List<Vector2Int>();
        int bestErr = int.MaxValue;
        foreach (var c in reach)
        {
            int cd = Mathf.Max(Mathf.Abs(heroPos.x - c.x), Mathf.Abs(heroPos.y - c.y));
            if (cd == targetDist) atTarget.Add(c);
            int err = Mathf.Abs(cd - targetDist);
            if (err < bestErr) { bestErr = err; fallback.Clear(); fallback.Add(c); }
            else if (err == bestErr) fallback.Add(c);
        }

        var pool = atTarget.Count > 0 ? atTarget : fallback;
        if (pool.Count == 0) yield break;
        var dest = pool[Random.Range(0, pool.Count)];

        yield return StartCoroutine(FlyFollowPath(dest, parent));
    }

    /// Cases d atterrissage atteignables en <= maxSteps pas de vol (BFS 8-directions sur
    /// terrain franchissable). Remplit parent pour reconstruire le chemin. Chaque case
    /// retournee est un atterrissage VALIDE (ni heros, ni autre ennemi, ni mur/montagne).
    private List<Vector2Int> FlyingReachable(
        IGridContext grid, Vector2Int heroPos, int maxSteps,
        out Dictionary<Vector2Int, Vector2Int> parent)
    {
        var start = new Vector2Int(_ei.GridX, _ei.GridY);
        var steps = new Dictionary<Vector2Int, int> { { start, 0 } };
        parent = new Dictionary<Vector2Int, Vector2Int>();
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(start);
        var landings = new List<Vector2Int>();

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            int s = steps[cur];
            if (s >= maxSteps) continue;

            foreach (var d in _dirs8)
            {
                var np = new Vector2Int(cur.x + d.x, cur.y + d.y);
                if (steps.ContainsKey(np)) continue;
                // On ne traverse que par des cases d atterrissage valides → jamais au-dessus
                // du heros ou d un autre ennemi ; se pose librement sur mer / non revele.
                if (!IsFlyingLanding(grid, np.x, np.y, heroPos)) continue;
                steps[np] = s + 1;
                parent[np] = cur;
                queue.Enqueue(np);
                landings.Add(np);
            }
        }
        return landings;
    }

    /// Anime le deplacement le long du chemin BFS reconstruit (start → dest), un pas a la fois.
    private IEnumerator FlyFollowPath(Vector2Int dest, Dictionary<Vector2Int, Vector2Int> parent)
    {
        var path = new List<Vector2Int>();
        var start = new Vector2Int(_ei.GridX, _ei.GridY);
        var cur = dest;
        int guard = 0;
        while (cur != start && guard++ < 64)
        {
            path.Add(cur);
            if (!parent.TryGetValue(cur, out var p)) yield break; // chemin casse
            cur = p;
        }
        path.Reverse();
        foreach (var step in path)
            yield return StartCoroutine(MoveTo(step));
    }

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
    private bool IsFlyingLanding(IGridContext grid, int x, int y, Vector2Int heroPos)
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
    // Tour d ENQUÊTE — touché à distance sans nous avoir repérés
    // =========================================================================
    //
    // « ! » surpris (pas d alerte), puis 50/50 : FUIR l origine du tir, ou ENQUÊTER vers elle.
    // En enquêtant, si on se déplace et qu on voit le héros → « ! » + alerte, fin du tour (on a
    // déjà bougé). Bloqué (aucune case valide dans la direction voulue) → juste « ! », on subit.
    // Déplacement = celui du type (mêlée/ranged 1 case ; volant FlyMoveSteps). Un seul tour.
    private IEnumerator InvestigationTurn(Vector2Int heroPos)
    {
        // Le « ! » surpris (orange, couleur enquête) a DÉJÀ été affiché à l intro par le
        // TurnManager (ShowIntroIndicatorAndWait, pendant le shake). On ne le remontre pas ici.

        Vector2Int origin = _shotOrigin;
        bool investigate = Random.value >= 0.5f; // 50% fuir / 50% enquêter

        bool moved = false;
        yield return StartCoroutine(InvestigationMove(origin, investigate, r => moved = r));

        // Si on a ENQUÊTÉ et bougé : voit-on le héros maintenant ? → « ! » ROUGE de rencontre
        // (repérage), fin du tour.
        if (investigate && moved)
        {
            int dx = heroPos.x - _ei.GridX, dy = heroPos.y - _ei.GridY;
            if (InPerception(Behavior, dx, dy, PerceptionRadius))
                yield return StartCoroutine(ShowAlertIndicatorAndWait());
        }
        // Fuir, ou bloqué, ou pas vu : rien d autre. (Pas d attaque : on ne sait pas où on est.)
    }

    /// Un déplacement d enquête selon le type : volant = jusqu à FlyMoveSteps pas (règles de vol) ;
    /// sol (mêlée/ranged) = 1 pas sur case révélée. toward=true → vers l origine, false → fuir.
    private IEnumerator InvestigationMove(Vector2Int refCell, bool toward, System.Action<bool> onResult)
    {
        if (Behavior == EnemyBehaviorType.FlyingMelee)
        {
            bool movedAny = false;
            for (int s = 0; s < FlyMoveSteps; s++)
            {
                bool moved = false;
                yield return StartCoroutine(FlyStepRef(refCell, toward, r => moved = r));
                if (moved) movedAny = true; else break;
            }
            onResult?.Invoke(movedAny);
            yield break;
        }

        bool movedGround = false;
        yield return StartCoroutine(GroundStepRef(refCell, toward, r => movedGround = r));
        onResult?.Invoke(movedGround);
    }

    /// Un pas au SOL (mêlée/ranged) vers (toward) ou loin (!toward) d une case de référence,
    /// sur cases révélées franchissables. Renvoie true si bougé.
    private IEnumerator GroundStepRef(Vector2Int refCell, bool toward, System.Action<bool> onResult)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        int curDist = Mathf.Abs(refCell.x - _ei.GridX) + Mathf.Abs(refCell.y - _ei.GridY);
        Vector2Int best = new Vector2Int(-1, -1);
        int bestDist = curDist;

        foreach (var d in _dirs8)
        {
            int nx = _ei.GridX + d.x, ny = _ei.GridY + d.y;
            if (!GroundWalkable(grid, nx, ny)) continue;
            int nd = Mathf.Abs(refCell.x - nx) + Mathf.Abs(refCell.y - ny);
            bool better = toward ? (nd < bestDist) : (nd > bestDist);
            if (better) { bestDist = nd; best = new Vector2Int(nx, ny); }
        }

        if (best.x < 0) { onResult?.Invoke(false); yield break; }
        yield return StartCoroutine(MoveTo(best));
        onResult?.Invoke(true);
    }

    /// Un pas VOLANT vers/loin d une case de référence (règles de vol). Renvoie true si bougé.
    private IEnumerator FlyStepRef(Vector2Int refCell, bool toward, System.Action<bool> onResult)
    {
        var grid = ActiveGrid.Current;
        if (grid == null) { onResult?.Invoke(false); yield break; }

        int curD = Mathf.Max(Mathf.Abs(refCell.x - _ei.GridX), Mathf.Abs(refCell.y - _ei.GridY));
        Vector2Int best = new Vector2Int(-1, -1);
        int bestD = curD;

        foreach (var d in _dirs8)
        {
            int nx = _ei.GridX + d.x, ny = _ei.GridY + d.y;
            if (!IsFlyingLanding(grid, nx, ny, refCell)) continue;
            int nd = Mathf.Max(Mathf.Abs(refCell.x - nx), Mathf.Abs(refCell.y - ny));
            bool better = toward ? (nd < bestD) : (nd > bestD);
            if (better) { bestD = nd; best = new Vector2Int(nx, ny); }
        }

        if (best.x < 0) { onResult?.Invoke(false); yield break; }
        yield return StartCoroutine(MoveTo(best));
        onResult?.Invoke(true);
    }

    /// Case franchissable au SOL (mêlée/ranged) : révélée, pas mur grotte / montagne / mer,
    /// pas occupée par un autre ennemi ni par le héros.
    private bool GroundWalkable(IGridContext grid, int x, int y)
    {
        if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) return false;
        Cell cell = grid.GetCell(x, y);
        if (cell == null || !cell.IsRevealed) return false;
        if (grid is UndergroundGrid ug && !ug.IsFloor(x, y)) return false;
        if (cell.IsMountainReserved || cell.IsCoastWater) return false;
        foreach (var other in EnemyInstance.All)
            if (other != _ei && !other.IsDead && other.GridX == x && other.GridY == y) return false;
        var hero = HeroController.Instance;
        if (hero != null && hero.GridPosition.x == x && hero.GridPosition.y == y) return false;
        return true;
    }

    /// Couleur du « ! » surpris (réglable globalement). Défaut = rouge de l alerte.
    private Color StartledColor()
    {
        var db = EnemyDatabase.Instance;
        return db != null ? db.investigationStartledColor : new Color(1f, 0.2f, 0.2f);
    }

    // =========================================================================
    // Futurs comportements (squelette)
    // =========================================================================

    // FUTUR - EnemyRoamingSystem lira territoryRadius et perceptionRadius
    // FUTUR - EnemyTrait flags pour comportements bonus (CanFlee, BreaksTrees...)

}
