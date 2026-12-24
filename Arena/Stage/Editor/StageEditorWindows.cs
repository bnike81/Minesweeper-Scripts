#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// StageEditorWindow — éditeur de stages (étape 4, partie 1 : terrain).
///
/// Fenêtre Unity pour peindre un StageConfig (décor seul : biome, terrain,
/// visibilité) sans passer par l Inspector. Les ennemis ne sont PAS ici : ils
/// viennent de l ArenaConfig posée par-dessus (touches 1-9). Le héros est placé
/// par CombatArena.
///
/// Ouvre via : Tools ▸ MinesweeperRPG ▸ Éditeur de Stage.
///
/// POUR JOUER un stage peint : enregistrer, l ajouter à la StagePalette, puis le
/// charger en Play avec les touches F1-F9 (comme aujourd hui). Pas de bouton Play
/// spécial.
/// </summary>
public class StageEditorWindow : EditorWindow
{
    [MenuItem("Tools/MinesweeperRPG/Éditeur de Stage")]
    public static void Open()
    {
        var w = GetWindow<StageEditorWindow>("Éditeur de Stage");
        w.minSize = new Vector2(520, 480);
        w.Show();
    }

    // --- Cible ---
    private StageConfig _stage;

    // --- Pinceau ---
    private enum BrushCat { Biome, Terrain, Visibilite, Gomme, Montagne, Verrouillage }
    private BrushCat _brushCat = BrushCat.Visibilite;
    private BiomeType _biomeValue = BiomeType.Forest;
    private TerrainType _terrainValue = TerrainType.Eau;
    private bool _hiddenValue = true;          // Visibilité : true = cacher, false = révéler

    // --- Outil ---
    private enum Tool { Pinceau, Rectangle, Remplissage }
    private Tool _tool = Tool.Pinceau;

    // --- Taille en cours d édition ---
    private int _editW = 10, _editH = 10;

    // --- État d interaction ---
    private bool _dragging;
    private bool _dragErase;
    private Vector2Int _dragStart;
    private Vector2Int _hoverCell = new Vector2Int(-1, -1);

    private Vector2 _scroll;
    private const float CellPx = 22f;

    private static readonly (int w, int h)[] Presets =
    {
        (10, 10), (10, 15), (15, 10), (15, 15), (15, 20), (20, 20)
    };

    // --- Mode ---
    private enum EditMode { Terrain, Ennemis, Montagnes }
    private EditMode _mode = EditMode.Terrain;

    // --- Atelier Montagnes (étape 8) ---
    private MountainConfig _mtn;
    private MountainSpriteSet _mtnSprites;
    private int _mtnEditW = 12, _mtnEditH = 12;
    private PieceType _mtnPiece = PieceType.FaceLeft;
    private Vector2 _mtnScroll;
    private static PieceType[] _paletteCache;

    // --- Tampon montagne (onglet Stage) ---
    private MountainConfig _stampCfg;
    private int _stampX, _stampY;

    // --- Mode Ennemis (ArenaConfig) ---
    private ArenaConfig _config;
    private StageConfig _refStage;             // stage affiché en fond grisé
    private int _cfgEditW = 10, _cfgEditH = 10;
    private int _enemyIdx;                      // index dans EnemyTypes
    private GUIStyle _markStyle;

    private static readonly CellContent[] EnemyTypes =
    {
        CellContent.Enemy_Wolf, CellContent.Enemy_Bear, CellContent.Enemy_Mercenary,
        CellContent.Enemy_BanditSword, CellContent.Enemy_BanditArcher, CellContent.Enemy_Crab,
        CellContent.Enemy_Spider, CellContent.Enemy_Bat, CellContent.Enemy_GoblinLance,
        CellContent.Enemy_GoblinMasse, CellContent.Enemy_Boss
    };
    private static readonly string[] EnemyNames =
    {
        "Loup", "Ours", "Mercenaire", "Bandit épée", "Bandit archer", "Crabe",
        "Araignée", "Chauve-souris", "Gobelin lance", "Gobelin masse", "Boss"
    };
    private static readonly string[] EnemyCodes =
    {
        "Lp", "Ou", "Me", "Bé", "Ba", "Cr", "Ar", "Cs", "GL", "GM", "BO"
    };
    private static readonly Color[] EnemyPalette =
    {
        new Color(0.55f, 0.55f, 0.60f), new Color(0.55f, 0.35f, 0.20f),
        new Color(0.80f, 0.75f, 0.40f), new Color(0.75f, 0.30f, 0.30f),
        new Color(0.45f, 0.65f, 0.85f), new Color(0.90f, 0.45f, 0.35f),
        new Color(0.50f, 0.30f, 0.60f), new Color(0.35f, 0.35f, 0.45f),
        new Color(0.40f, 0.70f, 0.45f), new Color(0.30f, 0.55f, 0.35f),
        new Color(0.90f, 0.80f, 0.25f)
    };

    // =========================================================================

    private void OnGUI()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            EditorGUILayout.LabelField("Mode", GUILayout.Width(40));
            _mode = (EditMode)GUILayout.Toolbar((int)_mode,
                new[] { "Terrain (Stage)", "Ennemis (Config)", "Montagnes (Atelier)" }, GUILayout.Width(440));
            GUILayout.FlexibleSpace();
        }

        if (_mode == EditMode.Terrain) OnGUITerrain();
        else if (_mode == EditMode.Ennemis) OnGUIEnnemis();
        else OnGUIMontagnes();
    }

    private void OnGUITerrain()
    {
        DrawFileBar();
        if (_stage == null)
        {
            EditorGUILayout.HelpBox(
                "Sélectionne un StageConfig existant, ou clique « Nouveau ».\n" +
                "L éditeur peint le décor (biome, terrain, visibilité). " +
                "Les ennemis viennent d une ArenaConfig (touches 1-9 en jeu).",
                MessageType.Info);
            return;
        }

        EditorGUILayout.Space(4);
        DrawSizeBar();
        EditorGUILayout.Space(4);
        DrawBrushPalette();
        if (_brushCat == BrushCat.Montagne)
        {
            EditorGUILayout.Space(6);
            DrawStampBar();
        }
        EditorGUILayout.Space(6);
        DrawGrid();
        EditorGUILayout.Space(4);
        DrawValidation();
    }

    // =========================================================================
    // Tampon montagne (onglet Stage) — pose un MountainConfig sur la grille
    // =========================================================================

    private void DrawStampBar()
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUILayout.LabelField("Tampon montagne", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Montagne", GUILayout.Width(70));
                var picked = (MountainConfig)EditorGUILayout.ObjectField(
                    _stampCfg, typeof(MountainConfig), false, GUILayout.Width(220));
                if (picked != _stampCfg)
                {
                    _stampCfg = picked;
                    _stampX = Mathf.Clamp(_stampX, 0, Mathf.Max(0, _stage.width - 1));
                    _stampY = Mathf.Clamp(_stampY, 0, Mathf.Max(0, _stage.height - 1));
                }
            }

            if (_stampCfg != null)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("Ancre (x,y)", GUILayout.Width(70));
                    if (GUILayout.Button("◀", GUILayout.Width(26))) _stampX--;
                    _stampX = EditorGUILayout.IntField(_stampX, GUILayout.Width(40));
                    if (GUILayout.Button("▶", GUILayout.Width(26))) _stampX++;
                    GUILayout.Space(8);
                    if (GUILayout.Button("▼", GUILayout.Width(26))) _stampY--;
                    _stampY = EditorGUILayout.IntField(_stampY, GUILayout.Width(40));
                    if (GUILayout.Button("▲", GUILayout.Width(26))) _stampY++;
                    GUILayout.Space(12);
                    if (GUILayout.Button("Tamponner", GUILayout.Width(100))) StampMountain();
                }
                EditorGUILayout.LabelField(
                    "Clique sur la grille pour poser l ancre, ou utilise les flèches. " +
                    "L aperçu orangé montre l empreinte. « Tamponner » l applique.",
                    EditorStyles.miniLabel);
            }

            // Liste des tampons déjà posés
            if (_stage.mountains != null && _stage.mountains.Count > 0)
            {
                EditorGUILayout.Space(2);
                EditorGUILayout.LabelField("Posés :", EditorStyles.miniLabel);
                for (int i = 0; i < _stage.mountains.Count; i++)
                {
                    var m = _stage.mountains[i];
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string nm = m.config != null ? m.config.displayName : "(vide)";
                        EditorGUILayout.LabelField($"#{i} {nm} @ ({m.anchor.x},{m.anchor.y})", GUILayout.Width(260));
                        if (GUILayout.Button("Retirer", GUILayout.Width(70)))
                        {
                            Undo.RecordObject(_stage, "Retirer tampon montagne");
                            _stage.mountains.RemoveAt(i);
                            EditorUtility.SetDirty(_stage);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
        }
    }

    private void StampMountain()
    {
        if (_stage == null || _stampCfg == null) return;
        Undo.RecordObject(_stage, "Tamponner montagne");
        if (_stage.mountains == null) _stage.mountains = new List<StageConfig.StampedMountain>();
        _stage.mountains.Add(new StageConfig.StampedMountain
        {
            config = _stampCfg,
            anchor = new Vector2Int(_stampX, _stampY)
        });
        EditorUtility.SetDirty(_stage);
        ShowNotification(new GUIContent("Montagne tamponnée"));
    }

    // =========================================================================
    // Barre fichier
    // =========================================================================

    private void DrawFileBar()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            var picked = (StageConfig)EditorGUILayout.ObjectField(
                _stage, typeof(StageConfig), false, GUILayout.Width(220));
            if (picked != _stage) { _stage = picked; SyncEditSize(); }

            if (GUILayout.Button("Nouveau", EditorStyles.toolbarButton, GUILayout.Width(70)))
                CreateNew();
            using (new EditorGUI.DisabledScope(_stage == null))
            {
                if (GUILayout.Button("Dupliquer", EditorStyles.toolbarButton, GUILayout.Width(80)))
                    Duplicate();
                if (GUILayout.Button("Enregistrer", EditorStyles.toolbarButton, GUILayout.Width(90)))
                    Save();
            }
            GUILayout.FlexibleSpace();
        }

        if (_stage != null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                string name = EditorGUILayout.TextField("Nom", _stage.displayName);
                var biome = (BiomeType)EditorGUILayout.EnumPopup("Biome par défaut", _stage.defaultBiome);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_stage, "Modifier le stage");
                    _stage.displayName = name;
                    _stage.defaultBiome = biome;
                    EditorUtility.SetDirty(_stage);
                }
            }
        }
    }

    // =========================================================================
    // Barre taille
    // =========================================================================

    private void DrawSizeBar()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField("Taille", GUILayout.Width(45));
            _editW = EditorGUILayout.IntField(_editW, GUILayout.Width(45));
            EditorGUILayout.LabelField("×", GUILayout.Width(12));
            _editH = EditorGUILayout.IntField(_editH, GUILayout.Width(45));

            if (GUILayout.Button("Appliquer", GUILayout.Width(80)))
                ApplyResize();

            GUILayout.Space(10);
            foreach (var p in Presets)
            {
                if (GUILayout.Button($"{p.w}×{p.h}", GUILayout.Width(52)))
                {
                    _editW = p.w; _editH = p.h; ApplyResize();
                }
            }
            GUILayout.FlexibleSpace();
        }
    }

    private void ApplyResize()
    {
        _editW = Mathf.Clamp(_editW, StageConfig.MinSize, StageConfig.MaxSize);
        _editH = Mathf.Clamp(_editH, StageConfig.MinSize, StageConfig.MaxSize);
        Undo.RecordObject(_stage, "Redimensionner le stage");
        _stage.Resize(_editW, _editH);      // conserve le contenu (ancrage bas-gauche)
        AfterEdit();
    }

    private void SyncEditSize()
    {
        if (_stage == null) return;
        _editW = _stage.width;
        _editH = _stage.height;
    }

    // =========================================================================
    // Palette de pinceaux
    // =========================================================================

    private void DrawBrushPalette()
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Outil", GUILayout.Width(45));
                _tool = (Tool)GUILayout.Toolbar((int)_tool,
                    new[] { "Pinceau", "Rectangle", "Remplissage" }, GUILayout.Width(300));
                GUILayout.FlexibleSpace();
                EditorGUILayout.LabelField("Clic gauche = peindre · clic droit = gommer",
                    EditorStyles.miniLabel);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Pinceau", GUILayout.Width(55));
                _brushCat = (BrushCat)GUILayout.Toolbar((int)_brushCat,
                    new[] { "Biome", "Terrain", "Visibilité", "Gomme", "Montagne (tampon)", "Verrouillage" },
                    GUILayout.Width(580));
                GUILayout.FlexibleSpace();
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                switch (_brushCat)
                {
                    case BrushCat.Biome:
                        EditorGUILayout.LabelField("Valeur", GUILayout.Width(55));
                        _biomeValue = BiomePopup(_biomeValue);
                        break;
                    case BrushCat.Terrain:
                        EditorGUILayout.LabelField("Valeur", GUILayout.Width(55));
                        _terrainValue = TerrainPopup(_terrainValue);
                        EditorGUILayout.LabelField(
                            _terrainValue == TerrainType.Sol ? "(marchable)" : "(obstacle)",
                            EditorStyles.miniLabel, GUILayout.Width(80));
                        break;
                    case BrushCat.Visibilite:
                        EditorGUILayout.LabelField("Valeur", GUILayout.Width(55));
                        _hiddenValue = GUILayout.Toolbar(_hiddenValue ? 0 : 1,
                            new[] { "Cacher (arbre)", "Révéler (sol)" }, GUILayout.Width(220)) == 0;
                        break;
                    case BrushCat.Gomme:
                        EditorGUILayout.LabelField(
                            "Remet la case à : sol révélé, biome par défaut (enlève aussi le verrou).",
                            EditorStyles.miniLabel);
                        break;
                    case BrushCat.Verrouillage:
                        EditorGUILayout.LabelField(
                            "Clic gauche verrouille, clic droit déverrouille. La case garde son " +
                            "visuel ; elle devient non révélable et infranchissable (déplacement + saut).",
                            EditorStyles.miniLabel);
                        break;
                }
                GUILayout.FlexibleSpace();
            }
        }
    }

    private static BiomeType BiomePopup(BiomeType v)
    {
        var opts = new[] { BiomeType.Forest, BiomeType.Beach, BiomeType.Cave, BiomeType.FirForest };
        int idx = Mathf.Max(0, System.Array.IndexOf(opts, v));
        idx = EditorGUILayout.Popup(idx, new[] { "Forêt", "Plage", "Grotte", "Forêt sapin" }, GUILayout.Width(120));
        return opts[idx];
    }

    private static TerrainType TerrainPopup(TerrainType v)
    {
        // Montagne retirée des pinceaux : elle se pose via l atelier Montagnes + tampon.
        var opts = new[] { TerrainType.Sol, TerrainType.Eau, TerrainType.MurGrotte,
                           TerrainType.Vide };
        int idx = Mathf.Max(0, System.Array.IndexOf(opts, v));
        idx = EditorGUILayout.Popup(idx,
            new[] { "Sol", "Eau", "Mur de grotte", "Vide (trou)" }, GUILayout.Width(160));
        return opts[idx];
    }

    // =========================================================================
    // Grille (aperçu + peinture)
    // =========================================================================

    private void DrawGrid()
    {
        int w = _stage.width, h = _stage.height;
        float totalW = w * CellPx, totalH = h * CellPx;

        _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
        Rect grid = GUILayoutUtility.GetRect(totalW, totalH, GUILayout.ExpandWidth(false), GUILayout.ExpandHeight(false));

        // Dessin uniquement en phase Repaint (jamais pendant Layout).
        if (Event.current.type == EventType.Repaint)
        {
            // y = 0 est en BAS (comme en jeu) → ligne écran = h-1-y.
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var sc = _stage.Get(x, y);
                    var r = CellRect(grid, x, y, h);
                    EditorGUI.DrawRect(r, CellColor(sc));
                    if (sc.locked)
                    {
                        // Verrou : voile cyan translucide + liseré. Le visuel de biome
                        // reste visible dessous.
                        EditorGUI.DrawRect(r, new Color(0.10f, 0.80f, 0.95f, 0.30f));
                        var b = new Color(0.15f, 0.95f, 1f, 0.95f);
                        EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 2f), b);
                        EditorGUI.DrawRect(new Rect(r.x, r.y + r.height - 2f, r.width, 2f), b);
                        EditorGUI.DrawRect(new Rect(r.x, r.y, 2f, r.height), b);
                        EditorGUI.DrawRect(new Rect(r.x + r.width - 2f, r.y, 2f, r.height), b);
                    }
                }

            DrawGridLines(grid, w, h);

            // Repère PERSISTANT des montagnes déjà tamponnées (visible même quand on
            // peint autre chose, et à la réouverture du stage). Découpé à la grille.
            if (_stage.mountains != null)
            {
                var placed = new Color(0.55f, 0.40f, 0.22f, 0.70f);
                foreach (var m in _stage.mountains)
                {
                    if (m.config == null) continue;
                    foreach (var fp in m.config.Footprint())
                    {
                        int gx = m.anchor.x + fp.Item1, gy = m.anchor.y + fp.Item2;
                        if (gx < 0 || gy < 0 || gx >= w || gy >= h) continue;
                        EditorGUI.DrawRect(CellRect(grid, gx, gy, h), placed);
                    }
                }
            }

            // Aperçu LIVE du tampon en cours de placement (orange vif, par-dessus) —
            // seulement avec le pinceau Montagne actif.
            if (_brushCat == BrushCat.Montagne && _stampCfg != null)
            {
                var orange = new Color(1f, 0.55f, 0.1f, 0.55f);
                foreach (var fp in _stampCfg.Footprint())
                {
                    int gx = _stampX + fp.Item1, gy = _stampY + fp.Item2;
                    if (gx < 0 || gy < 0 || gx >= w || gy >= h) continue;
                    EditorGUI.DrawRect(CellRect(grid, gx, gy, h), orange);
                }
            }

            // Aperçu du rectangle en cours
            if (_dragging && _tool == Tool.Rectangle && _hoverCell.x >= 0)
            {
                var (x0, y0, x1, y1) = RectBounds(_dragStart, _hoverCell);
                Rect a = CellRect(grid, x0, y1, h);      // coin haut-gauche à l écran
                Rect b = CellRect(grid, x1, y0, h);      // coin bas-droite à l écran
                Rect sel = Rect.MinMaxRect(a.xMin, a.yMin, b.xMax, b.yMax);
                Handles.DrawSolidRectangleWithOutline(sel, new Color(1f, 1f, 1f, 0.12f), Color.white);
            }
        }

        HandleMouse(grid, w, h);
        EditorGUILayout.EndScrollView();
    }

    private static Rect CellRect(Rect grid, int x, int y, int h)
    {
        return new Rect(grid.x + x * CellPx, grid.y + (h - 1 - y) * CellPx, CellPx - 1f, CellPx - 1f);
    }

    private static void DrawGridLines(Rect grid, int w, int h)
    {
        Handles.color = new Color(0f, 0f, 0f, 0.25f);
        for (int x = 0; x <= w; x++)
            Handles.DrawLine(new Vector3(grid.x + x * CellPx, grid.y), new Vector3(grid.x + x * CellPx, grid.y + h * CellPx));
        for (int y = 0; y <= h; y++)
            Handles.DrawLine(new Vector3(grid.x, grid.y + y * CellPx), new Vector3(grid.x + w * CellPx, grid.y + y * CellPx));
        Handles.color = Color.white;
    }

    private void HandleMouse(Rect grid, int w, int h)
    {
        var e = Event.current;
        if (e.type == EventType.MouseDown && e.button != 0 && e.button != 1) return;

        Vector2 local = e.mousePosition - grid.position;
        bool inside = local.x >= 0 && local.y >= 0 && local.x < w * CellPx && local.y < h * CellPx;

        Vector2Int cell = new Vector2Int(-1, -1);
        if (inside)
        {
            int cx = (int)(local.x / CellPx);
            int row = (int)(local.y / CellPx);
            int cy = h - 1 - row;
            cell = new Vector2Int(Mathf.Clamp(cx, 0, w - 1), Mathf.Clamp(cy, 0, h - 1));
        }
        _hoverCell = cell;

        // Pinceau Montagne (tampon) : le clic pose l ancre, on ne peint pas.
        // Reprendre un autre pinceau (change _brushCat) ressort du mode tampon.
        if (_brushCat == BrushCat.Montagne && _stampCfg != null)
        {
            if (e.type == EventType.MouseDown && inside)
            {
                _stampX = cell.x; _stampY = cell.y;
                Repaint(); e.Use();
            }
            else if (e.type == EventType.MouseMove) Repaint();
            return;
        }

        switch (e.type)
        {
            case EventType.MouseDown:
                if (!inside) break;
                _dragErase = e.button == 1 || _brushCat == BrushCat.Gomme;
                Undo.RecordObject(_stage, "Peindre le stage");

                if (_tool == Tool.Remplissage) { Fill(cell, _dragErase); AfterEdit(); }
                else if (_tool == Tool.Pinceau) { Paint(cell, _dragErase); _dragging = true; }
                else /* Rectangle */ { _dragStart = cell; _dragging = true; }
                e.Use();
                break;

            case EventType.MouseDrag:
                if (!_dragging) break;
                if (_tool == Tool.Pinceau && inside) Paint(cell, _dragErase);
                Repaint();
                e.Use();
                break;

            case EventType.MouseUp:
                if (!_dragging) break;
                if (_tool == Tool.Rectangle && _dragStart.x >= 0 && cell.x >= 0)
                    PaintRect(_dragStart, cell, _dragErase);
                _dragging = false;
                AfterEdit();
                e.Use();
                break;

            case EventType.MouseMove:
                Repaint();
                break;
        }
    }

    // =========================================================================
    // Application du pinceau
    // =========================================================================

    private void Paint(Vector2Int c, bool erase)
    {
        if (c.x < 0) return;
        _stage.Set(c.x, c.y, Brushed(_stage.Get(c.x, c.y), erase));
    }

    private void PaintRect(Vector2Int a, Vector2Int b, bool erase)
    {
        var (x0, y0, x1, y1) = RectBounds(a, b);
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                _stage.Set(x, y, Brushed(_stage.Get(x, y), erase));
    }

    private void Fill(Vector2Int start, bool erase)
    {
        if (start.x < 0) return;
        int w = _stage.width, h = _stage.height;
        StageCell target = _stage.Get(start.x, start.y);

        var seen = new bool[w, h];
        var stack = new Stack<Vector2Int>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var p = stack.Pop();
            if (p.x < 0 || p.y < 0 || p.x >= w || p.y >= h) continue;
            if (seen[p.x, p.y]) continue;
            if (!SameAspect(_stage.Get(p.x, p.y), target)) continue;
            seen[p.x, p.y] = true;

            _stage.Set(p.x, p.y, Brushed(_stage.Get(p.x, p.y), erase));

            stack.Push(new Vector2Int(p.x + 1, p.y));
            stack.Push(new Vector2Int(p.x - 1, p.y));
            stack.Push(new Vector2Int(p.x, p.y + 1));
            stack.Push(new Vector2Int(p.x, p.y - 1));
        }
    }

    /// <summary>Deux cases « identiques » pour le remplissage (biome + terrain + caché).</summary>
    private static bool SameAspect(StageCell a, StageCell b)
        => a.biome == b.biome && a.terrain == b.terrain && a.hidden == b.hidden;

    private StageCell Brushed(StageCell c, bool erase)
    {
        // Verrouillage : garde tout le reste de la case, ne touche qu au verrou.
        // Clic gauche verrouille, clic droit (erase) déverrouille.
        if (_brushCat == BrushCat.Verrouillage)
        {
            c.locked = !erase;
            return c;
        }

        if (erase || _brushCat == BrushCat.Gomme)
        {
            c.biome = _stage.defaultBiome;
            c.terrain = TerrainType.Sol;
            c.hidden = false;
            c.content = CellContent.Empty;
            c.locked = false;   // gommer enlève aussi le verrou
            return c;
        }

        switch (_brushCat)
        {
            case BrushCat.Biome:
                c.biome = _biomeValue;
                break;
            case BrushCat.Terrain:
                c.terrain = _terrainValue;
                if (TerrainRules.IsObstacle(_terrainValue)) c.hidden = false; // un obstacle n est pas caché
                break;
            case BrushCat.Visibilite:
                // On ne cache que du sol (un obstacle n a pas d arbre).
                if (!TerrainRules.IsObstacle(c.terrain)) c.hidden = _hiddenValue;
                break;
        }
        return c;
    }

    private static (int x0, int y0, int x1, int y1) RectBounds(Vector2Int a, Vector2Int b)
        => (Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));

    // =========================================================================
    // Validation
    // =========================================================================

    private void DrawValidation()
    {
        _stage.CountTerrain(out int hidden, out int obstacles, out int revealed);
        var errors = new List<string>();
        var warnings = new List<string>();
        _stage.Validate(errors, warnings);

        EditorGUILayout.LabelField(
            $"Cachées : {hidden}   ·   Sol révélé : {revealed}   ·   Obstacles : {obstacles}",
            EditorStyles.miniLabel);

        foreach (var w in warnings) EditorGUILayout.HelpBox(w, MessageType.Warning);
        foreach (var er in errors) EditorGUILayout.HelpBox(er, MessageType.Error);
        if (errors.Count == 0 && warnings.Count == 0)
            EditorGUILayout.HelpBox("Stage valide.", MessageType.Info);
    }

    // =========================================================================
    // Couleurs d aperçu
    // =========================================================================

    private static Color CellColor(StageCell c)
    {
        switch (c.terrain)
        {
            case TerrainType.Eau: return new Color(0.26f, 0.51f, 0.85f);
            case TerrainType.MurGrotte: return new Color(0.15f, 0.15f, 0.18f);
            case TerrainType.Montagne: return new Color(0.45f, 0.37f, 0.29f);
            case TerrainType.Vide: return new Color(0.02f, 0.02f, 0.03f); // trou (invisible en jeu)
        }
        switch (c.biome)
        {
            case BiomeType.Beach:
                return c.hidden ? new Color(0.46f, 0.60f, 0.30f) : new Color(0.90f, 0.82f, 0.58f);
            case BiomeType.Cave:
                return c.hidden ? new Color(0.22f, 0.22f, 0.26f) : new Color(0.42f, 0.42f, 0.46f);
            case BiomeType.FirForest:
                return c.hidden ? new Color(0.10f, 0.26f, 0.20f) : new Color(0.34f, 0.58f, 0.40f);
            default: // Forest
                return c.hidden ? new Color(0.13f, 0.32f, 0.16f) : new Color(0.40f, 0.70f, 0.35f);
        }
    }

    // =========================================================================
    // Fichier
    // =========================================================================

    private void AfterEdit()
    {
        // L éditeur devient la source : on débranche l import ASCII automatique,
        // tout en gardant un miroir texte lisible / exportable.
        _stage.useAsciiAsSource = false;
        _stage.asciiSource = _stage.ToAscii();
        EditorUtility.SetDirty(_stage);
        Repaint();
    }

    private void CreateNew()
    {
        string path = EditorUtility.SaveFilePanelInProject(
            "Nouveau stage", "StageConfig", "asset", "Où enregistrer le stage ?");
        if (string.IsNullOrEmpty(path)) return;

        var asset = CreateInstance<StageConfig>();
        asset.displayName = System.IO.Path.GetFileNameWithoutExtension(path);
        asset.useAsciiAsSource = false;
        asset.EnsureCells();
        AssetDatabase.CreateAsset(asset, path);
        AssetDatabase.SaveAssets();

        _stage = asset;
        SyncEditSize();
    }

    private void Duplicate()
    {
        string src = AssetDatabase.GetAssetPath(_stage);
        if (string.IsNullOrEmpty(src)) return;
        string dst = AssetDatabase.GenerateUniqueAssetPath(src);
        if (AssetDatabase.CopyAsset(src, dst))
        {
            AssetDatabase.SaveAssets();
            _stage = AssetDatabase.LoadAssetAtPath<StageConfig>(dst);
            SyncEditSize();
        }
    }

    private void Save()
    {
        EditorUtility.SetDirty(_stage);
        AssetDatabase.SaveAssets();
        ShowNotification(new GUIContent("Stage enregistré"));
    }

    // =========================================================================
    // MODE ENNEMIS — édition d une ArenaConfig (liste d ennemis + positions)
    // =========================================================================

    private void OnGUIEnnemis()
    {
        DrawConfigFileBar();
        if (_config == null)
        {
            EditorGUILayout.HelpBox(
                "Sélectionne une ArenaConfig existante, ou clique « Nouvelle ».\n" +
                "Peins les ennemis sur la grille. Option : un stage en fond (grisé) " +
                "pour voir où ils tombent. La config reste indépendante du stage.",
                MessageType.Info);
            return;
        }

        EditorGUILayout.Space(4);
        DrawConfigSizeBar();
        EditorGUILayout.Space(4);
        DrawEnemyPalette();
        EditorGUILayout.Space(6);
        DrawEnemyGrid();
        EditorGUILayout.Space(4);
        DrawConfigValidation();
    }

    private void DrawConfigFileBar()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            var picked = (ArenaConfig)EditorGUILayout.ObjectField(
                _config, typeof(ArenaConfig), false, GUILayout.Width(200));
            if (picked != _config) { _config = picked; SyncConfigSize(); }

            if (GUILayout.Button("Nouvelle", EditorStyles.toolbarButton, GUILayout.Width(70)))
                CreateNewConfig();
            using (new EditorGUI.DisabledScope(_config == null))
            {
                if (GUILayout.Button("Dupliquer", EditorStyles.toolbarButton, GUILayout.Width(80)))
                    DuplicateConfig();
                if (GUILayout.Button("Enregistrer", EditorStyles.toolbarButton, GUILayout.Width(90)))
                    SaveConfig();
            }
            GUILayout.FlexibleSpace();
        }

        if (_config == null) return;

        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginChangeCheck();
            string name = EditorGUILayout.TextField("Nom", _config.displayName);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_config, "Renommer la config");
                _config.displayName = name;
                EditorUtility.SetDirty(_config);
            }
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField("Stage en fond", GUILayout.Width(90));
            _refStage = (StageConfig)EditorGUILayout.ObjectField(_refStage, typeof(StageConfig), false, GUILayout.Width(200));
            using (new EditorGUI.DisabledScope(_refStage == null))
            {
                if (GUILayout.Button("Caler la taille sur le stage", GUILayout.Width(190)) && _refStage != null)
                {
                    Undo.RecordObject(_config, "Caler la taille");
                    _config.gridWidth = Mathf.Clamp(_refStage.width, 3, 30);
                    _config.gridHeight = Mathf.Clamp(_refStage.height, 3, 30);
                    ClampEnemies();
                    SyncConfigSize();
                    EditorUtility.SetDirty(_config);
                }
            }
            GUILayout.FlexibleSpace();
        }
    }

    private void DrawConfigSizeBar()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField("Taille", GUILayout.Width(45));
            _cfgEditW = EditorGUILayout.IntField(_cfgEditW, GUILayout.Width(45));
            EditorGUILayout.LabelField("×", GUILayout.Width(12));
            _cfgEditH = EditorGUILayout.IntField(_cfgEditH, GUILayout.Width(45));
            if (GUILayout.Button("Appliquer", GUILayout.Width(80)))
            {
                Undo.RecordObject(_config, "Redimensionner la config");
                _config.gridWidth = Mathf.Max(3, _cfgEditW);
                _config.gridHeight = Mathf.Max(3, _cfgEditH);
                ClampEnemies();
                SyncConfigSize();
                EditorUtility.SetDirty(_config);
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField("Clic gauche = poser · clic droit = retirer", EditorStyles.miniLabel);
        }
    }

    private void DrawEnemyPalette()
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Outil", GUILayout.Width(45));
                int t = GUILayout.Toolbar(Mathf.Min((int)_tool, 1),
                    new[] { "Pinceau", "Rectangle" }, GUILayout.Width(220));
                _tool = (Tool)t;    // 0 = Pinceau, 1 = Rectangle
                GUILayout.FlexibleSpace();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Ennemi", GUILayout.Width(55));
                _enemyIdx = EditorGUILayout.Popup(Mathf.Clamp(_enemyIdx, 0, EnemyNames.Length - 1),
                    EnemyNames, GUILayout.Width(160));
                Rect sw = GUILayoutUtility.GetRect(16, 16, GUILayout.Width(16), GUILayout.Height(16));
                if (Event.current.type == EventType.Repaint)
                    EditorGUI.DrawRect(sw, EnemyPalette[Mathf.Clamp(_enemyIdx, 0, EnemyPalette.Length - 1)]);
                GUILayout.FlexibleSpace();
            }
        }
    }

    private void DrawEnemyGrid()
    {
        int w = _config.gridWidth, h = _config.gridHeight;
        float totalW = w * CellPx, totalH = h * CellPx;

        _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
        Rect grid = GUILayoutUtility.GetRect(totalW, totalH, GUILayout.ExpandWidth(false), GUILayout.ExpandHeight(false));

        if (Event.current.type == EventType.Repaint)
        {
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    Color bg = (_refStage != null && _refStage.IsInside(x, y))
                        ? Fade(CellColor(_refStage.Get(x, y)))
                        : new Color(0.30f, 0.30f, 0.33f);
                    EditorGUI.DrawRect(CellRect(grid, x, y, h), bg);
                }
            DrawGridLines(grid, w, h);

            foreach (var e in _config.enemies)
            {
                if (e == null) continue;
                if (e.position.x < 0 || e.position.y < 0 || e.position.x >= w || e.position.y >= h) continue;
                Rect r = CellRect(grid, e.position.x, e.position.y, h);
                Rect inset = new Rect(r.x + 2, r.y + 2, r.width - 4, r.height - 4);
                EditorGUI.DrawRect(inset, EnemyColorOf(e.enemyType));
                GUI.Label(r, EnemyCodeOf(e.enemyType), MarkStyle());
            }

            if (_dragging && _tool == Tool.Rectangle && _hoverCell.x >= 0)
            {
                var (x0, y0, x1, y1) = RectBounds(_dragStart, _hoverCell);
                Rect a = CellRect(grid, x0, y1, h);
                Rect b = CellRect(grid, x1, y0, h);
                Rect sel = Rect.MinMaxRect(a.xMin, a.yMin, b.xMax, b.yMax);
                Handles.DrawSolidRectangleWithOutline(sel, new Color(1f, 1f, 1f, 0.12f), Color.white);
            }
        }

        HandleEnemyMouse(grid, w, h);
        EditorGUILayout.EndScrollView();
    }

    private void HandleEnemyMouse(Rect grid, int w, int h)
    {
        var e = Event.current;
        if (e.type == EventType.MouseDown && e.button != 0 && e.button != 1) return;

        Vector2 local = e.mousePosition - grid.position;
        bool inside = local.x >= 0 && local.y >= 0 && local.x < w * CellPx && local.y < h * CellPx;

        Vector2Int cell = new Vector2Int(-1, -1);
        if (inside)
        {
            int cx = (int)(local.x / CellPx);
            int row = (int)(local.y / CellPx);
            cell = new Vector2Int(Mathf.Clamp(cx, 0, w - 1), Mathf.Clamp(h - 1 - row, 0, h - 1));
        }
        _hoverCell = cell;

        switch (e.type)
        {
            case EventType.MouseDown:
                if (!inside) break;
                _dragErase = e.button == 1;
                if (_tool == Tool.Rectangle) { _dragStart = cell; _dragging = true; }
                else
                {
                    if (_dragErase) RemoveEnemy(cell); else PlaceEnemy(cell);
                    _dragging = true;
                }
                e.Use();
                break;

            case EventType.MouseDrag:
                if (!_dragging) break;
                if (_tool != Tool.Rectangle && inside)
                {
                    if (_dragErase) RemoveEnemy(cell); else PlaceEnemy(cell);
                }
                Repaint();
                e.Use();
                break;

            case EventType.MouseUp:
                if (!_dragging) break;
                if (_tool == Tool.Rectangle && _dragStart.x >= 0 && cell.x >= 0)
                {
                    var (x0, y0, x1, y1) = RectBounds(_dragStart, cell);
                    Undo.RecordObject(_config, "Poser des ennemis");
                    for (int x = x0; x <= x1; x++)
                        for (int y = y0; y <= y1; y++)
                        {
                            if (_dragErase) RemoveEnemyNoUndo(new Vector2Int(x, y));
                            else PlaceEnemyNoUndo(new Vector2Int(x, y));
                        }
                    EditorUtility.SetDirty(_config);
                }
                _dragging = false;
                e.Use();
                break;

            case EventType.MouseMove:
                Repaint();
                break;
        }
    }

    // --- Opérations sur la liste d ennemis ---

    private void PlaceEnemy(Vector2Int c)
    {
        if (c.x < 0) return;
        Undo.RecordObject(_config, "Poser un ennemi");
        PlaceEnemyNoUndo(c);
        EditorUtility.SetDirty(_config);
    }

    private void PlaceEnemyNoUndo(Vector2Int c)
    {
        if (c.x < 0) return;
        var type = EnemyTypes[Mathf.Clamp(_enemyIdx, 0, EnemyTypes.Length - 1)];
        int i = IndexOfEnemyAt(c);
        if (i >= 0) _config.enemies[i].enemyType = type;
        else _config.enemies.Add(new ArenaConfig.EnemySpawnEntry { enemyType = type, position = c });
    }

    private void RemoveEnemy(Vector2Int c)
    {
        int i = IndexOfEnemyAt(c);
        if (i < 0) return;
        Undo.RecordObject(_config, "Retirer un ennemi");
        _config.enemies.RemoveAt(i);
        EditorUtility.SetDirty(_config);
    }

    private void RemoveEnemyNoUndo(Vector2Int c)
    {
        int i = IndexOfEnemyAt(c);
        if (i >= 0) _config.enemies.RemoveAt(i);
    }

    private int IndexOfEnemyAt(Vector2Int c)
    {
        var list = _config.enemies;
        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            if (e != null && e.position.x == c.x && e.position.y == c.y) return i;
        }
        return -1;
    }

    private void ClampEnemies()
    {
        foreach (var e in _config.enemies)
        {
            if (e == null) continue;
            e.position.x = Mathf.Clamp(e.position.x, 0, _config.gridWidth - 1);
            e.position.y = Mathf.Clamp(e.position.y, 0, _config.gridHeight - 1);
        }
    }

    private void DrawConfigValidation()
    {
        int count = 0;
        foreach (var e in _config.enemies) if (e != null) count++;
        EditorGUILayout.LabelField($"Ennemis : {count}", EditorStyles.miniLabel);

        if (count == 0)
            EditorGUILayout.HelpBox("Aucun ennemi : cette config ne déclenchera pas de combat.", MessageType.Warning);

        if (_refStage != null)
        {
            int onObstacle = 0;
            foreach (var e in _config.enemies)
            {
                if (e == null) continue;
                if (!_refStage.IsInside(e.position.x, e.position.y)) continue;
                if (TerrainRules.IsObstacle(_refStage.Get(e.position.x, e.position.y).terrain)) onObstacle++;
            }
            if (onObstacle > 0)
                EditorGUILayout.HelpBox(
                    $"{onObstacle} ennemi(s) sur un obstacle du stage de fond : ils seront ignorés en jeu.",
                    MessageType.Warning);
        }
    }

    // --- Rendu des marqueurs d ennemis ---

    private static Color EnemyColorOf(CellContent t)
    {
        int i = System.Array.IndexOf(EnemyTypes, t);
        return EnemyPalette[Mathf.Clamp(i < 0 ? 0 : i, 0, EnemyPalette.Length - 1)];
    }

    private static string EnemyCodeOf(CellContent t)
    {
        int i = System.Array.IndexOf(EnemyTypes, t);
        return (i >= 0 && i < EnemyCodes.Length) ? EnemyCodes[i] : "?";
    }

    private static Color Fade(Color c)
        => new Color(c.r * 0.55f + 0.18f, c.g * 0.55f + 0.18f, c.b * 0.55f + 0.18f, 1f);

    private GUIStyle MarkStyle()
    {
        if (_markStyle == null)
        {
            _markStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 9
            };
            _markStyle.normal.textColor = Color.white;
        }
        return _markStyle;
    }

    // --- Fichier (config) ---

    private void SyncConfigSize()
    {
        if (_config == null) return;
        _cfgEditW = _config.gridWidth;
        _cfgEditH = _config.gridHeight;
    }

    private void CreateNewConfig()
    {
        string path = EditorUtility.SaveFilePanelInProject(
            "Nouvelle config d'ennemis", "ArenaConfig", "asset", "Où enregistrer la config ?");
        if (string.IsNullOrEmpty(path)) return;

        var asset = CreateInstance<ArenaConfig>();
        asset.displayName = System.IO.Path.GetFileNameWithoutExtension(path);
        AssetDatabase.CreateAsset(asset, path);
        AssetDatabase.SaveAssets();

        _config = asset;
        SyncConfigSize();
    }

    private void DuplicateConfig()
    {
        string src = AssetDatabase.GetAssetPath(_config);
        if (string.IsNullOrEmpty(src)) return;
        string dst = AssetDatabase.GenerateUniqueAssetPath(src);
        if (AssetDatabase.CopyAsset(src, dst))
        {
            AssetDatabase.SaveAssets();
            _config = AssetDatabase.LoadAssetAtPath<ArenaConfig>(dst);
            SyncConfigSize();
        }
    }

    private void SaveConfig()
    {
        EditorUtility.SetDirty(_config);
        AssetDatabase.SaveAssets();
        ShowNotification(new GUIContent("Config enregistrée"));
    }

    // =========================================================================
    // ATELIER MONTAGNES (étape 8) — composer un MountainConfig à partir des pièces
    // =========================================================================

    private static PieceType[] Palette()
    {
        if (_paletteCache == null)
        {
            var all = (PieceType[])System.Enum.GetValues(typeof(PieceType));
            var list = new List<PieceType>();
            foreach (var p in all)
                if (p != PieceType.FaceLeftCave && p != PieceType.FaceRightCave) list.Add(p);
            _paletteCache = list.ToArray();
        }
        return _paletteCache;
    }

    private Sprite PieceSprite(PieceType t) => _mtnSprites != null ? _mtnSprites.Get(t) : null;

    private void OnGUIMontagnes()
    {
        DrawMtnFileBar();
        if (_mtn == null)
        {
            EditorGUILayout.HelpBox(
                "Sélectionne un MountainConfig, ou clique « Nouveau ».\n" +
                "Assemble une montagne avec les pièces (clic gauche pose la pièce " +
                "sélectionnée, clic droit retire). Enregistre-la, puis tamponne-la " +
                "sur un stage depuis l onglet Terrain.",
                MessageType.Info);
            return;
        }

        EditorGUILayout.Space(4);
        DrawMtnSizeBar();
        EditorGUILayout.Space(4);
        DrawMtnPalette();
        EditorGUILayout.Space(6);
        DrawMtnGrid();
        EditorGUILayout.Space(4);

        var fp = _mtn.Footprint();
        EditorGUILayout.LabelField(
            $"{_mtn.PieceCount} pièce(s) — empreinte {fp.Count} case(s). " +
            "Clic gauche : poser. Clic droit : retirer.", EditorStyles.miniLabel);
        if (_mtnSprites == null)
            EditorGUILayout.HelpBox("Assigne un MountainSpriteSet pour voir les pièces.", MessageType.Warning);
    }

    private void DrawMtnFileBar()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            var picked = (MountainConfig)EditorGUILayout.ObjectField(
                _mtn, typeof(MountainConfig), false, GUILayout.Width(220));
            if (picked != _mtn) { _mtn = picked; if (_mtn != null) { _mtnEditW = _mtn.workshopWidth; _mtnEditH = _mtn.workshopHeight; } }

            if (GUILayout.Button("Nouveau", EditorStyles.toolbarButton, GUILayout.Width(70)))
                CreateNewMtn();
            using (new EditorGUI.DisabledScope(_mtn == null))
                if (GUILayout.Button("Enregistrer", EditorStyles.toolbarButton, GUILayout.Width(90)))
                    SaveMtn();
            GUILayout.FlexibleSpace();
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField("Sprites", GUILayout.Width(50));
            _mtnSprites = (MountainSpriteSet)EditorGUILayout.ObjectField(
                _mtnSprites, typeof(MountainSpriteSet), false, GUILayout.Width(220));
        }

        if (_mtn != null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                string name = EditorGUILayout.TextField("Nom", _mtn.displayName);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_mtn, "Renommer montagne");
                    _mtn.displayName = name;
                    EditorUtility.SetDirty(_mtn);
                }
            }
        }
    }

    private void DrawMtnSizeBar()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField("Grille atelier", GUILayout.Width(90));
            EditorGUILayout.LabelField("L", GUILayout.Width(12));
            _mtnEditW = Mathf.Clamp(EditorGUILayout.IntField(_mtnEditW, GUILayout.Width(44)), 1, 60);
            EditorGUILayout.LabelField("H", GUILayout.Width(12));
            _mtnEditH = Mathf.Clamp(EditorGUILayout.IntField(_mtnEditH, GUILayout.Width(44)), 1, 60);
            if (GUILayout.Button("Appliquer", GUILayout.Width(80)))
            {
                Undo.RecordObject(_mtn, "Redimensionner atelier");
                _mtn.workshopWidth = _mtnEditW;
                _mtn.workshopHeight = _mtnEditH;
                EditorUtility.SetDirty(_mtn);
            }
        }
    }

    private void DrawMtnPalette()
    {
        var pal = Palette();
        const float th = 46f;
        int cols = 8;
        int rows = (pal.Length + cols - 1) / cols;
        Rect area = GUILayoutUtility.GetRect(cols * th, rows * th, GUILayout.ExpandWidth(false));
        var e = Event.current;

        for (int i = 0; i < pal.Length; i++)
        {
            int cx = i % cols, cy = i / cols;
            Rect r = new Rect(area.x + cx * th, area.y + cy * th, th - 2f, th - 2f);
            if (e.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, pal[i] == _mtnPiece
                    ? new Color(0.25f, 0.5f, 0.9f, 1f)
                    : new Color(0.18f, 0.18f, 0.20f, 1f));
                DrawPiece(new Rect(r.x + 3, r.y + 3, r.width - 6, r.height - 6), PieceSprite(pal[i]));
            }
            if (e.type == EventType.MouseDown && r.Contains(e.mousePosition))
            {
                _mtnPiece = pal[i]; Repaint(); e.Use();
            }
        }
    }

    private void DrawMtnGrid()
    {
        int w = _mtn.workshopWidth, h = _mtn.workshopHeight;
        _mtnScroll = EditorGUILayout.BeginScrollView(_mtnScroll, GUILayout.ExpandHeight(true));
        Rect grid = GUILayoutUtility.GetRect(w * CellPx, h * CellPx,
            GUILayout.ExpandWidth(false), GUILayout.ExpandHeight(false));

        if (Event.current.type == EventType.Repaint)
        {
            var fp = _mtn.Footprint();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    EditorGUI.DrawRect(CellRect(grid, x, y, h),
                        fp.Contains((x, y)) ? new Color(0.30f, 0.25f, 0.20f) : new Color(0.12f, 0.12f, 0.14f));

            DrawGridLines(grid, w, h);

            if (_mtn.pieces != null)
                foreach (var p in _mtn.pieces)
                {
                    int ph = Mathf.Max(1, MountainPieceData.GetHeight(p.type));
                    DrawPiece(PieceRect(grid, p.x, p.y, ph, h), PieceSprite(p.type));
                }
        }

        HandleMtnMouse(grid, w, h);
        EditorGUILayout.EndScrollView();
    }

    // Rect écran d une pièce de hauteur ph, case du bas en (x,y). y=0 est en bas.
    private static Rect PieceRect(Rect grid, int x, int y, int ph, int gridH)
    {
        float top = grid.y + (gridH - 1 - (y + ph - 1)) * CellPx;
        return new Rect(grid.x + x * CellPx, top, CellPx - 1f, ph * CellPx - 1f);
    }

    private void DrawPiece(Rect r, Sprite sp)
    {
        if (sp == null || sp.texture == null)
        {
            EditorGUI.DrawRect(r, new Color(0.5f, 0.3f, 0.3f, 0.55f));
            return;
        }
        var t = sp.texture;
        var tc = new Rect(sp.rect.x / t.width, sp.rect.y / t.height,
                          sp.rect.width / t.width, sp.rect.height / t.height);
        GUI.DrawTextureWithTexCoords(r, t, tc);
    }

    private void HandleMtnMouse(Rect grid, int w, int h)
    {
        var e = Event.current;
        if (e.type != EventType.MouseDown)
        {
            if (e.type == EventType.MouseMove) Repaint();
            return;
        }
        Vector2 local = e.mousePosition - grid.position;
        if (local.x < 0 || local.y < 0 || local.x >= w * CellPx || local.y >= h * CellPx) return;

        int cx = Mathf.Clamp((int)(local.x / CellPx), 0, w - 1);
        int cy = Mathf.Clamp(h - 1 - (int)(local.y / CellPx), 0, h - 1);

        Undo.RecordObject(_mtn, "Éditer montagne");
        if (_mtn.pieces == null) _mtn.pieces = new List<MountainConfig.Piece>();

        if (e.button == 1) // retirer les pièces couvrant la case
        {
            _mtn.pieces.RemoveAll(p =>
            {
                int ph = Mathf.Max(1, MountainPieceData.GetHeight(p.type));
                return p.x == cx && cy >= p.y && cy < p.y + ph;
            });
        }
        else // poser la pièce sélectionnée (case = base de la pièce)
        {
            _mtn.pieces.Add(new MountainConfig.Piece { type = _mtnPiece, x = cx, y = cy });
        }
        EditorUtility.SetDirty(_mtn);
        Repaint();
        e.Use();
    }

    private void CreateNewMtn()
    {
        string path = EditorUtility.SaveFilePanelInProject(
            "Nouvelle montagne", "MountainConfig", "asset", "Où enregistrer la montagne ?");
        if (string.IsNullOrEmpty(path)) return;

        var asset = CreateInstance<MountainConfig>();
        asset.displayName = System.IO.Path.GetFileNameWithoutExtension(path);
        AssetDatabase.CreateAsset(asset, path);
        AssetDatabase.SaveAssets();

        _mtn = asset;
        _mtnEditW = _mtn.workshopWidth;
        _mtnEditH = _mtn.workshopHeight;
    }

    private void SaveMtn()
    {
        EditorUtility.SetDirty(_mtn);
        AssetDatabase.SaveAssets();
        ShowNotification(new GUIContent("Montagne enregistrée"));
    }
}
#endif
