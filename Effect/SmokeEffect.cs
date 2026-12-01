using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// SmokeEffect - Fumigene deposable (lance a distance, mode Thrown). A l'atterrissage, cree un
/// nuage sur une zone 1x1 ou 3x3 (toggle Inspector) centree sur la case cible.
///
/// EFFET : tout ennemi (y compris VOLANT) dont la case est DANS la fumee est AVEUGLE (perte de
/// perception) -> a son tour il reste passif ("?"). Et le HEROS dans la fumee est DISSIMULE :
/// plus aucun ennemi ne le percoit, ou qu'il se trouve sur la grille.
///
/// ─── CHANTIER ③ 3c : DEUX STATUTS, PLUS DEUX INTERROGATIONS DE ZONE ───
///
/// Avant, ces deux effets se lisaient sur la POSITION, via SmokeEffect.IsBlinded(x,y) et
/// SmokeEffect.IsHeroHidden(), interroges depuis TurnManager (3 sites) et EnemyBehaviour
/// (2 sites). Personne n'« etait » aveugle : on l'etait tant qu'on se tenait dans la fumee.
/// Consequence : aucun sort, aucune fleche, aucune malediction ne pouvait aveugler sans
/// poser un nuage de fumee.
///
/// Maintenant, la fumee POSE deux statuts et les RETIRE :
///
///     ennemi dans la fumee -> statut « cecite »        (StatusHolder.BlocksPerception)
///     heros  dans la fumee -> statut « dissimulation » (StatusHolder.HeroIsHidden)
///
/// C'etaient bien DEUX mecaniques melangees dans une seule fonction : la fumee ne rend pas
/// les ennemis aveugles a distance, elle CACHE le heros. L'une est un etat de l'ennemi,
/// l'autre un etat du heros.
///
/// La ZONE reste l'autorite du nuage — c'est elle qui dit qui est dedans — mais elle n'est
/// plus la reponse a « cette creature percoit-elle ». Ce fichier est desormais le seul a
/// consulter _cells ; TurnManager et EnemyBehaviour ne referencent plus SmokeEffect du tout.
///
/// Les statuts sont SANS DUREE (durationTurns = 0, voir StatusCatalog) et pilotes par la
/// position : poses a l'entree, retires a la sortie et a la dissipation. Le comportement en
/// jeu est donc inchange — sortir du nuage rend la vue immediatement, comme avant.
///
/// DEUX NUAGES QUI SE CHEVAUCHENT : le retrait ne se fait jamais en aveugle. Refresh()
/// RE-INTERROGE IsBlinded, donc une case encore couverte par une AUTRE fumee garde son
/// statut quand la premiere se dissipe.
///
/// DUREE : _durationTurns tours ennemis (decrementes par BattlefieldEffectRegistry.TickAll,
/// branche dans TurnManager). Dissipation a 0. Filet temps-reel anti-fumee persistante.
///
/// VISUEL : filtre gris quasi-opaque, UN quad par case (espacement de la grille respecte),
/// anime en pulsation clair<->fonce. Procedural : aucun sprite a fournir.
/// </summary>
public class SmokeEffect : DeployableEffect
{
    [Header("Zone")]
    [Tooltip("Vrai = 3x3 (centre + 8 voisines). Faux = 1x1 (case cible seule).")]
    [SerializeField] private bool _zone3x3 = true;

    [Header("Duree")]
    [Tooltip("Nombre de tours ennemis d'aveuglement avant dissipation.")]
    [SerializeField, Min(1)] private int _durationTurns = 3;

    [Header("Visuel (filtre gris anime, par case)")]
    [SerializeField] private Color _grayDark = new Color(0.12f, 0.12f, 0.14f, 1f);
    [SerializeField] private Color _grayLight = new Color(0.34f, 0.34f, 0.38f, 1f);
    [Tooltip("Opacite du filtre (quasi opaque).")]
    [SerializeField, Range(0f, 1f)] private float _alpha = 0.9f;
    [Tooltip("Vitesse de pulsation clair<->fonce.")]
    [SerializeField, Range(0.1f, 4f)] private float _pulseSpeed = 1.1f;
    [Tooltip("Taille du filtre par case (fraction de la case, <1 pour respecter l'espacement).")]
    [SerializeField, Range(0.5f, 1f)] private float _cellFill = 0.92f;
    [Tooltip("Ordre de tri surface : AU-DESSUS des persos (heros/ennemis ~15) pour qu'ils soient " +
             "DANS le brouillard, mais SOUS les indicateurs '?/!' (20) qui restent visibles.")]
    [SerializeField] private int _sortingOrderSurface = 18;
    [SerializeField] private int _sortingOrderCave = 17;

    [Header("Securite")]
    [Tooltip("Duree max en secondes reelles (filet anti-fumee persistante hors combat).")]
    [SerializeField, Min(2f)] private float _maxLifetimeSeconds = 25f;

    private int _turnsLeft;
    private float _spawnTime;
    private readonly List<SpriteRenderer> _quads = new List<SpriteRenderer>();
    private readonly HashSet<(int, int)> _cells = new HashSet<(int, int)>();
    private static Sprite _sharedSprite;

    // Registre statique des fumees actives (pour IsBlinded).
    private static readonly List<SmokeEffect> _active = new List<SmokeEffect>();

    protected override void OnDeployed()
    {
        _turnsLeft = Mathf.Max(1, _durationTurns);
        _spawnTime = Time.time;
        BuildCells();
        BuildQuads();
        if (!_active.Contains(this)) _active.Add(this);

        // La fumee apparait : poser « cecite » sur les ennemis deja dedans et
        // « dissimulation » sur le heros s'il y est. RefreshAll re-interroge la
        // zone pour tout le monde, donc il couvre aussi le cas du nuage pose
        // PAR-DESSUS un autre.
        RefreshAll();
        AnnounceSurpriseToEnemiesInside();
    }

    /// <summary>Des l'apparition de la fumee, les ennemis deja DANS la zone ont leur surprise
    /// violette immediatement (sans attendre leur tour).</summary>
    private void AnnounceSurpriseToEnemiesInside()
    {
        var all = EnemyInstance.All;
        if (all == null) return;
        for (int i = 0; i < all.Count; i++)
        {
            var e = all[i];
            if (e == null || e.IsDead) continue;
            if (!_cells.Contains((e.GridX, e.GridY))) continue;
            var beh = e.GetComponent<EnemyBehaviour>();
            if (beh != null) beh.ShowSmokeSurprise();
        }
    }

    // =========================================================================
    // Synchronisation zone -> statuts (chantier ③ 3c)
    //
    // Trois declencheurs, et trois seulement :
    //   - une fumee apparait ou se dissipe  -> RefreshAll()
    //   - un ennemi change de case          -> Refresh(enemy), depuis
    //                                          EnemyInstance.SetGridPosition
    //   - le heros change de case           -> RefreshHero(), depuis
    //                                          HeroController.SetGridPosition
    //
    // Pas de balayage par tour : rien ne peut entrer ou sortir d'un nuage sans
    // passer par l'un de ces trois evenements. C'est aussi pour cela que les
    // ecritures directes de _gridPos dans HeroController ont ete routees par
    // SetGridPosition — sans quoi la dissimulation n'aurait jamais ete posee lors
    // d'un deplacement normal.
    // =========================================================================

    /// <summary>
    /// Aligne le statut « cecite » d'UN ennemi sur la zone. Appele quand cet
    /// ennemi change de case, et pour chacun quand une fumee nait ou se dissipe.
    /// </summary>
    public static void Refresh(EnemyInstance enemy)
    {
        if (enemy == null) return;

        // Re-interrogation de la zone : c'est ce qui rend le retrait correct quand
        // deux nuages se chevauchent. Si une autre fumee couvre encore la case, le
        // statut reste.
        bool inSmoke = !enemy.IsDead && IsBlinded(enemy.GridX, enemy.GridY);

        if (inSmoke)
        {
            var holder = StatusHolder.For(enemy.gameObject);
            if (holder != null) holder.Apply(StatusCatalog.CeciteData);
        }
        else
        {
            // Lecture seule : ne pas creer de porteur pour un ennemi qui n'a jamais
            // rien subi.
            var holder = enemy.GetComponent<StatusHolder>();
            if (holder != null) holder.Remove(StatusCatalog.Cecite);
        }
    }

    /// <summary>Aligne le statut « dissimulation » du heros sur la zone.</summary>
    public static void RefreshHero()
    {
        var hero = HeroController.Instance;
        if (hero == null) return;

        if (IsBlinded(hero.GridPosition.x, hero.GridPosition.y))
        {
            var holder = StatusHolder.Hero;
            if (holder != null) holder.Apply(StatusCatalog.DissimulationData);
        }
        else
        {
            var holder = hero.GetComponent<StatusHolder>();
            if (holder != null) holder.Remove(StatusCatalog.Dissimulation);
        }
    }

    /// <summary>
    /// Re-evalue tout le monde contre les fumees actives. Appele quand une fumee
    /// nait ou se dissipe — les deux seuls moments ou l'etat de plusieurs
    /// creatures peut changer d'un coup sans qu'aucune n'ait bouge.
    /// </summary>
    public static void RefreshAll()
    {
        var all = EnemyInstance.All;
        if (all != null)
        {
            // Copie defensive : Apply publie OnStatusChanged, et un abonne pourrait
            // toucher a la liste.
            var snapshot = all.ToArray();
            for (int i = 0; i < snapshot.Length; i++) Refresh(snapshot[i]);
        }
        RefreshHero();
    }

    private void BuildCells()
    {
        _cells.Clear();
        Vector2Int center = Cell;
        int r = _zone3x3 ? 1 : 0;
        for (int dx = -r; dx <= r; dx++)
            for (int dy = -r; dy <= r; dy++)
                _cells.Add((center.x + dx, center.y + dy));
    }

    private void BuildQuads()
    {
        EnsureSprite();
        var grid = ActiveGrid.Current;
        float step = grid != null ? grid.CellStep : GridGeometry.CellStep;
        int order = (Layer == GridLayer.Underground) ? _sortingOrderCave : _sortingOrderSurface;

        foreach (var (cx, cy) in _cells)
        {
            Vector3 wpos = grid != null ? grid.GridToWorld(cx, cy) : new Vector3(cx * step, cy * step, 0f);
            wpos.z = -0.3f;

            var go = new GameObject("SmokeCell");
            go.transform.SetParent(transform, false);
            go.transform.position = wpos;
            go.transform.localScale = new Vector3(step * _cellFill, step * _cellFill, 1f);

            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = _sharedSprite;
            sr.sortingLayerName = "CellContent";
            sr.sortingOrder = order;
            Color c = _grayDark; c.a = _alpha; sr.color = c;
            _quads.Add(sr);
        }
    }

    private void Update()
    {
        // Pulsation clair <-> fonce.
        float t = (Mathf.Sin(Time.time * _pulseSpeed * Mathf.PI) + 1f) * 0.5f;
        Color c = Color.Lerp(_grayDark, _grayLight, t);
        c.a = _alpha;
        for (int i = 0; i < _quads.Count; i++)
            if (_quads[i] != null) _quads[i].color = c;

        // Filet de securite temps reel (si jamais ticke, ex. hors combat).
        if (Time.time - _spawnTime > _maxLifetimeSeconds) Dissipate();
    }

    /// <summary>Appele une fois par tour ennemi (BattlefieldEffectRegistry.TickAll).</summary>
    public override void OnTurnTick()
    {
        _turnsLeft--;
        if (_turnsLeft <= 0) Dissipate();
    }

    private void Dissipate()
    {
        // ORDRE IMPORTANT : se retirer des fumees actives AVANT de rafraichir, pour
        // que IsBlinded ne compte plus ce nuage-ci. Sinon le statut resterait pose
        // sur tout le monde.
        _active.Remove(this);
        RefreshAll();
        Remove(); // desenregistre du registre + Destroy(gameObject) -> detruit les quads enfants
    }

    private void OnDestroy()
    {
        // Filet : une fumee detruite autrement que par Dissipate (regeneration de
        // grille via BattlefieldEffectRegistry.ClearAll, chargement de scene) ne
        // doit pas laisser des creatures aveugles pour toujours.
        //
        // _active.Remove renvoie vrai seulement si ce nuage y etait encore, donc on
        // ne rafraichit pas deux fois apres Dissipate.
        if (_active.Remove(this)) RefreshAll();
    }

    /// <summary>
    /// Une case est-elle couverte par une fumee active (sur le calque de grille actif) ?
    ///
    /// ATTENTION : c'est une question de ZONE, plus la reponse a « cette creature
    /// percoit-elle ». Depuis la 3c, cette methode ne sert qu'a Refresh/RefreshHero
    /// ci-dessus pour poser et retirer les statuts. Les consommateurs
    /// (TurnManager, EnemyBehaviour) interrogent EnemyInstance.IsBlinded et
    /// StatusHolder.HeroIsHidden — ne pas les ramener ici, sinon un sort de cecite
    /// sans fumee redeviendrait impossible.
    ///
    /// DETTE CONNUE : le filtre sur ActiveGrid.Layer rend ce test dependant du
    /// calque COURANT, donc une fumee posee en grotte cesse de couvrir ses cases si
    /// on remonte en surface, et les recouvre en redescendant. Le symptome a
    /// disparu du jeu — le statut est porte par la creature, il ne se relit pas —
    /// mais le defaut est toujours la si quelqu'un appelle cette methode pendant un
    /// changement de calque. A traiter avec le chantier ⑧.
    /// </summary>
    public static bool IsBlinded(int x, int y)
    {
        if (_active.Count == 0) return false;
        var layer = ActiveGrid.Layer;
        for (int i = 0; i < _active.Count; i++)
        {
            var s = _active[i];
            if (s == null) continue;
            if (s.Layer != layer) continue;
            if (s._cells.Contains((x, y))) return true;
        }
        return false;
    }

    // IsHeroHidden() a ete SUPPRIMEE en 3c. Elle repondait « le heros est-il dans
    // une fumee », ce qui melangeait la cause (le nuage) et l'effet (le heros n'est
    // plus percu). La question se pose maintenant au heros lui-meme :
    //
    //     StatusHolder.HeroIsHidden
    //
    // ce qui permettra a une cape ou a un sort de dissimuler sans fumee. Les trois
    // appels de TurnManager et celui de EnemyBehaviour ont ete migres ; plus rien
    // dans le projet ne referencait cette methode.

    private static void EnsureSprite()
    {
        if (_sharedSprite != null) return;
        var tex = new Texture2D(4, 4);
        var px = new Color[16];
        for (int i = 0; i < 16; i++) px[i] = Color.white;
        tex.SetPixels(px); tex.Apply();
        _sharedSprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
    }
}
