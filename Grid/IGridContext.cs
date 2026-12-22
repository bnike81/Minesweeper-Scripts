using UnityEngine;

/// <summary>
/// IGridContext — Interface commune à toutes les grilles jouables.
///
/// Implémentée par : GridManager (surface, Grid 0), UndergroundGrid (grottes,
/// Grid -1), IndoorTilemapGrid (intérieurs) et ArenaGrid (arène).
///
/// HeroController, HeroPathFinder et tous les systèmes de navigation, de secteurs
/// et de combat l'utilisent pour fonctionner indépendamment de la couche active,
/// via ActiveGrid.Current. Un système qui parle à GridManager.Instance en dur ne
/// fonctionne que sur la surface — c'est l'objet du chantier ②.
///
/// DETTE IDENTIFIÉE : HighGrid (le plateau, Grid +1) n'implémente PAS cette
/// interface — c'est un MonoBehaviour autonome, et ActiveGrid ne peut donc jamais
/// la retourner (GridLayer.Highland reste marqué [futur]). Le jour où le héros
/// marchera sur le plateau, il faudra lui implémenter les 11 membres de base
/// (dimensions, GetCell, IsInBounds, IsBlocked, RevealCell, GridToWorld,
/// WorldToGrid) et l'ajouter à la priorité d'ActiveGrid.Current.
/// </summary>
public interface IGridContext
{
    // ── Dimensions ────────────────────────────────────────────────────────────
    int Width { get; }
    int Height { get; }
    float CellStep { get; }
    float CellSpacing { get; }
    float CellSize { get; }

    // ── Données ───────────────────────────────────────────────────────────────
    Cell GetCell(int x, int y);
    bool IsInBounds(int x, int y);

    /// <summary>
    /// True si la case est un obstacle infranchissable (mur, ennemi révélé...).
    /// Utilisé par HeroPathFinder pour bloquer la navigation.
    /// Chaque grille l'implémente selon sa logique propre.
    /// </summary>
    bool IsBlocked(int x, int y);

    /// <summary>
    /// True si la case est un MUR DUR : infranchissable AUSSI bien à la marche
    /// qu'au SAUT (montagne, mer, mur/contour de grotte, mur de bâtiment…).
    ///
    /// Distinction clé avec IsBlocked : IsBlocked couvre tout ce qui arrête la
    /// MARCHE — y compris le fog et les cases cachées FRANCHISSABLES ; IsHardWall
    /// ne couvre QUE ce qui arrête aussi le SAUT. Le « survolable » (fog/arbres en
    /// surface, sol caché sous le brouillard en grotte) vérifie donc
    /// IsBlocked == true MAIS IsHardWall == false.
    ///
    /// C'est la notion unifiée qui permet à HeroJump / HeroJumpNavigator de
    /// n'autoriser le survol que des cases cachées franchissables, jamais d'un
    /// mur dur — en surface (montagne/mer) comme en grotte (murs/contours) —
    /// chaque grille la définissant selon sa logique propre.
    /// </summary>
    bool IsHardWall(int x, int y);

    // ── Révélation ────────────────────────────────────────────────────────────
    RevealResult RevealCell(int x, int y);

    /// <summary>
    /// Pose ou retire un drapeau sur la case. Sans effet si elle est déjà révélée.
    /// Chaque grille déclenche ensuite le rafraîchissement de sa vue à sa façon
    /// (événement par case en surface, GridChanged en arène…).
    /// </summary>
    void ToggleFlag(int x, int y);

    // ── Réservation de zones ──────────────────────────────────────────────────
    /// <summary>
    /// Réserve un disque de cases autour d un centre : elles seront exclues du
    /// placement ALÉATOIRE des dangers. Le biome n est pas modifié — le secteur
    /// reste visuellement indistinct, donc caché.
    ///
    /// C est ce dont les secteurs ont besoin pour exister ailleurs qu en surface
    /// (ferme du berger, campement, marchand). Une grille qui ne place pas ses
    /// dangers au hasard — l arène les prend de son StageConfig — l implémente
    /// en « ne rien faire », et le documente.
    /// </summary>
    void ReserveCircle(int centerX, int centerY, float radius);

    // ── Contenu : ennemis ─────────────────────────────────────────────────────
    /// <summary>
    /// Appelé quand l ennemi de cette case est vaincu : vide la case, recalcule
    /// les adjacences et rafraîchit les vues concernées.
    ///
    /// Avant d être ici, EnemyInstance devait aiguiller sur le type concret de la
    /// grille active (un switch sur GridManager / UndergroundGrid / ArenaGrid), et
    /// toute nouvelle couche de jeu obligeait à y ajouter un cas.
    /// </summary>
    void OnEnemyDefeated(int x, int y);

    /// <summary>
    /// Déplace le contenu ennemi d une case vers une autre : échange le contenu,
    /// recalcule les adjacences, rafraîchit les vues autour des deux positions.
    /// Ne déplace PAS l EnemyInstance (l objet visuel) — c est le rôle de
    /// l appelant, EnemyRoamingSystem, après cet appel.
    /// </summary>
    void MoveEnemyOnGrid(int fromX, int fromY, int toX, int toY);

    // ── Coordonnées monde ─────────────────────────────────────────────────────
    /// <summary>Coordonnée monde du centre de la case (gx, gy).</summary>
    Vector3 GridToWorld(int gx, int gy, float z = 0f);

    /// <summary>
    /// Convertit une position monde en coordonnées de grille.
    /// Chaque implémentation utilise sa propre méthode (Tilemap.WorldToCell, division, etc.).
    /// Utilisé par HeroController.Update() pour le clic.
    /// </summary>
    Vector2Int WorldToGrid(Vector3 worldPos);
}

/// <summary>
/// GridLayer — Couche de jeu active.
/// </summary>
public enum GridLayer
{
    Surface = 0,      // Grid 0 — forêt/montagne/plage
    Indoor = 1,       // Intérieurs bâtiments
    Underground = -1, // Grid -1 — grottes, mines
    Highland = 2,     // Grid +1 — plateaux [futur]
    Arena = 3,        // v13 — mode arène (test + futur Colisée)
}

/// <summary>
/// ActiveGrid — Service locator : retourne la grille actuellement active.
/// Priorité : Indoor → Underground → Surface (Grid 0).
/// HeroController, HeroPathFinder et HeroJump l'utilisent pour naviguer
/// sans savoir sur quelle couche ils se trouvent.
/// </summary>
public static class ActiveGrid
{
    public static IGridContext Current
    {
        get
        {
            // 0. Arene (test ou futur Colisee) — priorite max
            var ag = ArenaGrid.Instance;
            if (ag != null && ag.IsBuilt) return ag;

            // 1. Intérieur bâtiment
            var im = IndoorManager.Instance;
            if (im != null && im.IsIndoor)
            {
                var ig = im.ActiveIndoor;
                if (ig != null) return ig;
            }
            // 2. Sous-sol (grotte)
            var cm = CaveManager.Instance;
            if (cm != null && cm.IsInCave)
            {
                var ug = UndergroundGrid.Instance;
                if (ug != null && ug.IsGenerated) return ug;
            }
            // 3. Surface (Grid 0)
            return GridManager.Instance;
        }
    }

    public static GridLayer Layer
    {
        get
        {
            if (ArenaGrid.Instance != null && ArenaGrid.Instance.IsBuilt) return GridLayer.Arena;
            if (IndoorManager.Instance?.IsIndoor == true) return GridLayer.Indoor;
            if (CaveManager.Instance?.IsInCave == true) return GridLayer.Underground;
            return GridLayer.Surface;
        }
    }
}
