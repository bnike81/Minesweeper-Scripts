using UnityEngine;
using System.Collections;
using System.Collections.Generic;

// R7 (A) : peuplement de la grille extrait de GridManager en classe PARTIELLE.
// Meme classe, acces direct a _grid/_rng/dimensions — zero changement de comportement.
public partial class GridManager
{
    public void PlaceDangers(int safeX, int safeY)
    {
        // Cases exclues : la case cliquée et ses 8 voisines
        _excludedBuffer.Clear();
        _excludedBuffer.Add((safeX, safeY));
        var excludedPositions = _excludedBuffer;
        foreach (var (dx, dy) in GetAllDirections())
        {
            int nx = safeX + dx, ny = safeY + dy;
            if (MinesweeperLogic.IsInBounds(nx, ny, _currentWidth, _currentHeight))
                excludedPositions.Add((nx, ny));
        }

        // Ajouter les cases reservees (ferme, PNJ) aux exclusions des dangers
        foreach (var pos in _reservedCells)
            excludedPositions.Add(pos);

        float dangerRatio = _baseDangerRatio + (_currentLevel - 1) * _dangerRatioIncreasePerLevel;
        int totalCells = _currentWidth * _currentHeight;
        int dangerCount = Mathf.RoundToInt(totalCells * dangerRatio);

        // Placer les trésors d'abord
        int treasureCount = Mathf.RoundToInt(totalCells * _treasureRatio);
        int trapCount = Mathf.RoundToInt(totalCells * _trapRatio);

        // Construire la liste disponible UNE FOIS pour tous les placements
        var available = GetAvailableCells(excludedPositions);
        Shuffle(available);
        PlaceContentFromList(treasureCount, available, PlaceTreasure);
        PlaceContentFromList(trapCount, available, cell => cell.Content = CellContent.Trap);
        PlaceEnemiesRandom(dangerCount, excludedPositions);

        // Calcul des adjacences — obligatoire mais on évite CountTotal séparé
        MinesweeperLogic.ComputeAllAdjacencies(_grid, _currentWidth, _currentHeight);

        // Compter les dangers en même temps que l'adjacence — pas de double boucle
        _totalDangers = 0;
        for (int cx = 0; cx < _currentWidth; cx++)
            for (int cy = 0; cy < _currentHeight; cy++)
                if (_grid[cx, cy] != null && _grid[cx, cy].CountsAsAdjacentDanger)
                    _totalDangers++;
        _revealedSafeCount = 0;

        //Debug.Log($"<color=#00FF88>[GridManager]</color> Dangers placés: {_totalDangers} ({dangerRatio:P0})");
    }

    private void PlaceEnemiesRandom(int count, HashSet<(int, int)> excluded)
    {
        var availableCells = GetAvailableCells(excluded);
        Shuffle(availableCells);

        // SpawnTable forêt (par défaut)
        var spawnConfig = _spawnTable?.GetConfig(_currentLevel);

        // SpawnTable plage (depuis BiomeDatabase)
        LevelSpawnConfig beachConfig = null;
        if (_biomeDatabase != null)
        {
            var beachTable = _biomeDatabase.GetEnemyTable(BiomeType.Beach);
            if (beachTable != null)
                beachConfig = beachTable.GetConfig(_currentLevel);
        }

        // Fallback legacy si pas de SpawnTable assignée
        var legacyTypes = new[]
        {
            CellContent.Enemy_Wolf,
            CellContent.Enemy_Wolf,
            CellContent.Enemy_Wolf,
            CellContent.Enemy_Bear,
        };

        int placed = 0;
        foreach (var cell in availableCells)
        {
            if (placed >= count) break;
            if (cell.Content != CellContent.Empty) continue;

            // Choisir la SpawnTable selon le biome de la case
            var config = (cell.Biome == BiomeType.Beach && beachConfig != null)
                ? beachConfig : spawnConfig;

            CellContent type;
            // Chantier ④ 4e : on tire l ENTREE, pour recuperer aussi l identifiant
            // texte. Sans lui, un ennemi en CellContent.Enemy serait indistinguable
            // de tous les autres.
            string rolledId = null;

            if (config != null)
            {
                int attempts = 0;
                SpawnEntry entry;
                do
                {
                    entry = config.RollEntry();
                    type = entry != null ? entry.content : CellContent.Enemy_Wolf;
                    attempts++;
                } while (type == CellContent.Trap && attempts < 10);

                if (type == CellContent.Trap)
                {
                    type = CellContent.Enemy_Wolf;
                    entry = null;               // le repli n est pas l entree tiree
                }

                rolledId = entry != null ? entry.enemyId : null;
            }
            else
            {
                type = legacyTypes[_rng.Next(legacyTypes.Length)];
            }

            // Content AVANT EnemyId : affecter Content efface EnemyId (cf. Cell.Content).
            cell.Content = type;
            cell.EnemyId = rolledId;
            placed++;
        }

        if (spawnConfig == null)
            Debug.LogWarning("[GridManager] Aucune EnemySpawnTable assignée — fallback");
    }

    private void PlaceContentRandom(int count, HashSet<(int, int)> excluded, System.Action<Cell> placer)
    {
        var available = GetAvailableCells(excluded);
        Shuffle(available);
        PlaceContentFromList(count, available, placer);
    }

    private void PlaceContentFromList(int count, System.Collections.Generic.List<Cell> available,
        System.Action<Cell> placer)
    {
        int placed = 0;
        foreach (var cell in available)
        {
            if (placed >= count) break;
            if (cell.Content != CellContent.Empty) continue;
            placer(cell);
            placed++;
        }
    }

    private static readonly CellContent[] _treasureTypes =
    {
        CellContent.Treasure_Campfire,
        CellContent.Treasure_Campfire,
        CellContent.Treasure_Flower,
        CellContent.Treasure_Chest,
        CellContent.Treasure_Scroll
    };

    private void PlaceTreasure(Cell cell)
    {
        cell.Content = _treasureTypes[_rng.Next(_treasureTypes.Length)];
    }

    private void PlaceEnemiesInRange(int yStart, int yEnd, HashSet<(int, int)> excluded)
    {
        // Ajouter les cases reservees (ferme, PNJ) aux exclusions des dangers
        foreach (var pos in _reservedCells)
            excluded.Add(pos);

        float dangerRatio = _baseDangerRatio + (_currentLevel - 1) * _dangerRatioIncreasePerLevel;
        int cellCount = _currentWidth * (yEnd - yStart);
        int dangerCount = Mathf.RoundToInt(cellCount * dangerRatio);

        _availableCellsBuffer.Clear();
        var available = _availableCellsBuffer;
        for (int x = 0; x < _currentWidth; x++)
            for (int y = yStart; y < yEnd; y++)
                if (!excluded.Contains((x, y))) available.Add(_grid[x, y]);

        var spawnConfig = _spawnTable?.GetConfig(_currentLevel);
        var legacyTypes = new[] { CellContent.Enemy_Wolf };

        Shuffle(available);
        int placed = 0;
        foreach (var cell in available)
        {
            if (placed >= dangerCount) break;
            if (cell.Content != CellContent.Empty) continue;

            CellContent type;
            string rolledId = null;         // chantier ④ 4e, cf. l autre site de tirage

            if (spawnConfig != null)
            {
                int attempts = 0;
                SpawnEntry entry;
                do
                {
                    entry = spawnConfig.RollEntry();
                    type = entry != null ? entry.content : CellContent.Enemy_Wolf;
                    attempts++;
                }
                while (type == CellContent.Trap && attempts < 10);

                if (type == CellContent.Trap) { type = CellContent.Enemy_Wolf; entry = null; }
                rolledId = entry != null ? entry.enemyId : null;
            }
            else
                type = legacyTypes[_rng.Next(legacyTypes.Length)];

            cell.Content = type;            // AVANT EnemyId (cf. Cell.Content)
            cell.EnemyId = rolledId;
            placed++;
        }
    }

    private List<Cell> GetAvailableCells(HashSet<(int, int)> excluded)
    {
        _availableCellsBuffer.Clear();
        var list = _availableCellsBuffer;
        for (int x = 0; x < _currentWidth; x++)
            for (int y = 0; y < _currentHeight; y++)
            {
                if (excluded.Contains((x, y))) continue;
                var cell = _grid[x, y];
                if (cell.IsMountainReserved || cell.IsCoastWater) continue;
                list.Add(cell);
            }
        return list;
    }

    private void Shuffle<T>(List<T> list)
    {
        int n = list.Count;
        while (n > 1)
        {
            n--;
            int k = _rng.Next(n + 1);
            (list[k], list[n]) = (list[n], list[k]);
        }
    }
}
