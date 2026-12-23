using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// SaveSystem — ecrit et relit la partie. Le seul fichier du projet qui touche au
/// disque et a Newtonsoft (avec SaveState).
///
/// ═══ PREREQUIS : LE PAQUET NEWTONSOFT ═══
///
/// Si Unity se plaint que « Newtonsoft.Json » est introuvable :
/// Window > Package Manager > bouton + > Add package by name >
/// com.unity.nuget.newtonsoft-json
///
/// C est le choix retenu plutot que JsonUtility, qui ne sait serialiser ni un
/// dictionnaire, ni une valeur nulle, et ignore les proprietes — or une sauvegarde
/// est par nature un dictionnaire de morceaux heterogenes.
///
/// ═══ CE QU ON SAUVEGARDE : L ETAT, PAS LA GRAINE ═══
///
/// Decision de reference. Le projet compte 73 tirages aleatoires repartis sur
/// 9 strategies de graine differentes, dont deux sur System.Environment.TickCount,
/// non reproductibles par construction. Regenerer le monde depuis une graine
/// exigerait donc de les unifier tous, et toute modification future d un generateur
/// invaliderait les anciennes sauvegardes.
///
/// On ecrit donc l etat REEL : le contenu des cases, ce qui est revele, ou sont les
/// entites. Les 73 tirages restent intacts. Le fichier est plus gros — quelques
/// dizaines de ko — ce qui n a aucune importance.
///
/// Le determinisme redeviendra utile pour des runs reproductibles (graine partagee,
/// defi quotidien). C est un autre objectif, et il n est pas prerequis a celui-ci.
///
/// ═══ ECRITURE ATOMIQUE ═══
///
/// Une sauvegarde interrompue — crash, batterie, fermeture brutale — ne doit jamais
/// laisser un fichier a moitie ecrit, parce que c est precisement le fichier dont le
/// joueur a besoin. On ecrit donc dans un .tmp, puis on bascule l ancien en .bak,
/// puis on renomme le .tmp. A tout instant, au moins un fichier complet existe.
///
/// ═══ VERSION ET MIGRATION ═══
///
/// Chaque fichier porte son numero de version. Au chargement, un fichier plus ancien
/// passe par Migrate avant d etre distribue aux systemes. C est ce qui permet de
/// faire evoluer le format sans jeter les parties en cours.
///
/// ═══ CE QUI N EST PAS ICI (sous-etapes suivantes) ═══
///
/// 6a ne sauvegarde qu UN systeme, PlayerStats, pour valider le tube de bout en bout.
/// Le monde (grille, brouillard, zones) vient en 6b, les entites en 6c, les quetes
/// et l etat statique en 6d. Les trois fichiers prevus — reglages, profil,
/// emplacements — se declinent sur la meme mecanique ; 6a n ecrit que l emplacement.
/// </summary>
public class SaveSystem : MonoBehaviour
{
    // =========================================================================
    // Format
    // =========================================================================

    /// <summary>
    /// Version du format. A INCREMENTER des qu un morceau change de forme, et
    /// ajouter le cas correspondant dans Migrate.
    /// </summary>
    public const int CurrentVersion = 1;

    private const string FolderName = "saves";
    private const string FileExtension = ".json";
    private const string TempExtension = ".tmp";
    private const string BackupExtension = ".bak";

    // =========================================================================
    // Registre des systemes sauvegardables
    //
    // Meme patron que StatusRegistry et BattlefieldEffectRegistry, qui fonctionnent
    // deja : statique, hote MonoBehaviour auto-cree, aucun objet a poser en scene.
    // =========================================================================

    private static readonly List<ISaveable> _saveables = new List<ISaveable>();
    private static SaveSystem _host;

    private static void EnsureHost()
    {
        if (_host != null) return;
        var go = new GameObject("SaveSystem");
        _host = go.AddComponent<SaveSystem>();
    }

    /// <summary>
    /// Enregistre un systeme. A appeler depuis OnEnable, et Unregister depuis
    /// OnDisable — comme StatusHolder le fait.
    /// </summary>
    public static void Register(ISaveable s)
    {
        if (s == null) return;
        EnsureHost();
        if (_saveables.Contains(s)) return;

        if (string.IsNullOrWhiteSpace(s.SaveId))
        {
            Debug.LogError($"[Save] {s.GetType().Name} n a pas de SaveId : il ne sera " +
                           $"PAS sauvegarde. L identifiant est la cle dans le fichier.");
            return;
        }

        // Deux systemes sur la meme cle s ecraseraient l un l autre, en silence.
        for (int i = 0; i < _saveables.Count; i++)
        {
            if (_saveables[i].SaveId != s.SaveId) continue;
            Debug.LogError($"[Save] SaveId DUPLIQUE : « {s.SaveId} » est deja pris par " +
                           $"{_saveables[i].GetType().Name}. {s.GetType().Name} est ignore.");
            return;
        }

        _saveables.Add(s);
    }

    public static void Unregister(ISaveable s)
    {
        if (s != null) _saveables.Remove(s);
    }

    public static int SaveableCount => _saveables.Count;

    // =========================================================================
    // Chemins
    // =========================================================================

    private static string Folder => Path.Combine(Application.persistentDataPath, FolderName);

    /// <summary>Chemin du fichier d un emplacement. 0 est l emplacement par defaut.</summary>
    public static string PathFor(int slot) =>
        Path.Combine(Folder, "slot" + slot + FileExtension);

    /// <summary>Un fichier existe-t-il pour cet emplacement ?</summary>
    public static bool HasSave(int slot) => File.Exists(PathFor(slot));

    /// <summary>
    /// Lit UNIQUEMENT le type de save sans rien restaurer : renvoie le firstClickDone
    /// du monde (world.grid). false = autosave (mort sans repos, avant le premier clic),
    /// true = save repos / manuelle. Renvoie `defaut` si le fichier ou le champ manque.
    /// Sert au « Continuer » pour choisir entre nouvelle partie (autosave) et
    /// restauration exacte (repos), sans lancer tout le pipeline de Load.
    /// </summary>
    public static bool PeekFirstClickDone(int slot, bool defaut = false)
    {
        try
        {
            JObject root = ReadFile(PathFor(slot));
            if (root == null)
            {
                string bak = PathFor(slot) + BackupExtension;
                if (File.Exists(bak)) root = ReadFile(bak);
                if (root == null) return defaut;
            }

            var data = root["data"] as JObject;
            var grid = data?["world.grid"] as JObject;
            var fcd = grid?["firstClickDone"];
            return fcd != null ? fcd.Value<bool>() : defaut;
        }
        catch
        {
            return defaut;
        }
    }

    // =========================================================================
    // Ecriture
    // =========================================================================

    /// <summary>
    /// Ecrit l etat de tous les systemes enregistres. Renvoie vrai si le fichier est
    /// en place.
    ///
    /// Ne LEVE JAMAIS : une sauvegarde qui echoue ne doit pas interrompre la partie.
    /// Elle previent en console et renvoie faux, a l appelant de decider quoi en dire
    /// au joueur.
    /// </summary>
    /// <summary>
    /// L etat du jeu permet-il d enregistrer ? Delegue a SaveGuard, qui detient la
    /// definition d un etat propre. C est ce que le point de sauvegarde interrogera
    /// avant de proposer son « se reposer ».
    /// </summary>
    public static bool CanSaveNow(out string raison) => SaveGuard.CanSaveNow(out raison);

    public static bool Save(int slot = 0, bool systemSnapshot = false)
    {
        // ─── 6i : LE GARDE-FOU ───
        //
        // La sauvegarde n est plus possible a n importe quel instant. Un fichier
        // ecrit en pleine attaque ennemie decrit un monde dont les machines a etats
        // sont a mi-course, et le relire produisait un heros corrompu : endurance
        // consommee en mode libre, arme bloquee en main, attaque qui deplace.
        //
        // Plutot que de restaurer ces machines — fragile, et a refaire pour chaque
        // systeme a venir — on refuse d ecrire quand l etat n est pas propre. Voir
        // SaveGuard pour le raisonnement complet.
        if (!SaveGuard.CanSaveNow(out string refus, systemSnapshot))
        {
            Debug.LogWarning($"[Save] Sauvegarde refusee : {refus}");
            return false;
        }

        if (_saveables.Count == 0)
        {
            Debug.LogWarning("[Save] Aucun systeme enregistre : rien a sauvegarder.");
            return false;
        }

        var data = new JObject();
        int captured = 0;

        foreach (var s in _saveables)
        {
            if (s == null) continue;
            try
            {
                var state = s.CaptureState();
                if (state == null) continue;              // « rien a dire cette fois »
                data[s.SaveId] = JToken.FromObject(state);
                captured++;
            }
            catch (System.Exception e)
            {
                // Un systeme qui echoue ne doit pas emporter toute la sauvegarde :
                // il vaut mieux un fichier sans son morceau qu aucun fichier.
                Debug.LogError($"[Save] « {s.SaveId} » a echoue a la capture et sera " +
                               $"ABSENT du fichier : {e}");
            }
        }

        var root = new JObject
        {
            ["version"] = CurrentVersion,
            ["savedAt"] = System.DateTime.UtcNow.ToString("o"),
            ["data"] = data
        };

        return WriteAtomic(PathFor(slot), root.ToString(Formatting.Indented), captured);
    }

    /// <summary>
    /// Ecriture en trois temps, pour qu une interruption ne detruise jamais la
    /// sauvegarde existante :
    ///
    ///   1. ecrire le contenu dans un .tmp
    ///   2. si un fichier existe deja, le basculer en .bak
    ///   3. renommer le .tmp en fichier definitif
    ///
    /// A chaque instant, au moins un fichier complet est sur le disque.
    /// </summary>
    private static bool WriteAtomic(string path, string content, int pieces)
    {
        string tmp = path + TempExtension;
        string bak = path + BackupExtension;

        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(tmp, content, System.Text.Encoding.UTF8);

            if (File.Exists(path))
            {
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(path, bak);
            }

            File.Move(tmp, path);

            Debug.Log($"[Save] Sauvegarde ecrite : {pieces} morceau(x) -> {path}");
            return true;
        }
        catch (System.Exception e)
        {
            Debug.LogError($"[Save] Echec d ecriture ({path}) : {e.Message}");

            // Ne pas laisser un .tmp derriere : au prochain essai il serait ecrase,
            // mais sur le disque du joueur c est un fichier orphelin de plus.
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
    }

    // =========================================================================
    // Lecture
    // =========================================================================

    /// <summary>
    /// Relit un emplacement et distribue chaque morceau a son systeme, dans l ordre
    /// de RestoreOrder. Renvoie vrai si le fichier a ete lu.
    ///
    /// Un systeme dont le morceau est absent recoit tout de meme un appel, avec un
    /// SaveState vide : c est ce qui lui permet de se remettre a son etat initial
    /// plutot que de garder celui de la partie precedente.
    /// </summary>
    public static bool Load(int slot = 0)
    {
        string path = PathFor(slot);

        JObject root = ReadFile(path);
        if (root == null)
        {
            // Le fichier principal est illisible : tenter la copie de secours.
            string bak = path + BackupExtension;
            if (File.Exists(bak))
            {
                Debug.LogWarning($"[Save] Fichier principal illisible, lecture du .bak.");
                root = ReadFile(bak);
            }
            if (root == null) return false;
        }

        int version = root["version"]?.Value<int>() ?? 0;
        if (version != CurrentVersion)
        {
            if (!Migrate(root, version)) return false;
        }

        var data = root["data"] as JObject;

        // ─── 6i : FAIRE LE VIDE AVANT DE REMPLIR ───
        //
        // Le fichier est lu, rien n est encore applique : c est le moment. On
        // interrompt le combat, on deverrouille le heros, on range son arme, on
        // efface les visuels de survol — pour que les morceaux s appliquent sur un
        // jeu au repos et non par-dessus une interaction a mi-course.
        //
        // Le garde-fou garantit que le FICHIER est propre ; il ne garantit rien sur
        // l etat du jeu a l instant ou l on charge — depuis un menu, un game over,
        // ou une touche en pleine partie. C est donc ici que ca se passe.
        SaveGuard.ApplyLoadCleanSlate($"emplacement {slot}");

        // Trier une COPIE : un Restore peut enregistrer ou retirer un systeme.
        var ordered = new List<ISaveable>(_saveables);
        ordered.Sort((a, b) => a.RestoreOrder.CompareTo(b.RestoreOrder));

        int restored = 0;
        foreach (var s in ordered)
        {
            if (s == null) continue;
            try
            {
                var piece = data?[s.SaveId] as JObject;
                s.RestoreState(new SaveState(piece));
                if (piece != null) restored++;
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[Save] « {s.SaveId} » a echoue a la restauration : {e}");
            }
        }

        Debug.Log($"[Save] Sauvegarde chargee : {restored} morceau(x) restaure(s) " +
                  $"sur {ordered.Count} systeme(s).");

        // Monde recharge : signal unique, APRES toutes les restaurations, pour que les
        // decors (ferme/moutons, montagnes/HighGrid) et les vues de case se
        // re-synchronisent. Au chargement aucun evenement de grille ne part tout seul.
        var gm = GridManager.Instance;
        if (gm != null)
        {
            EventBus.Publish(new OnWorldReloaded
            {
                Width = gm.Width,
                Height = gm.Height,
                Level = gm.CurrentLevel
            });
        }

        return true;
    }

    private static JObject ReadFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JObject.Parse(File.ReadAllText(path, System.Text.Encoding.UTF8));
        }
        catch (System.Exception e)
        {
            Debug.LogError($"[Save] Lecture impossible ({path}) : {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Amene un fichier d une version anterieure a la version courante. Renvoie faux
    /// si la migration est impossible — mieux vaut refuser de charger que charger un
    /// etat incoherent.
    ///
    /// En version 1 il n y a rien a migrer : tout fichier d une autre version vient
    /// soit du futur, soit d un format qui n a jamais existe.
    /// </summary>
    private static bool Migrate(JObject root, int fromVersion)
    {
        if (fromVersion > CurrentVersion)
        {
            Debug.LogError($"[Save] Fichier en version {fromVersion}, le jeu lit la " +
                           $"version {CurrentVersion}. Sauvegarde ecrite par une version " +
                           $"plus recente du jeu : chargement refuse.");
            return false;
        }

        Debug.LogError($"[Save] Version {fromVersion} inconnue, aucune migration " +
                       $"disponible : chargement refuse.");
        return false;
    }

    /// <summary>Supprime un emplacement, sa copie de secours comprise.</summary>
    public static bool Delete(int slot = 0)
    {
        string path = PathFor(slot);
        try
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + BackupExtension)) File.Delete(path + BackupExtension);
            if (File.Exists(path + TempExtension)) File.Delete(path + TempExtension);
            return true;
        }
        catch (System.Exception e)
        {
            Debug.LogError($"[Save] Suppression impossible ({path}) : {e.Message}");
            return false;
        }
    }

#if UNITY_EDITOR
    // =========================================================================
    // PORTE DE TEST DE LA SOUS-ETAPE 6a (editeur seulement)
    //
    // F5 sauvegarde, F9 recharge, F8 affiche le chemin du fichier et ce qu il
    // contient. Rien a poser en scene, rien a cliquer.
    //
    // Comment tester : joue un peu — prends des degats, gagne de l XP, monte d un
    // niveau — puis F5. Perds encore des PV, puis F9 : les PV, l XP et le niveau
    // doivent revenir a ce qu ils etaient au F5.
    //
    // A RETIRER quand la sauvegarde sera branchee pour de vrai (au lit, aux
    // changements de zone), comme le diagnostic de la 3a l a ete.
    // =========================================================================

    private void Update()
    {
        var kb = UnityEngine.InputSystem.Keyboard.current;
        if (kb == null) return;

        if (kb.f5Key.wasPressedThisFrame)
        {
            // 6i : la touche de developpement est soumise AU MEME garde-fou que le
            // point de sauvegarde. C est volontaire : si F5 pouvait forcer une
            // sauvegarde sale, nous testerions un cas que le joueur ne vivra jamais,
            // et nous passerions notre temps a corriger des bugs imaginaires.
            if (!CanSaveNow(out string refus))
            {
                Debug.LogWarning($"[Save] F5 refuse : {refus}");
                return;
            }

            bool ok = Save(0);
            Debug.Log($"[Save] F5 -> {(ok ? "sauvegarde OK" : "ECHEC")} " +
                      $"({SaveableCount} systeme(s) enregistre(s))");
        }

        if (kb.f9Key.wasPressedThisFrame)
        {
            if (!HasSave(0)) { Debug.LogWarning("[Save] F9 -> aucune sauvegarde. F5 d abord."); return; }
            bool ok = Load(0);
            Debug.Log($"[Save] F9 -> {(ok ? "chargement OK" : "ECHEC")}");
        }

        if (kb.f8Key.wasPressedThisFrame)
        {
            string path = PathFor(0);
            Debug.Log($"[Save] F8 -> fichier : {path}\n" +
                      $"       existe : {HasSave(0)}\n" +
                      $"       systemes enregistres : {SaveableCount}");
            if (HasSave(0))
            {
                try { Debug.Log("[Save] Contenu :\n" + File.ReadAllText(path)); }
                catch (System.Exception e) { Debug.LogWarning("[Save] " + e.Message); }
            }
        }
    }
#endif
}
