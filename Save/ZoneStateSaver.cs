using UnityEngine;

/// <summary>
/// ZoneStateSaver — sauvegarde DANS QUELLE ZONE le heros se trouvait.
///
/// ─── POURQUOI CE MORCEAU EXISTE ───
///
/// Tous les autres morceaux decrivent un CONTENU : la grille, la grotte, les
/// ennemis, l inventaire. Aucun ne dit ou le joueur etait. Sans cette information,
/// charger une partie sauvegardee en grotte ramenait fatalement en surface, avec un
/// heros dont la position etait refusee parce qu elle appartenait a une autre couche
/// (chantier ⑥ 6h1).
///
/// ─── POURQUOI IL N Y A PAS DE CHAMP « ZONE » A SAUVEGARDER ───
///
/// Parce que la zone courante n est pas stockee : ActiveGrid.Layer la DEDUIT, en
/// demandant a ArenaGrid, a IndoorManager puis a CaveManager lequel est actif. Il n
/// existe donc aucune variable a ecrire et a relire — il faut ecrire la deduction,
/// et a la relecture, REJOUER la transition qui rendra cette deduction vraie.
///
/// ─── ON REJOUE LA VRAIE TRANSITION ───
///
/// La restauration appelle CaveManager.EnterCave avec la case de surface du portail,
/// exactement comme si le joueur descendait. On pourrait croire plus simple de
/// basculer les quelques drapeaux a la main ; ce serait une deuxieme implementation
/// de la descente, qui oublierait une etape le jour ou la vraie en gagnerait une.
/// Le portail est deja la bonne cle : c est lui qu on rejoue.
///
/// ─── CE QUE CE MORCEAU NE FAIT PAS ───
///
/// Il ne pose pas le heros : c est hero.position (rang 20) qui s en charge, juste
/// apres. L enchainement tient parce que CaveManager pose IsInCave de facon
/// SYNCHRONE — la transition de scene, elle, est une coroutine, mais la donnee est
/// deja a jour quand le heros se restaure. Et pour le cas ou la transition ecrase
/// quand meme la position — ce qui arrive en sortie de grotte, ou le retour en
/// surface teleporte le heros au portail — HeroController garde sa position de cote
/// et la repose une image apres la fin de transition.
///
/// L interieur des batiments n est pas encore gere : il attend la 6i.
/// </summary>
public class ZoneStateSaver : MonoBehaviour, ISaveable
{
    private static ZoneStateSaver _host;

    /// <summary>
    /// Aucun composant de scene ne porte « la zone courante » — elle est deduite.
    /// L hote est donc cree a l execution, comme EnemyStateSaver le fait pour l etat
    /// des ennemis, et pour la meme raison : un sauvegardable doit s enregistrer
    /// avant qu on sauvegarde, et rien ne l appellerait de lui-meme.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureHost()
    {
        if (_host != null) return;
        var go = new GameObject("ZoneStateSaver");
        _host = go.AddComponent<ZoneStateSaver>();
    }

    private void OnEnable() => SaveSystem.Register(this);
    private void OnDisable() => SaveSystem.Unregister(this);

    // =========================================================================
    // Format
    // =========================================================================

    /// <summary>Zone du heros, telle qu elle est ecrite dans le fichier.</summary>
    [System.Serializable]
    public class ZoneSave
    {
        /// <summary>GridLayer : la couche deduite au moment de la sauvegarde.</summary>
        public int layer = (int)GridLayer.Surface;

        /// <summary>Index de la grotte, ou -1. Informatif : la cle est l entree.</summary>
        public int caveIndex = -1;

        /// <summary>Case de SURFACE du portail emprunte, ou -1.</summary>
        public int entranceX = -1;
        public int entranceY = -1;
    }

    public string SaveId => "world.zone";

    /// <summary>
    /// 13 : apres la surface (10), la grotte (11) et son brouillard (12) — il faut
    /// que les grilles existent avant d en activer une — et avant les ennemis (15)
    /// et le heros (20), qui doivent se restaurer dans la bonne zone.
    /// </summary>
    public int RestoreOrder => 13;

    public object CaptureState()
    {
        var d = new ZoneSave { layer = (int)ActiveGrid.Layer };

        var cm = CaveManager.Instance;
        if (cm != null && cm.TryGetActiveEntrance(out int ci, out int sx, out int sy))
        {
            d.caveIndex = ci;
            d.entranceX = sx;
            d.entranceY = sy;
        }

        return d;
    }

    public void RestoreState(SaveState state)
    {
        // Sauvegarde anterieure a ce morceau : elle decrivait forcement la surface,
        // et c est la zone de depart. Rien a faire.
        if (state.IsEmpty) return;

        var d = state.As<ZoneSave>();
        var target = (GridLayer)d.layer;
        var current = ActiveGrid.Layer;

        if (target == current)
        {
            Debug.Log($"[Save] world.zone : deja sur la couche {target}, rien a basculer.");
            return;
        }

        switch (target)
        {
            // ─── Redescendre dans la grotte ──────────────────────────────────
            case GridLayer.Underground:
                {
                    var cm = CaveManager.Instance;
                    if (cm == null)
                    {
                        Debug.LogWarning("[Save] world.zone : sauvegarde faite en grotte, mais " +
                                         "CaveManager est absent de la scene. On reste en surface.");
                        return;
                    }
                    if (d.entranceX < 0 || d.entranceY < 0)
                    {
                        Debug.LogWarning("[Save] world.zone : sauvegarde faite en grotte, mais sans " +
                                         "entree de portail enregistree — sauvegarde anterieure a la " +
                                         "6h3. On reste en surface.");
                        return;
                    }

                    Debug.Log($"[Save] world.zone : retour en grotte {d.caveIndex} par " +
                              $"l entree ({d.entranceX},{d.entranceY}).");
                    cm.EnterCave(d.entranceX, d.entranceY);
                    break;
                }

            // ─── Remonter en surface ─────────────────────────────────────────
            case GridLayer.Surface:
            case GridLayer.Highland:
                {
                    if (current == GridLayer.Underground)
                    {
                        Debug.Log("[Save] world.zone : remontee en surface.");
                        CaveManager.Instance?.ExitToSurface();
                        break;
                    }

                    Debug.LogWarning($"[Save] world.zone : sauvegarde en surface alors que la " +
                                     $"couche active est {current}. Ce passage n est pas encore " +
                                     $"gere (chantier ⑥ 6i pour l interieur). On ne bascule pas.");
                    break;
                }

            // ─── Pas encore gere ─────────────────────────────────────────────
            default:
                Debug.LogWarning($"[Save] world.zone : couche {target} pas encore restauree " +
                                 $"(l interieur attend la 6i, l arene n est pas une zone de " +
                                 $"sauvegarde). On reste sur {current}.");
                break;
        }
    }
}
