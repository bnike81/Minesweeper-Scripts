using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>Une case d un stage (terrain seul en v1 ; content reserve a l editeur).</summary>
[System.Serializable]
public struct StageCell
{
    public BiomeType biome;       // Forest, Beach, Cave
    public TerrainType terrain;   // Sol, Eau, Montagne, MurGrotte
    public bool hidden;           // true = arbre / palmier / fog de grotte
    public CellContent content;   // toujours Empty en v1 (les ennemis viennent de l ArenaConfig)
    public bool locked;           // Verrouillage : jamais révélé + infranchissable (déplacement et saut),
                                  //                garde son visuel de biome/élément peint
}

/// <summary>
/// StageConfig — un stage de combat : UNIQUEMENT le decor (terrain + biome).
///
/// Le heros et les ennemis ne sont PAS dans le stage : ils viennent de
/// l ArenaConfig posee par-dessus (touches 1-9). Un ennemi de la config devient
/// cache s il tombe sur un arbre (case cachee) du stage, visible s il tombe sur
/// une case ouverte. Le heros est place par CombatArena sur une case de sol.
///
/// DEUX FACONS DE REMPLIR UN STAGE :
///   1. Le texte ASCII ci-dessous (importe automatiquement au chargement).
///   2. L editeur de stage (etape 4, a venir) — il decochera useAsciiAsSource.
///
/// LEGENDE ASCII (la premiere ligne du texte = le HAUT de la grille) :
///   .   sol revele        (plaine / sable / sol de grotte selon le biome)
///   T   case cachee       (arbre, palmier ou fog selon le biome). '?' accepte aussi.
///   ~   eau               (infranchissable, non revelable)
///   #   mur de grotte     (infranchissable, non sautable)
///   ^   montagne          (infranchissable, non sautable)
///
/// Le biome (Default Biome) decide si un 'T' est un chene, un palmier ou du fog,
/// et la teinte des paves provisoires.
/// </summary>
[CreateAssetMenu(menuName = "Arena/Stage Config", fileName = "StageConfig")]
public class StageConfig : ScriptableObject
{
    public const int MinSize = 5;
    public const int MaxSize = 30;
    public const int CurrentVersion = 2; // v2 : terrain seul (plus de heros ni d ennemis)

    [Header("Metadata")]
    public string displayName = "Stage sans nom";
    [TextArea(2, 4)]
    public string notes = "";

    [Header("Grille")]
    [Tooltip("Largeur en cases. Modifiable : le contenu existant est conserve (ancrage bas-gauche).")]
    public int width = 10;
    [Tooltip("Hauteur en cases.")]
    public int height = 10;
    [Tooltip("Biome des cases : Forest (chenes), Beach (palmiers), Cave (fog). " +
             "Donne aussi la teinte des paves provisoires.")]
    public BiomeType defaultBiome = BiomeType.Forest;

    [Header("Import / export texte (voir la legende en tete du script)")]
    [Tooltip("Quand coche, le texte ci-dessous est la SOURCE : il est (re)importe " +
             "automatiquement au chargement du stage, sans menu contextuel. " +
             "L editeur de stage (etape 4) le decochera pour peindre les cases directement.")]
    public bool useAsciiAsSource = true;
    [TextArea(6, 32)]
    public string asciiSource = "";

    // --- Montagnes tamponnées (étape 8) --------------------------------------
    /// <summary>Un MountainConfig tamponné sur le stage : la composition + son ancre.</summary>
    [System.Serializable]
    public struct StampedMountain
    {
        public MountainConfig config;
        public Vector2Int anchor; // case de la grille stage où est posé le coin (0,0) de l atelier
    }

    [Header("Montagnes tamponnées (depuis l atelier Montagnes)")]
    public List<StampedMountain> mountains = new List<StampedMountain>();

    [SerializeField, HideInInspector] private int _version = CurrentVersion;

    // Tableau a plat : index = x + y * largeur. Unity ne serialise pas les tableaux 2D.
    [SerializeField, HideInInspector] private StageCell[] _cells;
    // Dimensions avec lesquelles _cells a ete construit (pour re-ajuster si width/height changent).
    [SerializeField, HideInInspector] private int _cellsWidth;
    [SerializeField, HideInInspector] private int _cellsHeight;

    public int Version => _version;

    // =========================================================================
    // Acces aux cases
    // =========================================================================

    public bool IsInside(int x, int y) => x >= 0 && y >= 0 && x < width && y < height;

    public StageCell Get(int x, int y)
    {
        EnsureCells();
        if (!IsInside(x, y)) return DefaultCell();
        return _cells[x + y * width];
    }

    public void Set(int x, int y, StageCell cell)
    {
        EnsureCells();
        if (!IsInside(x, y)) return;
        _cells[x + y * width] = cell;
    }

    /// <summary>Change la taille en conservant le contenu existant (ancrage bas-gauche).</summary>
    public void Resize(int newWidth, int newHeight)
    {
        width = Mathf.Clamp(newWidth, MinSize, MaxSize);
        height = Mathf.Clamp(newHeight, MinSize, MaxSize);
        EnsureCells();
    }

    /// <summary>
    /// Garantit que le tableau de cases correspond a width x height.
    /// Si la taille a change (Inspector), les cases communes sont conservees.
    /// </summary>
    public void EnsureCells()
    {
        width = Mathf.Clamp(width, MinSize, MaxSize);
        height = Mathf.Clamp(height, MinSize, MaxSize);

        bool valid = _cells != null
                  && _cellsWidth == width && _cellsHeight == height
                  && _cells.Length == width * height;
        if (valid) return;

        var fresh = new StageCell[width * height];
        var def = DefaultCell();
        for (int i = 0; i < fresh.Length; i++) fresh[i] = def;

        bool oldUsable = _cells != null && _cellsWidth > 0 && _cellsHeight > 0
                      && _cells.Length == _cellsWidth * _cellsHeight;
        if (oldUsable)
        {
            int copyW = Mathf.Min(width, _cellsWidth);
            int copyH = Mathf.Min(height, _cellsHeight);
            for (int x = 0; x < copyW; x++)
                for (int y = 0; y < copyH; y++)
                    fresh[x + y * width] = _cells[x + y * _cellsWidth];
        }

        _cells = fresh;
        _cellsWidth = width;
        _cellsHeight = height;
    }

    private StageCell DefaultCell()
    {
        return new StageCell
        {
            biome = defaultBiome,
            terrain = TerrainType.Sol,
            hidden = false,
            content = CellContent.Empty
        };
    }

    private void OnValidate()
    {
        EnsureCells();
    }

    // =========================================================================
    // Statistiques (pour la validation et les logs)
    // =========================================================================

    /// <summary>
    /// Classeur generique d un CellContent — utilise par ArenaGrid/CombatArena.
    ///
    /// Chantier ④ 4a : simple renvoi vers la definition unique. Cette methode etait
    /// la SEULE des quatre a repondre correctement (plage + boss) ; elle est
    /// conservee pour que ses appelants ne changent pas, mais elle ne porte plus la
    /// regle — les trois autres copies ont ete alignees sur elle.
    /// </summary>
    public static bool IsEnemyContent(CellContent c) => CellContentRules.IsEnemy(c);

    public void CountTerrain(out int hidden, out int obstacles, out int revealedGround)
    {
        EnsureCells();
        hidden = 0; obstacles = 0; revealedGround = 0;
        for (int i = 0; i < _cells.Length; i++)
        {
            if (TerrainRules.IsObstacle(_cells[i].terrain)) { obstacles++; continue; }
            if (_cells[i].hidden) hidden++;
            else revealedGround++;
        }
    }

    // =========================================================================
    // Validation — terrain seul (plus de heros ni d ennemis dans le stage)
    // =========================================================================

    /// <summary>
    /// Verifie le decor. errors = le stage ne peut pas etre charge.
    /// warnings = charge quand meme.
    /// </summary>
    public void Validate(List<string> errors, List<string> warnings)
    {
        EnsureCells();

        int hidden, obstacles, revealedGround;
        CountTerrain(out hidden, out obstacles, out revealedGround);
        int walkable = width * height - obstacles;

        if (walkable == 0)
            errors.Add("Stage entierement infranchissable : aucune case ou poser le heros.");
        else if (revealedGround == 0)
            warnings.Add("Aucune case de sol revelee : le heros revelera sa case de depart au chargement.");
    }

    // =========================================================================
    // ASCII — import / export (terrain seul)
    // =========================================================================

    /// <summary>
    /// Remplit le stage depuis un texte ASCII (voir la legende en tete de fichier).
    /// Rien n est modifie si le texte est invalide.
    /// </summary>
    public bool LoadFromAscii(string text, BiomeType biome, out string error)
    {
        error = null;
        if (string.IsNullOrEmpty(text)) { error = "Texte vide."; return false; }

        var rows = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Replace("\r", "").Replace(" ", "").Replace("\t", "");
            if (line.Length > 0) rows.Add(line);
        }
        if (rows.Count == 0) { error = "Texte vide."; return false; }

        int h = rows.Count;
        int w = rows[0].Length;
        if (w < MinSize || w > MaxSize || h < MinSize || h > MaxSize)
        {
            error = "Taille " + w + "x" + h + " hors limites (" + MinSize + " a " + MaxSize + ").";
            return false;
        }

        var parsed = new StageCell[w * h];

        for (int r = 0; r < h; r++)
        {
            if (rows[r].Length != w)
            {
                error = "Ligne " + (r + 1) + " : " + rows[r].Length + " caracteres, attendu " + w + ".";
                return false;
            }

            int y = h - 1 - r; // premiere ligne du texte = haut de la grille
            for (int x = 0; x < w; x++)
            {
                char ch = rows[r][x];
                var cell = new StageCell
                {
                    biome = biome,
                    terrain = TerrainType.Sol,
                    hidden = false,
                    content = CellContent.Empty
                };

                if (ch == '.') { }
                else if (ch == 'T' || ch == 't' || ch == '?') cell.hidden = true;
                else if (ch == '~') cell.terrain = TerrainType.Eau;
                else if (ch == '#') cell.terrain = TerrainType.MurGrotte;
                else if (ch == '^') cell.terrain = TerrainType.Montagne;
                else
                {
                    error = "Ligne " + (r + 1) + ", colonne " + (x + 1)
                          + " : caractere '" + ch + "' inconnu. "
                          + "Legende : . T ~ # ^";
                    return false;
                }

                parsed[x + y * w] = cell;
            }
        }

        width = w;
        height = h;
        defaultBiome = biome;
        _cells = parsed;
        _cellsWidth = w;
        _cellsHeight = h;
        _version = CurrentVersion;
        return true;
    }

    /// <summary>Texte ASCII du stage (meme legende que l import).</summary>
    public string ToAscii()
    {
        EnsureCells();
        var sb = new StringBuilder(height * (width + 1));
        for (int y = height - 1; y >= 0; y--)
        {
            for (int x = 0; x < width; x++)
            {
                var c = _cells[x + y * width];
                char ch;
                if (c.terrain == TerrainType.Eau) ch = '~';
                else if (c.terrain == TerrainType.MurGrotte) ch = '#';
                else if (c.terrain == TerrainType.Montagne) ch = '^';
                else if (c.hidden) ch = 'T';
                else ch = '.';
                sb.Append(ch);
            }
            if (y > 0) sb.Append('\n');
        }
        return sb.ToString();
    }

    [ContextMenu("Importer le texte ASCII")]
    private void ImportAsciiFromInspector()
    {
        string error;
        if (!LoadFromAscii(asciiSource, defaultBiome, out error))
        {
            Debug.LogError("[Stage] Import ASCII refuse pour '" + displayName + "' : " + error, this);
            return;
        }
        int hidden, obstacles, revealedGround;
        CountTerrain(out hidden, out obstacles, out revealedGround);
        MarkDirty();
        Debug.Log("<color=#66DDFF>[Stage]</color> '" + displayName + "' importe : "
                  + width + "x" + height + " — cachees=" + hidden
                  + " sol=" + revealedGround + " obstacles=" + obstacles + ".", this);
    }

    [ContextMenu("Exporter vers le texte ASCII")]
    private void ExportAsciiToInspector()
    {
        asciiSource = ToAscii();
        MarkDirty();
    }

    private void MarkDirty()
    {
#if UNITY_EDITOR
        UnityEditor.EditorUtility.SetDirty(this);
#endif
    }
}
