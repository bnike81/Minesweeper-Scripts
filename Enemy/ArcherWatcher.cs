using UnityEngine;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// ArcherWatcher — surveille les ennemis A DISTANCE (ranged) encore CACHÉS et déclenche leur
/// INITIATIVE d'éclaireur quand, à une révélation du héros, ils remplissent les 2 conditions
/// (voir RangedInitiative : fenêtre de tir Chebyshev + clairière).
///
/// UNIFIE aventure et arène via ActiveGrid.Current :
///   • AVENTURE (MainGrid) : l'ennemi caché n'existe pas encore → on le révèle de force
///     (ForceRevealArcher) ce qui le spawne, puis on déclenche son initiative.
///   • ARÈNE (ArenaGrid) : l'ennemi est pré-placé sous un arbre (il existe déjà, case cachée)
///     → on révèle la case (RevealCell) puis on déclenche son initiative sur l'instance.
///
/// L'initiative = le TOUR de l'ennemi joué par TurnManager (ennemi d'abord) : "!" puis UNE
/// attaque, en séquence stricte → jamais de double, même à plusieurs ennemis révélés d'un
/// coup. Un ennemi déjà révélé au départ n'est jamais candidat (le watcher ne regarde que les
/// cases CACHÉES) → il suit son comportement normal.
///
/// SETUP SCÈNE : un GameObject "ArcherWatcher" avec ce script, placé dans Core (présent dans
/// les deux modes). Le nombre de voisins requis se règle par ennemi sur EnemyData.
/// </summary>
public class ArcherWatcher : MonoBehaviour
{
    public static ArcherWatcher Instance { get; private set; }

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnEnable() { EventBus.Subscribe<OnCellsRevealed>(OnCellsRevealed); }
    private void OnDisable() { EventBus.Unsubscribe<OnCellsRevealed>(OnCellsRevealed); }

    /// <summary>Grille active (ArenaGrid en arène, MainGrid/souterrain en aventure).</summary>
    private IGridContext Grid => ActiveGrid.Current;

    private bool IsRevealed(int x, int y)
    {
        var g = Grid;
        if (g == null) return false;
        if (x < 0 || y < 0 || x >= g.Width || y >= g.Height) return false;
        var c = g.GetCell(x, y);
        return c != null && c.IsRevealed;
    }

    private void OnCellsRevealed(OnCellsRevealed evt)
    {
        var g = Grid;
        var hero = HeroController.Instance;
        if (g == null || hero == null || evt.Cells == null) return;
        if (!hero.HasAppeared) return;

        // Snapshot : révéler republie un OnCellsRevealed pendant qu'on itère.
        var cells = evt.Cells.ToArray();

        // 1) Candidats = ennemis ranged CACHÉS adjacents à une case qui vient d'être révélée.
        var candidates = new HashSet<(int, int)>();
        foreach (var c in cells)
        {
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = c.X + dx, ny = c.Y + dy;
                    if (nx < 0 || ny < 0 || nx >= g.Width || ny >= g.Height) continue;
                    if (candidates.Contains((nx, ny))) continue;

                    var cell = g.GetCell(nx, ny);
                    if (cell == null || cell.IsRevealed) continue;

                    var d = EnemyDatabase.Instance?.Get(cell.Content);
                    if (d == null || d.behavior != EnemyBehaviorType.Ranged) continue;

                    candidates.Add((nx, ny));
                }
        }

        // 2) Pour chaque candidat : 2 conditions → révéler (= il se dévoile en éclaireur) puis
        // POSER le marqueur d'initiative sur l'instance. TurnManager jouera son tour en premier
        // ("!" + une attaque), une seule fois (séquence stricte → jamais de double).
        foreach (var (ax, ay) in candidates)
        {
            var cell = g.GetCell(ax, ay);
            if (cell == null || cell.IsRevealed) continue;
            var d = EnemyDatabase.Instance?.Get(cell.Content);
            if (!RangedInitiative.CanSpot(d, ax, ay, hero.GridPosition, IsRevealed)) continue;

            RevealEnemy(ax, ay);

            // Aventure : l'ennemi vient d'être spawné (synchrone) ; arène : il pré-existe.
            // On le marque tout de suite (marquage synchrone, pas de différé → pas de risque
            // de re-poser le marqueur après que l'ennemi ait joué).
            MarkInitiative(ax, ay);
        }
    }

    /// Révèle la case de l'ennemi, en s'adaptant au mode (force-reveal surface, sinon RevealCell).
    private void RevealEnemy(int x, int y)
    {
        if (MainGrid.Instance != null)
            MainGrid.Instance.ForceRevealArcher(x, y);   // aventure : révèle + spawne
        else
            ActiveGrid.Current?.RevealCell(x, y);        // arène : révèle la case (ennemi pré-placé)
    }

    private void MarkInitiative(int x, int y)
    {
        var ei = FindEnemyAt(x, y);
        ei?.GetComponent<EnemyBehaviour>()?.MarkRevealInitiative();
    }

    private static EnemyInstance FindEnemyAt(int x, int y)
    {
        foreach (var ei in EnemyInstance.All)
        {
            if (ei == null || ei.IsDead) continue;
            if (ei.GridX == x && ei.GridY == y) return ei;
        }
        return null;
    }
}