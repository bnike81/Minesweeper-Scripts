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
/// 6m-1 : l interieur des batiments est gere de la meme facon — on rejoue
/// IndoorManager.EnterBuilding avec la case de surface du batiment. Un seul
/// changement de zone a la fois : si on recharge depuis une sous-zone differente
/// de la cible, on en sort d abord (vers la surface), socle commun a toutes les
/// entrees ; le cas rare « d une sous-zone directement a une autre » (grotte →
/// interieur) est refuse plutot que de risquer deux transitions de scene dans la
/// meme image — il ne survient pas en jeu normal (on ne sauvegarde qu aux points
/// de repos, en surface ou en interieur).
/// </summary>
public class ZoneStateSaver : MonoBehaviour, ISaveable
{
    private static ZoneStateSaver _host;

    // 6m-2 : transition SEQUENCEE grotte -> interieur (voir RestoreState). On memorise
    // la porte du batiment cible et on n y entre qu une fois la surface prete, pour ne
    // jamais enchainer deux changements de scene dans la meme image.
    private Vector2Int _pendingIndoorEntrance;
    private bool _pendingIndoorAfterCave;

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

        // 6m-2 BUILD FIX : hote runtime persistant (voir DeathSequence). Sans cela
        // il est detruit au changement de scene dans le .exe, et la restauration de
        // zone au chargement (dont la sequence grotte -> interieur) n a plus d hote.
        DontDestroyOnLoad(go);
    }

    private void OnEnable() => SaveSystem.Register(this);
    private void OnDisable()
    {
        SaveSystem.Unregister(this);
        // Ne pas laisser trainer l abonnement de la transition sequencee.
        if (_pendingIndoorAfterCave)
        {
            _pendingIndoorAfterCave = false;
            EventBus.Unsubscribe<OnZoneTransitionComplete>(OnSurfaceReadyEnterBuilding);
        }
    }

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
        var layer = ActiveGrid.Layer;
        var d = new ZoneSave { layer = (int)layer };

        // La cle a rejouer est la case de SURFACE de la sous-zone active : portail
        // de grotte, ou porte du batiment. On interroge le bon gestionnaire.
        if (layer == GridLayer.Underground)
        {
            var cm = CaveManager.Instance;
            if (cm != null && cm.TryGetActiveEntrance(out int ci, out int sx, out int sy))
            {
                d.caveIndex = ci;
                d.entranceX = sx;
                d.entranceY = sy;
            }
        }
        else if (layer == GridLayer.Indoor)
        {
            var im = IndoorManager.Instance;
            if (im != null && im.TryGetActiveBuilding(out int bx, out int by))
            {
                d.entranceX = bx;
                d.entranceY = by;
            }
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
                    // Depuis une AUTRE sous-zone (interieur) : il faudrait sortir puis
                    // redescendre, soit deux transitions de scene dans la meme image.
                    // On refuse — ce cas ne survient pas en jeu (pas de point de repos
                    // en grotte), et le forcer risquerait une course entre transitions.
                    if (current == GridLayer.Indoor)
                    {
                        Debug.LogWarning("[Save] world.zone : restauration grotte depuis l interieur " +
                                         "non prise en charge en une etape. On reste sur place.");
                        return;
                    }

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

            // ─── Rentrer dans l interieur (6m-1) ─────────────────────────────
            case GridLayer.Indoor:
                {
                    // 6m-2 : grotte -> interieur. Ce cas survient VRAIMENT depuis la 6m-2 :
                    // on meurt en grotte, « Continuer » recharge le dernier repos — qui est
                    // en interieur (tente, sac de couchage). On ne peut pas enchainer deux
                    // changements de scene dans la meme image (course de transitions), donc
                    // on les SEQUENCE : sortir d abord en surface, puis n entrer dans le
                    // batiment qu une fois la surface prete (OnZoneTransitionComplete). Le
                    // sommeil est ensuite rejoue par RestController (rang 28) des que la
                    // tente est chargee — meme mecanique que le chargement depuis la surface.
                    if (current == GridLayer.Underground)
                    {
                        if (d.entranceX < 0 || d.entranceY < 0)
                        {
                            Debug.LogWarning("[Save] world.zone : repos en interieur sans case de " +
                                             "batiment (sauvegarde anterieure a la 6m) — on se " +
                                             "contente de remonter en surface.");
                            CaveManager.Instance?.ExitToSurface();
                            return;
                        }

                        var cmExit = CaveManager.Instance;
                        var imTarget = IndoorManager.Instance;
                        if (cmExit == null || imTarget == null)
                        {
                            Debug.LogWarning("[Save] world.zone : grotte -> interieur impossible " +
                                             "(CaveManager ou IndoorManager absent). On tente au " +
                                             "moins la remontee en surface.");
                            cmExit?.ExitToSurface();
                            return;
                        }

                        _pendingIndoorEntrance = new Vector2Int(d.entranceX, d.entranceY);
                        _pendingIndoorAfterCave = true;
                        EventBus.Subscribe<OnZoneTransitionComplete>(OnSurfaceReadyEnterBuilding);

                        Debug.Log($"[Save] world.zone : grotte -> interieur sequence — sortie grotte, " +
                                  $"puis entree batiment ({d.entranceX},{d.entranceY}) a la fin de " +
                                  $"transition surface.");
                        cmExit.ExitToSurface();
                        return;
                    }

                    var im = IndoorManager.Instance;
                    if (im == null)
                    {
                        Debug.LogWarning("[Save] world.zone : sauvegarde faite en interieur, mais " +
                                         "IndoorManager est absent de la scene. On reste en surface.");
                        return;
                    }
                    if (d.entranceX < 0 || d.entranceY < 0)
                    {
                        Debug.LogWarning("[Save] world.zone : sauvegarde faite en interieur, mais sans " +
                                         "case de batiment enregistree — sauvegarde anterieure a la " +
                                         "6m. On reste en surface.");
                        return;
                    }

                    Debug.Log($"[Save] world.zone : retour dans le batiment par la case " +
                              $"({d.entranceX},{d.entranceY}).");
                    im.EnterBuilding(d.entranceX, d.entranceY);
                    break;
                }

            // ─── Remonter en surface ─────────────────────────────────────────
            case GridLayer.Surface:
            case GridLayer.Highland:
                {
                    if (current == GridLayer.Underground)
                    {
                        Debug.Log("[Save] world.zone : remontee en surface depuis la grotte.");
                        CaveManager.Instance?.ExitToSurface();
                        break;
                    }
                    if (current == GridLayer.Indoor)
                    {
                        Debug.Log("[Save] world.zone : sortie de l interieur vers la surface.");
                        IndoorManager.Instance?.ExitBuilding();
                        break;
                    }

                    Debug.LogWarning($"[Save] world.zone : sauvegarde en surface alors que la " +
                                     $"couche active est {current}. Ce passage n est pas gere. " +
                                     $"On ne bascule pas.");
                    break;
                }

            // ─── Pas encore gere ─────────────────────────────────────────────
            default:
                Debug.LogWarning($"[Save] world.zone : couche {target} pas restauree " +
                                 $"(l arene n est pas une zone de sauvegarde). On reste sur {current}.");
                break;
        }
    }

    // =========================================================================
    // 6m-2 : 2e temps de la transition sequencee grotte -> interieur.
    //
    // Abonne juste apres avoir lance la sortie de grotte. Des que la SURFACE est
    // prete (fin de la transition de remontee), on entre enfin dans le batiment —
    // une image apres, jamais pendant la premiere transition. On ignore tout autre
    // evenement (on n agit que sur MainGrid) et on se desabonne aussitot : l entree
    // qui suit declenchera sa propre transition (Zone = Indoor), a ne pas confondre.
    // =========================================================================
    private void OnSurfaceReadyEnterBuilding(OnZoneTransitionComplete e)
    {
        if (e.Zone != SceneLoader.ZoneScene.MainGrid) return;
        if (!_pendingIndoorAfterCave)
        {
            EventBus.Unsubscribe<OnZoneTransitionComplete>(OnSurfaceReadyEnterBuilding);
            return;
        }

        _pendingIndoorAfterCave = false;
        EventBus.Unsubscribe<OnZoneTransitionComplete>(OnSurfaceReadyEnterBuilding);

        Debug.Log($"[Save] world.zone : surface prete -> entree batiment " +
                  $"({_pendingIndoorEntrance.x},{_pendingIndoorEntrance.y}).");
        IndoorManager.Instance?.EnterBuilding(_pendingIndoorEntrance.x, _pendingIndoorEntrance.y);
    }
}
