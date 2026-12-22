using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// EnemyClickAndHover (R4b) — entrées souris d'un ennemi : clic joueur (routé vers
/// l'attaque du héros) et survol (teinte/label/perception via EnemyHoverUI, barre de vie).
/// Extrait de EnemyInstance (refactor pré-alpha). Composant dédié sur le MÊME GameObject,
/// auto-ajouté en Awake du cœur ; il implémente IPointer*Handler À LA PLACE du cœur (sinon
/// Unity appellerait les deux). Lit l'état via le cœur (IsDead, IsAttacking, GridX/Y,
/// HoverUI, HealthBar, CurrentHalves/MaxHalves). Comportement strictement identique.
/// </summary>
public class EnemyClickAndHover : MonoBehaviour,
    IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
{
    private EnemyInstance _enemy;

    /// <summary>Lie ce composant à son cœur. Appelé par EnemyInstance.Awake.</summary>
    public void Init(EnemyInstance enemy)
    {
        _enemy = enemy;
    }

    // =========================================================================
    // Clic joueur → attaque
    // =========================================================================

    public void OnPointerClick(PointerEventData eventData)
    {
        if (_enemy == null) return;
        if (_enemy.IsDead) return;

        // 6k1c : _isDead ci-dessus, c est la mort de l ENNEMI. Celle du HEROS
        // n etait testee nulle part ici — d ou, sur un cadavre : « Trop loin ! »
        // a plus de deux cases, et un IsUILocked pose pour rien a une case.
        if (HeroState.HeroIsDead) return;   // 6k1c : un mort ne reagit a rien

        if (eventData.button != PointerEventData.InputButton.Left) return;
        if (_enemy.IsAttacking) return;

        // ── FIX v6 : empecher le clic pendant le tour ennemi ──
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive && !tm.IsHeroTurn)
        {
            Debug.Log("<color=#00AAFF>[EnemyInstance]</color> Clic BLOQUE — pas le tour du heros");
            return;
        }

        var heroState = HeroState.Instance;
        var hero = HeroController.Instance;
        if (hero == null) return;

        // Calcul distance Chebyshev via la grille active (offset-aware)
        var grid = ActiveGrid.Current;
        Vector2Int heroGrid;
        if (grid != null)
            heroGrid = grid.WorldToGrid(hero.transform.position);
        else
        {
            float cs = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
            heroGrid = new Vector2Int(
                Mathf.RoundToInt(hero.transform.position.x / cs),
                Mathf.RoundToInt(hero.transform.position.y / cs));
        }
        int dist = Mathf.Max(
            Mathf.Abs(heroGrid.x - _enemy.GridX),
            Mathf.Abs(heroGrid.y - _enemy.GridY));

        Debug.Log($"<color=#FF8800>[EI.OnPointerClick]</color> " +
                  $"hero=({heroGrid.x},{heroGrid.y}) enemy=({_enemy.GridX},{_enemy.GridY}) " +
                  $"dist={dist} state={tm?.State}");

        // ─── dist 1 : attaque directe ───
        if (dist == 1)
        {
            Debug.Log("<color=#FF8800>[EI.OnPointerClick]</color> → RequestAttack direct (dist=1)");
            var combat = HeroCombat.Instance;
            if (combat != null && !combat.IsAnimating)
            {
                if (heroState != null) heroState.IsUILocked = true;
                combat.RequestAttack(_enemy);
            }
            return;
        }

        // ─── dist 2 : deplacement + attaque ───
        if (dist == 2)
        {
            Debug.Log("<color=#FF8800>[EI.OnPointerClick]</color> → MoveToAndAttack (dist=2)");
            // Le pathfinder va chercher la case adjacente a l ennemi la plus proche,
            // deplacer le hero, puis attaquer.
            hero.MoveToAndAttack(_enemy);
            return;
        }

        // ─── dist > 2 : trop loin ───
        Debug.Log("<color=#FF8800>[EI.OnPointerClick]</color> → Trop loin (dist>2)");
        EventBus.Publish(new OnNotification
        {
            Message = "Trop loin !",
            Type = NotificationType.Warning
        });
    }

    // =========================================================================
    // Hover
    // =========================================================================

    public void OnPointerEnter(PointerEventData e)
    {
        if (_enemy == null || _enemy.IsDead) return;
        _enemy.HoverUI.OnHoverEnter();
        // La barre de vie en cœurs n est visible qu au survol (et au flash de dégât).
        _enemy.HealthBar.SetHovered(true, _enemy.CurrentHalves, _enemy.MaxHalves);
    }

    public void OnPointerExit(PointerEventData e) => ResetHoverVisuals();

    /// <summary>
    /// Remet cet ennemi dans son apparence « pas survole » : teinte d origine, pas
    /// d etiquette, pas de rayon de perception, pas de barre de vie.
    ///
    /// ─── POURQUOI CE N EST PLUS SEULEMENT DANS OnPointerExit (6h3, correctif) ───
    ///
    /// Le rayon de perception restait affiche apres un chargement. Les overlays sont crees
    /// SANS PARENT, a la racine de la scene — ils ne disparaissent donc pas quand l ennemi se
    /// desactive — et seul OnPointerExit les retire. Or Unity n envoie pas OnPointerExit quand
    /// le monde change SOUS le curseur. Le chargement remet donc l apparence a plat lui-meme.
    /// </summary>
    public void ResetHoverVisuals()
    {
        if (_enemy == null) return;
        _enemy.HoverUI.ResetVisuals();
        _enemy.HealthBar.SetHovered(false, _enemy.CurrentHalves, _enemy.MaxHalves);
    }

    /// <summary>
    /// Remet TOUS les ennemis dans leur apparence « pas survole ». Appele au chargement d une
    /// sauvegarde et a chaque fin de transition de zone, les deux moments ou le monde change
    /// sous un curseur qui n a pas bouge. (Façade conservée : EnemyInstance.ResetAllHoverVisuals.)
    /// </summary>
    public static int ResetAllHoverVisuals()
    {
        int n = 0;
        var all = EnemyInstance.All;
        for (int i = 0; i < all.Count; i++)
        {
            var e = all[i];
            if (e == null) continue;
            e.ClickHover?.ResetHoverVisuals();
            n++;
        }

        // 6h3 correctif 2 : et le filet. La boucle ci-dessus ne voit que les ennemis encore
        // vivants ; au chargement, celui qu on survolait a souvent deja ete detruit par la
        // reconciliation de la grille, et ses overlays n appartiennent plus a personne.
        EnemyHoverUI.DestroyAllPerceptionOverlays();

        return n;
    }
}
