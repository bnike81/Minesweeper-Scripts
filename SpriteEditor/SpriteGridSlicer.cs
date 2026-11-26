#if UNITY_EDITOR
using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

/// <summary>
/// SpriteGridSlicer — slice EN LOT plusieurs feuilles de sprites en grille 64×64,
/// avec Mesh Type = Full Rect (pas de rognage) et pivot au centre. Garantit que le
/// corps et l arme (ou n importe quels calques) gardent le même cadrage et restent
/// synchronisés.
///
/// Usage : sélectionne une ou plusieurs textures dans le Project, puis
///   MinesweeperRPG → Sprites → Slicer la sélection en grille 64×64.
///
/// Pour une autre taille de cellule, change CellW / CellH ci-dessous.
/// </summary>
public static class SpriteGridSlicer
{
    private const int CellW = 64;
    private const int CellH = 64;

    [MenuItem("MinesweeperRPG/Sprites/Slicer la sélection en grille 64x64")]
    public static void SliceSelection()
    {
        var objs = Selection.objects;
        int done = 0, skipped = 0;

        foreach (var o in objs)
        {
            string path = AssetDatabase.GetAssetPath(o);
            if (string.IsNullOrEmpty(path)) { skipped++; continue; }

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (importer == null || tex == null) { skipped++; continue; }

            int w = tex.width, h = tex.height;
            if (w < CellW || h < CellH) { skipped++; continue; }

            // --- Réglages importer : sprite multiple, Full Rect, Point, non compressé ---
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Multiple;
            importer.filterMode = FilterMode.Point;
            importer.textureCompression = TextureImporterCompression.Uncompressed;

            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.spriteMeshType = SpriteMeshType.FullRect;      // pas de rognage
            settings.spriteAlignment = (int)SpriteAlignment.Center; // pivot centre
            importer.SetTextureSettings(settings);

            // --- Génère la grille (gauche→droite, haut→bas), comme le Sprite Editor ---
            var metas = new List<SpriteMetaData>();
            int cols = w / CellW, rows = h / CellH;
            int idx = 0;
            for (int row = 0; row < rows; row++)
            {
                for (int col = 0; col < cols; col++)
                {
                    metas.Add(new SpriteMetaData
                    {
                        // Unity : (0,0) en bas à gauche → la 1ʳᵉ ligne est en haut.
                        rect = new Rect(col * CellW, h - (row + 1) * CellH, CellW, CellH),
                        name = tex.name + "_" + idx,
                        alignment = (int)SpriteAlignment.Center,
                        pivot = new Vector2(0.5f, 0.5f)
                    });
                    idx++;
                }
            }

            importer.spritesheet = metas.ToArray();
            EditorUtility.SetDirty(importer);
            importer.SaveAndReimport();
            done++;
        }

        AssetDatabase.Refresh();
        Debug.Log($"<color=#66DDFF>[SpriteGridSlicer]</color> {done} texture(s) slicée(s) en " +
                  $"{CellW}x{CellH} (Full Rect, pivot centre), {skipped} ignorée(s).");
    }
}
#endif