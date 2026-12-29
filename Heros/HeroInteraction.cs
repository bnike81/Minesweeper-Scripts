using UnityEngine;
using System.Collections;

/// HeroInteraction - Gere la collecte d items et les interactions NPC.
/// Separe de HeroController pour la clarte.
/// La collecte ne se declenche QUE si CollectOnArrival = true.
public class HeroInteraction : MonoBehaviour
{
    public static HeroInteraction Instance { get; private set; }

    private float _cellStep = GridGeometry.CellStep;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    private void Start()
    {
        _cellStep = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnGridGenerated>(OnGrid);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnGridGenerated>(OnGrid);
    }

    private void OnGrid(OnGridGenerated e)
    {
        _cellStep = ActiveGrid.Current?.CellStep ?? _cellStep;
    }

    /// <summary>Convertit une pos grille en pos monde via la grille active (surface/cave).</summary>
    private Vector3 GridToWorld(Vector2Int p)
    {
        var grid = ActiveGrid.Current;
        if (grid != null) return grid.GridToWorld(p.x, p.y);
        return new Vector3(p.x * _cellStep, p.y * _cellStep, 0f);
    }

    // -------------------------------------------------------------------------
    // Verifie et declenche un piege sur la case du heros
    // -------------------------------------------------------------------------

    public IHeroTrap CheckTrap(Vector2Int heroPos)
    {
        // 1) Piege deposable (wolf trap pose par le heros) sur la case -> via le registre.
        //    S'il est encore arme (pas declenche sur un ennemi), il se retourne contre le heros.
        var deployTrap = BattlefieldEffectRegistry.GetAt(heroPos) as IHeroTrap;
        if (deployTrap != null && deployTrap.IsArmedForHero && deployTrap.OnHeroStepOn())
            return deployTrap;

        // 2) TrapInstance (piege ennemi) -> via detection physique.
        var wp = (Vector2)GridToWorld(heroPos);
        var hits = Physics2D.OverlapCircleAll(wp, _cellStep * 0.3f);
        foreach (var h in hits)
        {
            var trap = h.GetComponent<TrapInstance>();
            if (trap == null || !trap.IsArmed) continue;
            if (trap.OnHeroStepOn()) return trap; // Retourne le piege actif
        }
        return null; // Pas de piege ou desamorce
    }

    // -------------------------------------------------------------------------
    // Verifie si la case ciblee contient un item ramassable
    // -------------------------------------------------------------------------

    public bool HasGroundItemAt(Vector2Int pos)
    {
        var wp = (Vector2)GridToWorld(pos);
        var hits = Physics2D.OverlapCircleAll(wp, _cellStep * 0.3f);
        foreach (var h in hits)
        {
            var g = h.GetComponent<GroundItem>();
            if (g != null && g.ItemData != null) return true;
        }
        return false;
    }

    // -------------------------------------------------------------------------
    // Tente de collecter un item a la position du heros
    // Seulement si CollectOnArrival = true
    // -------------------------------------------------------------------------

    public void TryCollect(Vector2Int heroPos)
    {
        var state = HeroState.Instance;
        if (state == null || !state.CollectOnArrival) return;

        // Combat actif : on NE ramasse pas maintenant (pas de ramassage auto en plein combat),
        // et on GARDE l'intention (CollectOnArrival reste true) pour ramasser des la FIN du combat.
        // En FUITE, c'est HeroMover.ExecuteMixedPath qui rejoue TryCollect une fois le combat
        // termine. Garde remonte EN TETE : avant, on consommait CollectOnArrival ici puis on
        // abandonnait plus bas → l'intention etait perdue et l'item jamais ramasse en fuite.
        var tmGuard = TurnManager.Instance;
        if (tmGuard != null && tmGuard.IsActive)
        {
            Debug.Log("<color=#FFD700>[HeroInteraction]</color> Collecte differee (combat actif) — intention conservee");
            return;
        }

        state.CollectOnArrival = false;

        var wp = (Vector2)GridToWorld(heroPos);
        var hits = Physics2D.OverlapCircleAll(wp, _cellStep * 0.3f);

        foreach (var h in hits)
        {
            if (h.gameObject == HeroController.Instance?.gameObject) continue;

            var ground = h.GetComponent<GroundItem>();
            if (ground == null || ground.ItemData == null) continue;

            // Verifier meme case exacte via la grille active
            var grid = ActiveGrid.Current;
            Vector2Int itemGrid = grid != null
                ? grid.WorldToGrid(h.transform.position)
                : new Vector2Int(Mathf.RoundToInt(h.transform.position.x / _cellStep),
                                 Mathf.RoundToInt(h.transform.position.y / _cellStep));
            if (itemGrid.x != heroPos.x || itemGrid.y != heroPos.y) continue;

            // (Le garde « combat actif » est desormais EN TETE de TryCollect : si on arrive ici,
            // le combat n'est pas actif et on peut ramasser.)

            var item = ground.ItemData;

            // Javelot planté (munition) : va au COMPTEUR, PAS à l'inventaire. Bloqué si le
            // stock est plein. Anim de collecte SIMPLE (comme les autres objets, sans "1ère
            // découverte") ; le +1 au compteur se fait À LA FIN de l'anim.
            // Chantier ⑤ reduit : on demande a l OBJET s il est une munition, au lieu de
            // reconnaitre un identifiant precis. Une fleche ou une pierre de fronde
            // passeront ici sans toucher au code du heros.
            if (item != null && item.IsAmmo)
            {
                var hc = HeroCombat.Instance;
                if (hc == null || !hc.CanRecoverJavelin())
                    return; // stock plein → le javelot reste planté

                ground.HideImmediate();
                var jpUI = ItemPickupUI.Instance;
                if (jpUI != null)
                {
                    state.IsUILocked = true;
                    jpUI.ShowPickup(item, false, () => // false = pas de "1ère découverte"
                    {
                        hc.TryRecoverJavelin();
                        ground.Collect();
                        state.IsUILocked = false;
                    });
                    StartCoroutine(SafetyUnlock(state, 5f));
                }
                else
                {
                    hc.TryRecoverJavelin();
                    ground.Collect();
                }
                return;
            }

            bool firstTime = Inventory.Instance != null
                          && !Inventory.Instance.HasDiscovered(item.itemID);

            ground.HideImmediate();

            // ─── v13 FIX : securite anti-blocage ───
            var pickupUI = ItemPickupUI.Instance;
            if (pickupUI != null)
            {
                state.IsUILocked = true;

                pickupUI.ShowPickup(item, firstTime, () =>
                {
                    Inventory.Instance?.AddItem(item, ground.Quantity);
                    Inventory.Instance?.MarkDiscovered(item.itemID);
                    ground.Collect();
                    state.IsUILocked = false;
                });

                // Filet de securite : debloquer apres 5 secondes si le callback
                // n a jamais ete appele (ne devrait pas arriver, mais au cas ou)
                StartCoroutine(SafetyUnlock(state, 5f));
            }
            else
            {
                // Pas de UI → collecte directe sans bloquer
                Debug.LogWarning("[HeroInteraction] ItemPickupUI null — collecte directe");
                Inventory.Instance?.AddItem(item, ground.Quantity);
                Inventory.Instance?.MarkDiscovered(item.itemID);
                ground.Collect();
            }
            // ─── fin v13 FIX ───

            return;
        }
    }

    /// Filet de securite : si IsUILocked est encore true apres le delai,
    /// on le force a false pour eviter un blocage permanent.
    private System.Collections.IEnumerator SafetyUnlock(HeroState state, float timeout)
    {
        yield return new WaitForSeconds(timeout);
        if (state != null && state.IsUILocked)
        {
            Debug.LogWarning("[HeroInteraction] SAFETY: IsUILocked force a false apres timeout");
            state.IsUILocked = false;
        }
    }
}
