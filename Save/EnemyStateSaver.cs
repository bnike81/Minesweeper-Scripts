using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// EnemyStateSaver — sauvegarde les POINTS DE VIE des ennemis en cours de partie.
///
/// ─── POURQUOI UN FICHIER A PART ───
///
/// Les ennemis ne sont pas sauvegardes en tant qu objets : ils sont RECREES par les
/// vues de case depuis le contenu restaure de la grille (voir GridManager). Ce qui
/// manque apres cette recreation, c est tout ce qu Initialize ne sait pas : leurs
/// points de vie, qui repartent au maximum.
///
/// Ce morceau ne sauvegarde donc QUE la difference entre « un ennemi de ce type sur
/// cette case » — que la grille sait deja dire — et son etat reel.
///
/// ─── POURQUOI SANS RIEN A POSER EN SCENE ───
///
/// Aucun composant de la scene ne porte « l etat des ennemis » : EnemyInstance.All
/// est une liste statique. L hote est donc cree a l execution par
/// RuntimeInitializeOnLoadMethod, comme StatusRegistry le fait a sa premiere
/// utilisation. La difference : un sauvegardable doit s enregistrer AVANT qu on
/// sauvegarde, et rien ne l appellerait de lui-meme — d ou le crochet au demarrage.
///
/// ─── LA CLE EST LA CASE, PAS L OBJET ───
///
/// On indexe par coordonnees de grille, parce que c est la seule chose stable entre
/// la sauvegarde et le chargement : les GameObject d ennemis sont detruits et
/// recrees, donc tout identifiant d instance serait perdu. Une case ne porte qu un
/// ennemi, l index est donc sans ambiguite.
///
/// ─── CE QUI N EST PAS ENCORE SAUVEGARDE ───
///
/// Les statuts en cours (entrave, cecite) et l etat de ronde. Les statuts sont deja
/// des donnees nommees par identifiant texte — c est tout l interet du chantier 3 —
/// donc les ajouter ici sera direct le jour ou on le decidera.
/// </summary>
public class EnemyStateSaver : MonoBehaviour, ISaveable
{
    private static EnemyStateSaver _host;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureHost()
    {
        if (_host != null) return;
        var go = new GameObject("EnemyStateSaver");
        _host = go.AddComponent<EnemyStateSaver>();

        // 6m-2 BUILD FIX : hote runtime persistant (voir DeathSequence). Sans cela
        // il est detruit au changement de scene dans le .exe, et la sauvegarde /
        // restauration des ennemis n a plus d hote a l ecoute.
        DontDestroyOnLoad(go);
    }

    private void OnEnable() => SaveSystem.Register(this);
    private void OnDisable() => SaveSystem.Unregister(this);

    // =========================================================================
    // Format
    // =========================================================================

    /// <summary>Etat des ennemis, tel qu il est ecrit dans le fichier.</summary>
    [System.Serializable]
    public class EnemiesSave
    {
        // Tableaux paralleles : un ennemi = un index dans les quatre.
        public int[] x;
        public int[] y;
        public int[] halves;        // points de vie actuels, en DEMI-coeurs
        public int[] layer;         // GridLayer (6h1) — voir ci-dessous
    }

    // ─── 6h1 : POURQUOI LA COUCHE EST INDISPENSABLE ICI ───
    //
    // L en-tete de ce fichier dit « une case ne porte qu un ennemi, l index est donc
    // sans ambiguite ». C etait faux des qu une grotte entre en jeu : elle a la MEME
    // largeur que la surface — elle se dimensionne sur elle pour aligner ses
    // portails — donc (3,7) designe deux cases differentes selon la couche.
    //
    // Et les deux existent en meme temps : en descendant, SceneLoader DESACTIVE les
    // ennemis de surface au lieu de les detruire, donc ils sont tous dans
    // EnemyInstance.All pendant la visite. Sauvegarder depuis une grotte ecrivait
    // ainsi deux ennemis sous la meme cle, et la restauration donnait les points de
    // vie de l un a l autre.
    //
    // Une sauvegarde ANCIENNE n a pas ce tableau : on retombe alors sur
    // GridLayer.Surface, ce qui est exactement ce qu elle decrivait.

    public string SaveId => "world.enemies";

    /// <summary>
    /// 15 : APRES la grille (10), qui recree les ennemis, et avant les entites du
    /// joueur (20). Si ce morceau passait avant, il ne trouverait que les ennemis de
    /// la partie en cours — ceux qu on est justement en train de remplacer.
    /// </summary>
    public int RestoreOrder => 15;

    public object CaptureState()
    {
        var all = EnemyInstance.All;
        if (all == null || all.Count == 0) return null;

        var xs = new List<int>();
        var ys = new List<int>();
        var hs = new List<int>();
        var ls = new List<int>();

        for (int i = 0; i < all.Count; i++)
        {
            var ei = all[i];
            if (ei == null || ei.IsDead) continue;     // un mort n a pas de case a tenir
            if (ei.IsDespawned) continue;              // 6h1 : ni un depeuple

            // Un ennemi a pleine vie n a rien a dire de plus que sa case, que la
            // grille sauvegarde deja. Ne pas l ecrire allege le fichier et rend
            // lisible ce qui reste : les ennemis entames.
            if (ei.CurrentHalves >= ei.MaxHalves) continue;

            xs.Add(ei.GridX);
            ys.Add(ei.GridY);
            hs.Add(ei.CurrentHalves);
            ls.Add((int)ei.Layer);
        }

        if (xs.Count == 0) return null;

        return new EnemiesSave
        {
            x = xs.ToArray(),
            y = ys.ToArray(),
            halves = hs.ToArray(),
            layer = ls.ToArray()
        };
    }

    public void RestoreState(SaveState state)
    {
        // Morceau absent : tous les ennemis etaient a pleine vie, ce qui est
        // exactement l etat dans lequel les vues viennent de les recreer. Rien a faire.
        if (state.IsEmpty) return;

        var d = state.As<EnemiesSave>();
        if (d.x == null || d.y == null || d.halves == null) return;

        int n = Mathf.Min(d.x.Length, Mathf.Min(d.y.Length, d.halves.Length));
        if (n == 0) return;

        // Index des ennemis presents, par COUCHE et par case (6h1). Construit une
        // fois : un balayage par ennemi sauvegarde serait quadratique, et une grille
        // de fin de partie peut en porter beaucoup.
        var byCell = new Dictionary<(int, int, int), EnemyInstance>();
        var all = EnemyInstance.All;
        if (all != null)
            for (int i = 0; i < all.Count; i++)
            {
                var ei = all[i];
                if (ei == null || ei.IsDead || ei.IsDespawned) continue;
                byCell[((int)ei.Layer, ei.GridX, ei.GridY)] = ei;
            }

        int restored = 0, absent = 0, duplicates = 0;

        // 6h1 : un ennemi ne doit etre servi qu une fois. Sans ce garde-fou, deux
        // entrees visant la meme cle appliquaient leurs points de vie l une apres
        // l autre au MEME ennemi, la derniere gagnant, et sans rien signaler. Le cas
        // se produit avec une sauvegarde anterieure a la 6h1 faite depuis une grotte
        // — les deux couches y portent les memes coordonnees et retombent toutes
        // deux sur Surface — ou avec un fichier retouche a la main.
        var served = new HashSet<EnemyInstance>();

        for (int i = 0; i < n; i++)
        {
            // Sauvegarde anterieure a la 6h1 : pas de tableau de couches. Elle ne
            // decrivait que la surface, donc c est la bonne valeur de repli.
            int lay = (d.layer != null && i < d.layer.Length)
                    ? d.layer[i]
                    : (int)GridLayer.Surface;

            if (!byCell.TryGetValue((lay, d.x[i], d.y[i]), out var ei)) { absent++; continue; }
            if (!served.Add(ei)) { duplicates++; continue; }

            ei.RestoreSavedHealth(d.halves[i]);
            restored++;
        }

        if (duplicates > 0)
            Debug.LogWarning($"[Save] world.enemies : {duplicates} entree(s) visaient un " +
                             $"ennemi deja servi — elles ont ete ignorees. Sauvegarde faite " +
                             $"en grotte avant la 6h1, ou fichier retouche ?");

        if (absent > 0)
            Debug.LogWarning($"[Save] world.enemies : {absent} ennemi(s) entame(s) de la " +
                             $"sauvegarde n ont pas d ennemi correspondant. Deux causes " +
                             $"possibles : la grille n a pas ete restauree avant (rang " +
                             $"{RestoreOrder}), ou leur couche n est pas chargee — une grotte " +
                             $"jamais ouverte n a pas d ennemis en scene (chantier ⑥ 6h2/6h3).");

        Debug.Log($"[Save] world.enemies restaure : {restored} ennemi(s) entame(s).");
    }
}
