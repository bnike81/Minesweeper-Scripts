using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Chantier ⑥ — 6k2 : le rideau du monde des morts.
///
/// Ce n est PAS un balayage. Tout l ecran s obscurcit EN MEME TEMPS : une seule
/// courbe de transparence pilote le voile, le sol du limbe, les skulls et le HUD.
/// Aucun element n a de depart decale, aucune progression ne part d un bord.
///
/// Trois etages, tous au-dessus du monde (l ordre de tri le plus haut du jeu est
/// 20, le fond commence a 100) :
///   • le FOND — une nappe d UNE SEULE couleur unie, fixee a la camera, qui
///     eteint le monde des vivants. Ce n est plus qu un fond : il ne porte plus
///     de tuile.
///   • la GRILLE DU MONDE DES MORTS — les tuiles de limbe, une par case, sur
///     TOUT le decouvert : l union des cases revelees en surface et du sol connu
///     en grotte, repliees sur UNE seule grille (meme projection, meme hauteur,
///     le decalage propre a la grotte est ignore). La tuile d une case est
///     choisie par (x * 31 + y * 17) % 4, le procede de GroundVariantSystem :
///     la case (12,7) montre toujours la meme tuile, a chaque mort et au scroll.
///   • les SKULLS — un par case de mort, par-dessus la grille.
///
/// LE SCROLL n est pas ecrit ici : CameraController fait deja defiler la colonne
/// a la molette, meme a temps gele. On peint la carte aux vraies coordonnees, la
/// camera la parcourt. A l ouverture on la recentre sur la derniere mort.
///
/// Tout joue en temps REEL : le monde est gele (timeScale = 0) quand le rideau
/// monte, donc WaitForSecondsRealtime et Time.unscaledDeltaTime, jamais
/// Time.deltaTime.
///
/// A POSER DANS LA SCENE : un GameObject portant ce composant, avec les 4 tuiles
/// de sol et les 2 skulls. Sans lui, la mort se deroule quand meme — la sequence
/// le dit en console et passe au game over sans rideau.
/// </summary>
public class GameOverCurtain : MonoBehaviour
{
    public static GameOverCurtain Instance { get; private set; }

    /// <summary>
    /// 6k4 : emis quand la montee du rideau est TERMINEE (le monde des morts est
    /// en place). L ecran de game over s y abonne pour n apparaitre qu apres, et
    /// non par-dessus le monde encore visible.
    /// </summary>
    public static event System.Action RideauEnPlace;

    // =========================================================================
    // Inspector
    // =========================================================================

    [Header("═══ Intervalle avant le rideau ═══")]
    [Tooltip("Temps ou RIEN ne se passe, apres la chute et avant que le voile " +
             "commence : le corps au sol, le monde immobile. En secondes reelles.")]
    [SerializeField, Range(0f, 5f)] private float _intervalleAvantRideau = 1f;

    [Header("═══ Le voile ═══")]
    [Tooltip("Couleur de la nappe qui eteint le monde des vivants.")]
    [SerializeField] private Color _voileCouleur = new Color(0.02f, 0.02f, 0.04f, 1f);

    [Tooltip("Duree de la montee, en secondes reelles. C est la VITESSE du voile : " +
             "plus c est court, plus il s installe vite.")]
    [SerializeField, Range(0.1f, 8f)] private float _voileDuree = 1.2f;

    [Tooltip("Opacite au premier instant. 0 = parfaitement transparent.")]
    [SerializeField, Range(0f, 1f)] private float _voileOpaciteDepart = 0f;

    [Tooltip("Opacite atteinte a la fin. 1 = le monde des vivants est totalement " +
             "cache. Un peu moins le laisse devine dessous.")]
    [SerializeField, Range(0f, 1f)] private float _voileOpaciteFin = 1f;

    [Tooltip("Cases de marge paves au-dela du cadre visible, pour qu aucun bord " +
             "n apparaisse.")]
    [SerializeField, Range(0, 12)] private int _marge = 3;

    [Header("═══ Sol du limbe — 4 tuiles ═══")]
    [Tooltip("Les tuiles de sol du game over. La case choisit la sienne de facon " +
             "stable : elle montre toujours la meme, a chaque mort et au scroll.")]
    [SerializeField] private Sprite[] _solLimbe = new Sprite[4];

    [Header("═══ Comportement du sol — probabilites par zone ═══")]
    [Tooltip("Graine du tirage. Stable par case ; change-la pour un autre agencement " +
             "du meme ensemble de tuiles.")]
    [SerializeField] private int _solSeed = 1;

    [Tooltip("Jusqu a cette distance du bord de la zone decouverte : palier " +
             "« intermediaire ». Au-dela : « centre ». Le bord est a distance 1.")]
    [SerializeField, Range(1, 6)] private int _distanceCentre = 3;

    [Tooltip("Poids relatifs des 4 tuiles sur le BORD de la zone (cases touchant " +
             "l inconnu). Les poids sont relatifs : ils n ont pas besoin de sommer a 1.")]
    [SerializeField] private float _poidsBord1 = 0.10f;
    [SerializeField] private float _poidsBord2 = 0.45f;
    [SerializeField] private float _poidsBord3 = 0.35f;
    [SerializeField] private float _poidsBord4 = 0.10f;

    [Tooltip("Poids des 4 tuiles en zone INTERMEDIAIRE.")]
    [SerializeField] private float _poidsMid1 = 0.35f;
    [SerializeField] private float _poidsMid2 = 0.25f;
    [SerializeField] private float _poidsMid3 = 0.25f;
    [SerializeField] private float _poidsMid4 = 0.15f;

    [Tooltip("Poids des 4 tuiles au CENTRE des zones (loin du bord).")]
    [SerializeField] private float _poidsCentre1 = 0.60f;
    [SerializeField] private float _poidsCentre2 = 0.15f;
    [SerializeField] private float _poidsCentre3 = 0.10f;
    [SerializeField] private float _poidsCentre4 = 0.15f;

    [Header("═══ Skull ═══")]
    [Tooltip("Skull pose quand la chute regardait a DROITE.")]
    [SerializeField] private Sprite _skullDroite;
    [Tooltip("Skull pose quand la chute regardait a GAUCHE.")]
    [SerializeField] private Sprite _skullGauche;

    [Header("═══ HUD ═══")]
    [Tooltip("Laisser VIDE : les canvas de l interface sont trouves tout seuls et " +
             "s effacent sur la meme courbe. A renseigner seulement pour ne faire " +
             "disparaitre qu un groupe precis.")]
    [SerializeField] private CanvasGroup _hudGroupe;

    [Header("═══ Tri ═══")]
    [SerializeField] private string _coucheDeTri = "CellContent";
    [Tooltip("Le plus haut ordre pose par le jeu est 20 — 100 passe donc devant tout.")]
    [SerializeField] private int _ordreVoile = 100;

    // =========================================================================
    // Etat
    // =========================================================================

    private GameObject _racine;
    private readonly List<SpriteRenderer> _aTeindre = new List<SpriteRenderer>();
    private readonly List<CanvasGroup> _hudTrouves = new List<CanvasGroup>();
    private readonly List<float> _hudAlphasOrigine = new List<float>();
    private Coroutine _montee;
    private Camera _cam;
    private GameObject _highGridCache;      // le calque plateau masque pendant le rideau
    private bool _highGridEtaitActif;
    private static Sprite _nappe;      // sprite blanc 1x1 unite, partage

    /// <summary>
    /// 6k2b — LA correction.
    ///
    /// Camera.main ne vaut quelque chose que si une camera porte le tag
    /// « MainCamera ». HeroController ne s y fie pas : il ecrit trois fois
    /// « Camera.main ?? FindObjectOfType&lt;Camera&gt;() ». Moi je m y etais fie, et
    /// quand Camera.main est nul le rideau renoncait — l intervalle passait, et
    /// rien ne montait. Meme repli que le reste du projet, donc.
    /// </summary>
    private Camera Cam()
    {
        if (_cam != null) return _cam;
        _cam = Camera.main ?? FindObjectOfType<Camera>();
        return _cam;
    }

    /// <summary>Le rideau est-il en place (en train de monter, ou monte) ?</summary>
    public bool EstEnPlace => _racine != null;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    private void OnEnable() => EventBus.Subscribe<OnRunStarted>(OnRunStarted);
    private void OnDisable() => EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);

    private void OnRunStarted(OnRunStarted e)
    {
        DeathRegistry.Vider();
        Retirer("nouvelle partie");
    }

    private void LateUpdate()
    {
        // Le voile reste centre sur la camera. Inutile tant que rien ne bouge,
        // indispensable des que la carte se scrollera.
        if (_racine == null || _voile == null) return;
        var cam = Cam();
        if (cam == null) return;
        var p = cam.transform.position;
        _voile.position = new Vector3(p.x, p.y, 0f);
    }

    private Transform _voile;

    // =========================================================================
    // Monter
    // =========================================================================

    /// <summary>
    /// Construit le rideau et lance sa montee. Appele par la sequence de mort
    /// APRES l intervalle, et sans attendre : la coroutine fait le reste.
    /// </summary>
    public void Monter()
    {
        if (_racine != null) return;   // deja la

        var cam = Cam();
        if (cam == null)
        {
            Debug.LogWarning("<color=#FFAA00>[Rideau]</color> Aucune camera dans la scene " +
                             "(ni Camera.main, ni aucune autre) — pas de rideau.");
            return;
        }

        _racine = new GameObject("RideauGameOver");
        _aTeindre.Clear();

        float demiH = cam.orthographicSize;
        float demiL = demiH * cam.aspect;
        var centre = cam.transform.position;
        float pas = GridGeometry.CellStep;

        // ─── 1. Le FOND : une seule couleur unie, fixee a la camera, derriere ───
        // Il ne porte plus de tuile. La marge le fait deborder du cadre pour qu il
        // reste plein meme quand la camera glisse (scroll) ou lisse son mouvement.
        var fond = NouveauRenderer("Fond", _ordreVoile);
        fond.sprite = Nappe();
        fond.color = Teinte(_voileCouleur, _voileOpaciteDepart);
        fond.transform.position = new Vector3(centre.x, centre.y, 0f);
        fond.transform.localScale = new Vector3(
            (demiL + _marge * pas) * 2f, (demiH + _marge * pas) * 2f, 1f);
        _voile = fond.transform;

        // ─── 2. La GRILLE DU MONDE DES MORTS : tout le decouvert, repliee ───
        // Une seule projection (GridGeometry.CellToWorld) pour surface ET grotte :
        // le decalage vertical propre a la grotte est ignore, donc (12,7) en
        // surface et (12,7) en grotte tombent a la MEME place. C est le repliement.
        int tuilesPosees = 0;
        var cases = CollecterCasesDecouvertes();
        if (!AuMoinsUneTuile())
            Debug.LogWarning("<color=#FFAA00>[Rideau]</color> Aucune tuile de sol limbe " +
                             "renseignee — le fond monte seul. Renseigne « Sol du limbe ».");
        else if (cases.Count == 0)
            Debug.LogWarning("<color=#FFAA00>[Rideau]</color> Aucune case decouverte a " +
                             "peindre — la grille du monde des morts est vide pour l instant.");
        else
            foreach (var c in cases)
            {
                var s = TuilePour(c.x, c.y, cases);
                if (s == null) continue;
                var sr = NouveauRenderer($"Sol_{c.x}_{c.y}", _ordreVoile + 1);
                sr.sprite = s;
                sr.color = Teinte(Color.white, _voileOpaciteDepart);
                sr.transform.position = GridGeometry.CellToWorld(c.x, c.y);
                // Taille = CellSize (1 case), PAS CellStep : l interstice entre cases
                // reapparait, exactement comme dans les grilles du jeu. C etait le
                // « damier en continuite » — les tuiles couvraient tout le pas.
                AjusterAUneCase(sr, GridGeometry.CellSize);
                tuilesPosees++;
            }

        // ─── 3. Les SKULLS : toutes les morts de la partie, par-dessus la grille ───
        int skullsPoses = 0;
        var morts = DeathRegistry.Morts;
        for (int i = 0; i < morts.Count; i++)
        {
            var m = morts[i];
            var s = m.FaceDroite ? _skullDroite : _skullGauche;
            if (s == null) s = m.FaceDroite ? _skullGauche : _skullDroite;
            if (s == null) continue;

            var sr = NouveauRenderer($"Skull_{m.X}_{m.Y}", _ordreVoile + 2);
            sr.sprite = s;
            sr.color = Teinte(Color.white, _voileOpaciteDepart);
            sr.transform.position = GridGeometry.CellToWorld(m.X, m.Y);
            skullsPoses++;
        }

        if (skullsPoses == 0 && morts.Count > 0)
            Debug.LogWarning("<color=#FFAA00>[Rideau]</color> " + morts.Count +
                             " mort(s) retenue(s) mais aucun skull pose — sprites " +
                             "« Skull » non renseignes.");

        // ─── 4. On recentre la camera sur la DERNIERE mort ───
        // Le scroll lui-meme est a CameraController (deja actif a temps gele) ; on
        // se contente d atterrir sur le skull le plus recent, la molette fait le reste.
        if (morts.Count > 0)
        {
            float yMort = GridGeometry.CellToWorld(morts[morts.Count - 1].X,
                                                   morts[morts.Count - 1].Y).y;
            var camCtrl = CameraController.Instance;
            if (camCtrl != null) camCtrl.ScrollTo(yMort, instant: true);
        }

        // ─── 4. Le HUD, sur la meme courbe ───
        PreparerHud();

        // ─── 5. Masquer le calque du plateau de montagne ───
        // HighGridVisuals (sol, arbres) et HighGridFog vivent sous HighGrid, sur
        // leur PROPRE couche de tri : le fond, meme a l ordre 100, ne les couvre
        // pas forcement. On eteint tout le calque — il n existe pas dans le monde
        // des morts. Restaure a l identique par Retirer (chargement, nouvelle partie).
        MasquerHighGrid();

        Debug.Log($"<color=#FF3366>[Rideau]</color> Monte : grille du monde des morts de " +
                  $"{tuilesPosees} case(s) decouverte(s), {skullsPoses} skull(s) sur " +
                  $"{morts.Count} mort(s) retenue(s), " +
                  $"{_hudTrouves.Count} groupe(s) de HUD. Duree {_voileDuree:F2} s, " +
                  $"opacite {_voileOpaciteDepart:F2} → {_voileOpaciteFin:F2}.");

        if (_montee != null) StopCoroutine(_montee);
        _montee = StartCoroutine(Montee());
    }

    private IEnumerator Montee()
    {
        float t = 0f;
        // Une SEULE courbe, appliquee a tout le monde a la fois. Pas de decalage,
        // pas de progression spatiale : l ecran entier fonce ensemble.
        while (t < _voileDuree)
        {
            t += Time.unscaledDeltaTime;
            float k = _voileDuree <= 0f ? 1f : Mathf.Clamp01(t / _voileDuree);
            AppliquerOpacite(Mathf.Lerp(_voileOpaciteDepart, _voileOpaciteFin, k), k);
            yield return null;
        }
        AppliquerOpacite(_voileOpaciteFin, 1f);
        _montee = null;
        Debug.Log("<color=#FF3366>[Rideau]</color> En place.");
        RideauEnPlace?.Invoke();
    }

    private void AppliquerOpacite(float a, float k)
    {
        for (int i = 0; i < _aTeindre.Count; i++)
        {
            var sr = _aTeindre[i];
            if (sr == null) continue;
            var c = sr.color; c.a = a; sr.color = c;
        }
        // Le HUD s efface a l inverse : il s en va a mesure que le voile s installe.
        for (int i = 0; i < _hudTrouves.Count; i++)
        {
            var cg = _hudTrouves[i];
            if (cg == null) continue;
            cg.alpha = Mathf.Lerp(_hudAlphasOrigine[i], 0f, k);
        }
    }

    // =========================================================================
    // Retirer
    // =========================================================================

    /// <summary>
    /// Enleve le rideau et rend son opacite au HUD. Appele au chargement d une
    /// sauvegarde et au demarrage d une partie : sans cela le limbe resterait
    /// pose sur la partie reprise.
    /// </summary>
    public void Retirer(string raison)
    {
        if (_montee != null) { StopCoroutine(_montee); _montee = null; }

        for (int i = 0; i < _hudTrouves.Count; i++)
            if (_hudTrouves[i] != null) _hudTrouves[i].alpha = _hudAlphasOrigine[i];
        _hudTrouves.Clear();
        _hudAlphasOrigine.Clear();

        RestaurerHighGrid();

        _aTeindre.Clear();
        _voile = null;

        if (_racine == null) return;
        Destroy(_racine);
        _racine = null;
        Debug.Log("<color=#AAFFFF>[Rideau]</color> Retire — " + raison + ".");
    }

    /// <summary>Forme statique, pour les appelants qui n ont pas la reference.</summary>
    public static void RetirerSiPresent(string raison) => Instance?.Retirer(raison);

    /// <summary>
    /// Ce que la sequence de mort appelle : on laisse passer l intervalle, PUIS le
    /// voile monte. L attente vit ici et pas dans la sequence, pour que toutes les
    /// durees se reglent au meme endroit de l inspecteur.
    /// </summary>
    public void DeclencherApresMort()
    {
        if (_racine != null)
        {
            Debug.Log("<color=#FF3366>[Rideau]</color> Deja en place — on ne le remonte pas.");
            return;
        }
        Debug.Log("<color=#FF3366>[Rideau]</color> Declenche. Intervalle de " +
                  $"{_intervalleAvantRideau:F2} s, puis montee en {_voileDuree:F2} s.");
        StartCoroutine(IntervallePuisMontee());
    }

    private IEnumerator IntervallePuisMontee()
    {
        if (_intervalleAvantRideau > 0f)
        {
            Debug.Log($"<color=#FF3366>[Rideau]</color> Intervalle de " +
                      $"{_intervalleAvantRideau:F2} s — le corps reste au sol.");
            // Realtime : le monde est gele, WaitForSeconds n avancerait jamais.
            yield return new WaitForSecondsRealtime(_intervalleAvantRideau);
        }
        Monter();
    }

    // =========================================================================
    // Outils
    // =========================================================================

    /// <summary>
    /// LA regle du sol : la tuile depend de la POSITION DE CASE, et de rien
    /// d autre. Meme hachage que GroundVariantSystem, modulo 4 au lieu de 3.
    /// Le reste positif gere les coordonnees negatives (sous-sol, marges).
    /// </summary>
    /// <summary>
    /// Choisit la tuile d une case, a la maniere de GroundVariantSystem : un palier
    /// selon la DISTANCE au bord de la zone decouverte (bord / intermediaire /
    /// centre), chaque palier ayant ses propres poids reglables. Le tirage est
    /// DETERMINISTE par case (hache de x, y, graine) : la tuile ne change ni d une
    /// mort a l autre, ni au scroll — mais ce n est plus un damier regulier, les
    /// tuiles de bord et de centre se repartissent selon les formes de la zone.
    /// </summary>
    private Sprite TuilePour(int x, int y, HashSet<(int x, int y)> zone)
    {
        if (_solLimbe == null || _solLimbe.Length == 0) return null;
        int n = _solLimbe.Length;

        int dist = DistAuBord(zone, x, y);
        float[] poids = PoidsDuPalier(dist);

        float total = 0f;
        for (int i = 0; i < n && i < poids.Length; i++) total += Mathf.Max(0f, poids[i]);

        if (total > 0f)
        {
            float cible = Hash01(x, y) * total, cumul = 0f;
            for (int i = 0; i < n && i < poids.Length; i++)
            {
                cumul += Mathf.Max(0f, poids[i]);
                if (cible < cumul) return TuileNonNulle(i);
            }
        }
        // Palier tout a zero : repli deterministe, jamais de trou.
        return TuileNonNulle(((x * 31 + y * 17) % n + n) % n);
    }

    /// <summary>Palier de poids selon la distance au bord : 1 = bord.</summary>
    private float[] PoidsDuPalier(int dist)
    {
        if (dist <= 1)
            return new[] { _poidsBord1, _poidsBord2, _poidsBord3, _poidsBord4 };
        if (dist <= _distanceCentre)
            return new[] { _poidsMid1, _poidsMid2, _poidsMid3, _poidsMid4 };
        return new[] { _poidsCentre1, _poidsCentre2, _poidsCentre3, _poidsCentre4 };
    }

    /// <summary>
    /// Distance (en anneaux) jusqu a la premiere case HORS de la zone decouverte :
    /// 1 = la case touche l inconnu (bord), grand = enfouie au centre. Le bord d une
    /// zone est donc relatif a la forme reellement decouverte, comme GroundVariant.
    /// </summary>
    private static int DistAuBord(HashSet<(int x, int y)> zone, int x, int y)
    {
        const int MAX = 7;
        for (int d = 1; d <= MAX; d++)
            for (int dx = -d; dx <= d; dx++)
                for (int dy = -d; dy <= d; dy++)
                {
                    if (Mathf.Abs(dx) != d && Mathf.Abs(dy) != d) continue; // anneau d
                    if (!zone.Contains((x + dx, y + dy))) return d;
                }
        return MAX + 1;
    }

    /// <summary>Un reel dans [0,1), stable par case et par graine. Pas de Random.</summary>
    private float Hash01(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(_solSeed * 83492791);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }

    private Sprite TuileNonNulle(int idx)
    {
        int n = _solLimbe.Length;
        for (int i = 0; i < n; i++)
        {
            var s = _solLimbe[(idx + i) % n];
            if (s != null) return s;
        }
        return null;
    }

    private bool AuMoinsUneTuile()
    {
        if (_solLimbe == null) return false;
        for (int i = 0; i < _solLimbe.Length; i++) if (_solLimbe[i] != null) return true;
        return false;
    }

    /// <summary>
    /// LE repliement : l ensemble des cases du monde des morts. Une case en fait
    /// partie si elle est DECOUVERTE — revelee en surface, OU sol connu en grotte.
    /// Les deux couches partagent le meme (x,y) : un HashSet les fond en une grille.
    ///
    /// C est le SEUL endroit qui decide ce qui est peint. Pour un rectangle plein
    /// plutot qu une carte trouee, il suffit de remplacer les deux tests par les
    /// bornes de la grille.
    /// </summary>
    private HashSet<(int x, int y)> CollecterCasesDecouvertes()
    {
        var cases = new HashSet<(int, int)>();

        var surf = GridManager.Instance;
        if (surf != null)
            for (int x = 0; x < surf.Width; x++)
                for (int y = 0; y < surf.Height; y++)
                {
                    var cell = surf.GetCell(x, y);
                    // SEULEMENT le sol decouvert. IsObstacle ecarte l eau (IsCoastWater),
                    // la montagne (Terrain Montagne / IsMountainReserved) et tout terrain
                    // qui n est pas Sol ; on retire aussi le plateau de montagne. Ces
                    // cases n existent pas dans le monde des morts — comme l eau, deja absente.
                    if (cell != null && cell.IsRevealed
                        && !cell.IsObstacle && !cell.IsMountainPlateau)
                        cases.Add((x, y));
                }

        var cave = UndergroundGrid.Instance;
        if (cave != null)
            for (int x = 0; x < cave.Width; x++)
                for (int y = 0; y < cave.Height; y++)
                {
                    // IsFloor seul = tout le plan de la grotte accumulee, meme jamais
                    // explore : c etait le bug (des grottes apparaissaient sans decouverte).
                    // On exige la REVELATION, exactement comme en surface.
                    var cell = cave.GetCell(x, y);
                    if (cell != null && cell.IsRevealed && cave.IsFloor(x, y))
                        cases.Add((x, y));
                }

        return cases;
    }

    private SpriteRenderer NouveauRenderer(string nom, int ordre)
    {
        var go = new GameObject(nom);
        go.transform.SetParent(_racine.transform, false);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sortingLayerName = _coucheDeTri;
        sr.sortingOrder = ordre;
        _aTeindre.Add(sr);
        return sr;
    }

    private static Color Teinte(Color c, float a) => new Color(c.r, c.g, c.b, a);

    /// <summary>Met la tuile a la taille exacte d une case, quelle que soit sa resolution.</summary>
    private static void AjusterAUneCase(SpriteRenderer sr, float pas)
    {
        if (sr.sprite == null) return;
        var t = sr.sprite.bounds.size;
        if (t.x <= 0f || t.y <= 0f) return;
        sr.transform.localScale = new Vector3(pas / t.x, pas / t.y, 1f);
    }

    /// <summary>
    /// Trouve ce qu il faut effacer. Si un groupe precis est renseigne dans
    /// l inspecteur, c est lui seul ; sinon on prend les canvas d interface
    /// existants a cet instant — et pas ceux qui naitront apres, comme l ecran
    /// de game over a venir.
    /// </summary>
    private void PreparerHud()
    {
        _hudTrouves.Clear();
        _hudAlphasOrigine.Clear();

        if (_hudGroupe != null)
        {
            _hudTrouves.Add(_hudGroupe);
            _hudAlphasOrigine.Add(_hudGroupe.alpha);
            return;
        }

        var canvas = FindObjectsOfType<Canvas>();
        for (int i = 0; i < canvas.Length; i++)
        {
            var c = canvas[i];
            if (c == null || !c.isRootCanvas) continue;
            if (c.renderMode == RenderMode.WorldSpace) continue;

            var cg = c.GetComponent<CanvasGroup>();
            if (cg == null) cg = c.gameObject.AddComponent<CanvasGroup>();
            _hudTrouves.Add(cg);
            _hudAlphasOrigine.Add(cg.alpha);
        }
    }

    /// <summary>
    /// Eteint le calque du plateau de montagne (HighGrid et toute sa descendance :
    /// HighGridVisuals, HighGridFog). On retient son etat actif prealable pour le
    /// rendre tel quel au retrait — s il n y avait pas de montagne ce run, il etait
    /// deja inactif et le reste.
    /// </summary>
    private void MasquerHighGrid()
    {
        var hg = HighGrid.Instance;
        if (hg == null) return;
        _highGridCache = hg.gameObject;
        // On memorise « actif » des qu un plateau existe (HasCells), pas seulement si le
        // calque etait actif a l instant de la mort. Sinon une mort en CAVE — ou la surface,
        // donc le HighGrid, est masquee par SetMainGridVisible(false) — ferait memoriser
        // « inactif », et RestaurerHighGrid laisserait le plateau cache au retour en surface.
        // En surface le calque etait deja actif : comportement inchange.
        _highGridEtaitActif = _highGridCache.activeSelf || hg.HasCells;
        _highGridCache.SetActive(false);
    }

    private void RestaurerHighGrid()
    {
        if (_highGridCache == null) return;
        _highGridCache.SetActive(_highGridEtaitActif);
        _highGridCache = null;
    }

    /// <summary>Nappe blanche d une unite de monde, partagee par tous les voiles.</summary>
    private static Sprite Nappe()
    {
        if (_nappe != null) return _nappe;
        var tex = new Texture2D(4, 4);
        var px = new Color[16];
        for (int i = 0; i < 16; i++) px[i] = Color.white;
        tex.SetPixels(px);
        tex.Apply();
        _nappe = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
        return _nappe;
    }
}
