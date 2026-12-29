using UnityEngine;
using System.Collections;

/// <summary>
/// ProjectileLauncher - Genere et anime un projectile de from vers to.
/// Utilise ProjectileDatabase pour les parametres visuels.
/// Appele par BanditArcher, Hero (futur), pieges, sorts, etc.
///
/// USAGE :
///   ProjectileLauncher.Fire(ProjectileType.Arrow, from, to, damage, onHit);
/// </summary>
public class ProjectileLauncher : MonoBehaviour
{
    public static ProjectileLauncher Instance { get; private set; }

    [Header("=== Inspector override (optionnel) ===")]
    [Tooltip("Laisser vide pour utiliser ProjectileDatabase")]
    [SerializeField] private ProjectileDatabase _database;

    [Header("=== Debug ===")]
    [SerializeField] private bool _debugTrajectory = false;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    // =========================================================================
    // API publique
    // =========================================================================

    /// <summary>Lance un projectile depuis worldFrom vers worldTo.</summary>
    public static void Fire(ProjectileType type,
        Vector3 worldFrom, Vector3 worldTo,
        int damage, System.Action onHit = null)
    {
        // Auto-creer si absent de la scene
        if (Instance == null)
        {
            var go = new GameObject("ProjectileLauncher");
            go.AddComponent<ProjectileLauncher>();
            Debug.Log("[Projectile] ProjectileLauncher cree automatiquement.");
        }
        Instance.StartCoroutine(
            Instance.FlyRoutine(type, worldFrom, worldTo, damage, onHit));
    }

    // =========================================================================
    // Coroutine de vol
    // =========================================================================

    private IEnumerator FlyRoutine(ProjectileType type,
        Vector3 from, Vector3 to,
        int damage, System.Action onHit)
    {
        var db = _database ?? ProjectileDatabase.Instance;
        var data = db?.Get(type);

        if (data == null)
        {
            Debug.LogError("[Projectile] Aucune donnee pour " + type
                + " - verifier ProjectileDatabase asset assigné sur ProjectileLauncher");
            onHit?.Invoke();
            yield break;
        }

        // ── Réaction (parade/esquive à distance) : on OUVRE la tentative dès le lancement du
        // projectile ENNEMI (flèche OU javelot). Sans cet armement, hors cheat, la tentative
        // ne s'arme jamais → impossible de parer une flèche (épée) ou d'esquiver (arc) un tir.
        // Les projectiles du héros (HeroArrow/HeroJavelin) ne sont pas concernés. ──
        if (type == ProjectileType.Arrow || type == ProjectileType.Javelin)
            TurnManager.Instance?.ArmReaction();
        if (data.sprite == null)
        {
            Debug.LogError("[Projectile] Sprite null pour " + type
                + " - assigner le sprite dans ProjectileDatabase");
            onHit?.Invoke();
            yield break;
        }

        Debug.Log("[Projectile] Lancement " + type
            + " from=" + from + " to=" + to
            + " sprite=" + (data.sprite != null ? data.sprite.name : "NULL"));

        // Creer le GO projectile
        var go = new GameObject("Projectile_" + type);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = data.sprite;
        // Meme sorting layer que les ennemis pour etre visible
        sr.sortingLayerName = "CellContent"; // Meme layer que les ennemis
        sr.sortingOrder = 15;            // Au dessus des ennemis (order 9)
        var startPos = from;
        startPos.z = -0.5f;         // Devant la grille
        go.transform.position = startPos;
        Debug.Log("[Projectile] GO cree: " + go.name
            + " layer=CellContent order=15");

        float cellStep = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
        float dist = Vector3.Distance(from, to);
        float distCells = dist / cellStep;

        // Hauteur de l arc en fonction de la distance
        float arcHeight = Mathf.Lerp(
            data.arcHeightMin,
            data.arcHeightBase,
            Mathf.Clamp01(distCells / data.arcMaxDistance)) * cellStep;

        float duration = dist / (data.speed * cellStep);
        float elapsed = 0f;
        bool hitDone = false;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);

            // Position interpolee avec arc parabolique
            Vector3 linear = Vector3.Lerp(from, to, t);
            float arc = Mathf.Sin(t * Mathf.PI) * arcHeight;
            Vector3 pos = linear + Vector3.up * arc;
            pos.z = -0.5f; // Maintenir Z devant la grille
            go.transform.position = pos;

            // Rotation PROPRE (spin) : le projectile tourne sur lui-meme (boule lancee).
            if (data.spin)
            {
                go.transform.Rotate(0f, 0f, data.spinSpeed * Time.deltaTime);
            }
            // Sinon : rotation du sprite selon la tangente de la trajectoire
            else if (data.rotateWithTrajectory && elapsed > 0.01f)
            {
                float nextT = Mathf.Clamp01((elapsed + 0.02f) / duration);
                Vector3 nextLinear = Vector3.Lerp(from, to, nextT);
                float nextArc = Mathf.Sin(nextT * Mathf.PI) * arcHeight;
                Vector3 nextPos = nextLinear + Vector3.up * nextArc;

                Vector3 dir = (nextPos - pos).normalized;
                float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
                // Miroir si va vers la gauche
                if (to.x < from.x)
                {
                    go.transform.rotation = Quaternion.Euler(180f, 0f,
                        -(angle + data.rotationOffset));
                }
                else
                {
                    go.transform.rotation = Quaternion.Euler(0f, 0f,
                        angle + data.rotationOffset);
                }
            }

            yield return null;
        }

        // Arriv e a destination
        go.transform.position = to;

        // ── Parade des FLECHES (2b ranged) ──
        // Seules les fleches ENNEMIES (Arrow) sont parables, avec une epee une main, au bon
        // timing (meme fenetre que la parade melee). Les JAVELOTS (Javelin) sont trop lourds
        // → jamais parables. Les projectiles du heros ne sont pas concernes.
        if (!hitDone && TryParry(type, from, to))
        {
            hitDone = true;
            onHit?.Invoke();                                   // resolu → le tour peut finir
            yield return StartCoroutine(DeflectArrow(go, to - from)); // devie + tombe
            yield break;                                       // pas de degats, pas d impact normal
        }

        // ── Esquive (2b-beta) : ARC en main → le heros se decale et EVITE le projectile ──
        // Vaut pour les fleches ET les javelots ennemis (on peut tout esquiver). Degats annules ;
        // le projectile continue sa route et impacte le sol la ou le heros etait (pas de deviation).
        if (!hitDone && TryEsquive(type, from, to))
        {
            hitDone = true;
            onHit?.Invoke();                                   // resolu → le tour peut finir
        }

        // Infliger degats
        if (!hitDone)
        {
            hitDone = true;
            ApplyDamage(damage);
            onHit?.Invoke();
        }

        // Effet d impact
        if (data.impactPrefab != null)
            Instantiate(data.impactPrefab, to, Quaternion.identity);

        Destroy(go);
    }

    /// <summary>
    /// 2b (ranged) : la fleche ennemie est-elle paree MAINTENANT ?
    /// Arrow + epee une main + clic droit dans la fenetre de parade. Javelin JAMAIS,
    /// projectiles du heros non concernes. Consomme la tentative seulement si tout est reuni.
    /// </summary>
    private bool TryParry(ProjectileType type, Vector3 from, Vector3 to)
    {
        if (type != ProjectileType.Arrow) return false;        // javelot / hero : non parable
        var hc = HeroCombat.Instance;
        if (hc == null || hc.CurrentWeapon != HeroWeapon.Sword) return false;
        var tm = TurnManager.Instance;
        if (tm == null || !tm.ConsumeReaction(tm.ParadeWindowSeconds)) return false;

        // Reussite : anim de parade cote heros (la fleche vient de 'from').
        hc.PlayParry(from.x > to.x);

        EventBus.Publish(new OnNotification
        {
            Message = "Héros pare la flèche !",
            Type = NotificationType.Damage
        });
        return true;
    }

    /// <summary>
    /// 2b-beta (ranged) : le projectile ennemi est-il esquive MAINTENANT ?
    /// ARC en main + clic droit dans la fenetre d'esquive + une case valide dispo. Vaut pour les
    /// fleches ET les javelots ennemis (pas les projectiles du heros). Consomme la tentative des
    /// que l'arc clique dans la fenetre ; si aucune case n'est dispo, l'esquive echoue et le coup
    /// porte (pas de repli parade). 'from' = position du tireur.
    /// </summary>
    private bool TryEsquive(ProjectileType type, Vector3 from, Vector3 to)
    {
        if (type == ProjectileType.HeroArrow || type == ProjectileType.HeroJavelin) return false;
        var hc = HeroCombat.Instance;
        if (hc == null || hc.CurrentWeapon != HeroWeapon.Bow) return false;
        var tm = TurnManager.Instance;
        if (tm == null || !tm.ConsumeReaction(tm.EsquiveWindowSeconds)) return false;

        if (!hc.PlayDodge(from))   // aucune case valide → esquive impossible → le coup porte
            return false;

        EventBus.Publish(new OnNotification
        {
            Message = "Héros esquive le tir !",
            Type = NotificationType.Damage
        });
        return true;
    }

    /// <summary>
    /// Deviation visuelle d une fleche paree : elle perd sa direction au choc de la lame,
    /// repart vers l arriere (d ou elle venait) en tombant, avec une rotation en SENS INVERSE
    /// de celle qu elle tenait en vol, puis disparait au sol.
    /// </summary>
    private IEnumerator DeflectArrow(GameObject go, Vector3 flightDir)
    {
        if (go == null) yield break;

        Vector3 back = -flightDir.normalized;               // vers l arriere (d ou elle venait)
        Vector3 vel = (back * 2.2f) + Vector3.up * 1.2f;    // petit rebond arriere + leger saut
        const float gravity = 9f;
        // Rotation en sens INVERSE du sens de vol.
        float spin = (flightDir.x >= 0f ? -1f : 1f) * 540f;

        float t = 0f;
        float startY = go.transform.position.y;
        while (t < 0.6f && go != null)
        {
            float dt = Time.deltaTime;
            t += dt;
            vel += Vector3.down * gravity * dt;
            var p = go.transform.position + vel * dt;
            p.z = -0.5f;
            go.transform.position = p;
            go.transform.Rotate(0f, 0f, spin * dt);

            if (p.y < startY - 1.2f) break;                 // arret approximatif au sol
            yield return null;
        }
        if (go != null) Destroy(go);
    }

    private void ApplyDamage(int damage)
    {
        if (damage <= 0) return;

        int defense = Equipment.Instance?.Defense ?? 0;
        int finalDmg = Mathf.Max(0, damage - defense);

        if (finalDmg > 0)
            EventBus.Publish(new OnPlayerDamaged
            {
                Damage = finalDmg,
                CurrentHP = 0,
                MaxHP = 0
            });

        EventBus.Publish(new OnNotification
        {
            Message = "Touche par une fleche ! -" + finalDmg + " PV",
            Type = NotificationType.Damage
        });
    }
}
