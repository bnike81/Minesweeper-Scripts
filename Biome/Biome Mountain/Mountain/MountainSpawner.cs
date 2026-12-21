using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// MountainSpawner — Orchestre la génération de montagnes via WFC.
///
/// CAVE PATCH : _caveIndex passé au MountainBuilder + GenerateCave après placement.
/// </summary>
public class MountainSpawner : MonoBehaviour
{
    [Header("=== Recette ===")]
    [SerializeField] private MountainRecipe _recipe;

    [Header("=== Sprites centralisés ===")]
    [SerializeField] private MountainSprites _sprites;

    [Header("=== Sorting ===")]
    [SerializeField] private string _sortingLayer = "CellContent";
    [SerializeField] private int _sortingOrder = 2;

    [Header("=== Cave ===")]                                                 // CAVE PATCH
    [Tooltip("Index de cave — 0 = montagne 1, 1 = montagne 2")]             // CAVE PATCH
    [SerializeField] private int _caveIndex = 0;                             // CAVE PATCH

    private bool _generated = false;
    private readonly List<GameObject> _allSpawned = new(128);

    // =========================================================================
    // INIT
    // =========================================================================

    private void Awake()
    {
        // Pas de singleton — plusieurs MountainSpawner peuvent coexister
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnGridExtended>(OnGridExtended);
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
        EventBus.Subscribe<OnWorldReloaded>(OnWorldReloaded);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnGridExtended>(OnGridExtended);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
        EventBus.Unsubscribe<OnWorldReloaded>(OnWorldReloaded);
    }

    private void OnRunStarted(OnRunStarted e)
    {
        _generated = false;
        foreach (var go in _allSpawned) if (go) Destroy(go);
        _allSpawned.Clear();
        MountainBuilder.ClearSliceCache();
    }

    // Monde recharge. La montagne est PROCEDURALE (WFC) et n est pas serialisee —
    // seul son masque l est. On ne peut donc pas la restaurer a l identique.
    //
    // • Si l etat charge est ANTERIEUR a son apparition (niveau charge < niveau
    //   d apparition — cas de la save auto initiale, niveau 1), l ancienne montagne
    //   d avant le game over est devenue flottante au-dessus de la grille revenue en
    //   bas. On DEMONTE l ensemble du bloc montagne — montagne + plateau HighGrid +
    //   grottes rattachees — pour repartir propre. Il se regenerera (nouvelle
    //   generation, accepte) quand le joueur remontera au bon niveau.
    //
    //   IMPORTANT : on deref AUSSI les grottes dans CaveManager. Sans ca, le respawn
    //   a la remontee retomberait sur le garde-anti-doublon de RegisterEntrance et sur
    //   _generatedCaves -> la grotte ne serait jamais recreee (grottes inenterables,
    //   la regression du tour precedent).
    //
    // • Sinon (save posterieure a l apparition, ex. feu de camp niveau avance), la
    //   montagne/les grottes en scene n ont PAS ete detruites par le chargement : on
    //   ne touche a rien. Les reinitialiser les ferait disparaitre sans respawn.
    private void OnWorldReloaded(OnWorldReloaded e)
    {
        if (_recipe == null) return;
        if (e.Level >= _recipe.spawnAtLevel) return;   // save posterieure : ne rien toucher

        // Montagne
        _generated = false;
        foreach (var go in _allSpawned) if (go) Destroy(go);
        _allSpawned.Clear();
        MountainBuilder.ClearSliceCache();

        // Plateau HighGrid (cases + visuels)
        HighGrid.Instance?.Clear();

        // Grottes rattachees a la montagne
        CaveManager.Instance?.ResetForReload();

        Debug.Log($"[MountainSpawner] Monde recharge au niveau {e.Level} (< apparition " +
                  $"{_recipe.spawnAtLevel}) : montagne + plateau + grottes demontes, " +
                  $"respawn a la remontee.");
    }

    // =========================================================================
    // DÉCLENCHEMENT
    // =========================================================================

    private void OnGridExtended(OnGridExtended evt)
    {
        if (_recipe == null) return;
        if (evt.Level == _recipe.spawnAtLevel && !_generated)
        {
            if (Random.value <= _recipe.spawnChance)
                StartCoroutine(SpawnMountainNextFrame());
        }

        // NOTE : on NE re-réserve PLUS le plateau à chaque extension. La montagne
        // occupe des rangées FIXES, posées une fois au spawn ; EnsureGridCapacity
        // préserve les cellules existantes (références copiées, drapeaux intacts) et
        // le spawn des nouveaux chunks ne touche que les nouvelles rangées, bien
        // au-dessus. La réservation + le masquage des vues (ClearMainGridPlateau) sont
        // donc déjà définitifs depuis SpawnMountainWFC. L'ancien re-balayage par
        // extension ne faisait que re-parcourir toute la grille pour « 0 case » neuve
        // (voir log : « Plateau réservé : 0 cases ») — coût et bruit inutiles.
    }

    private IEnumerator SpawnMountainNextFrame()
    {
        // Attendre que la grille et le fog soient prêts
        yield return null;
        var gm = GridManager.Instance;
        if (gm == null) yield break;
        while (MainGrid.Instance?.IsSpawning == true) yield return null;
        var fog = FogOfWar.Instance;
        if (fog != null) while (fog.IsBuilding) yield return null;
        yield return null;

        if (_recipe == null || _sprites == null) yield break;

        _generated = true;
        SpawnMountainWFC(gm);
    }

    // =========================================================================
    // GÉNÉRATION WFC
    // =========================================================================

    private void SpawnMountainWFC(GridManager gm)
    {
        // Position de la base
        int ext = GameManager.Instance?.GridHeightExtensionPerLevel ?? 16;
        int totalMtnHeight = _recipe.midTotalHeight + 12; // base(5) + mid + top(~7)
        int baseY = gm.Height - ext + ext / 3;
        // S'assurer que le sommet reste dans la grille
        baseY = Mathf.Clamp(baseY, 4, gm.Height - totalMtnHeight - 2);
        int baseX = gm.Width / 2;

        Debug.Log($"[MountainSpawner] WFC spawn '{_recipe.recipeName}' " +
                  $"baseX={baseX} baseY={baseY} level={_recipe.spawnAtLevel}");

        // Générer la séquence de pièces via WFC
        var wfc = new MountainWFCGenerator();
        wfc.Generate(_recipe, baseX, baseY, gm.Width);

        // Créer le builder pour placer les sprites
        var builder = new MountainBuilder(
            _sprites, gm.CellStep, gm,
            transform, _sortingLayer, _sortingOrder,
            _allSpawned, _caveIndex);                                        // CAVE PATCH

        // Placer chaque pièce
        foreach (var p in wfc.Placements)
        {
            builder.PlaceAt(p.type, p.gridX, p.gridY);
        }

        // Marquer le plateau intérieur comme réservé
        builder.ReservePlateau(wfc.Placements);

        // Vider MainGrid sur le plateau
        builder.ClearMainGridPlateau();

        // Enregistrer le plateau sur le HighGrid commun
        builder.RegisterHighGrid();

        // Générer la cave de cette montagne (additif si une autre existe)
        CaveManager.Instance?.GenerateCave(_caveIndex);

        Debug.Log($"[MountainSpawner] WFC terminé : {wfc.Placements.Count} pièces, " +
                  $"sommet Y={wfc.SommetY} cave={_caveIndex}");
    }
}
