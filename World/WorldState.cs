using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// WorldState — le magasin GÉNÉRIQUE des faits du monde, persistant.
///
/// Chantier ⑥ 6n. C'est la dernière fondation de la sauvegarde : un endroit, unique
/// et neutre, où n'importe quel système peut déposer un fait durable — « cette quête
/// est finie », « on en est à telle étape », « tel élément est ici » — et le relire
/// après un sauver → quitter → recharger.
///
/// ─── POURQUOI UN MAGASIN GÉNÉRIQUE, ET PAS UN SAVER PAR SYSTÈME ───
///
/// Les faits du monde sont nombreux, petits, et surtout PAS ENCORE CONNUS : les
/// quêtes viendront avec les secteurs, bien plus tard. Donner à chacune son propre
/// ISaveable obligerait à créer un fichier à chaque fait inventé. Ici, un seul
/// système sauvegardé porte tous les faits, et un fait nouveau ne coûte qu'un appel.
/// WorldState ne connaît aucune quête ; il STOCKE ce qu'on y écrit.
///
/// ─── LA CONVENTION DE CLÉS ───
///
/// Clé texte, stable, en minuscules, par domaine : « quete.&lt;id&gt;.&lt;champ&gt; ».
/// Exemple pour une future quête :
///
///   WorldState.SetFlag  ("quete.berger.finie", true);
///   WorldState.SetInt   ("quete.berger.moutons", 3);
///   WorldState.SetString("quete.berger.etape", "ramener");
///   WorldState.SetCell  ("quete.berger.ferme", new Vector2Int(x, y));
///
///   bool fini = WorldState.GetFlag("quete.berger.finie");   // défaut false
///
/// Un identifiant TEXTE, jamais un index ni un nom de type : même raison que pour les
/// ennemis (④) et les objets (⑤) — un nom de type se renomme, une sauvegarde non.
///
/// ─── CE QU'IL NE FAIT PAS (pour l'instant) ───
///
/// Il ne câble AUCUNE quête : la quête des moutons (QuestManager) reste son prototype
/// actuel, non branché. Et il ne fait pas RÉAPPARAÎTRE les éléments physiques d'une
/// quête (PNJ, décor) au chargement — cela viendra avec le chantier ⑦ (« Quêtes &
/// PNJ en données »), quand les PNJ seront décrits de façon persistable. 6n ne livre
/// que la fondation : l'endroit où ranger les faits.
/// </summary>
public class WorldState : MonoBehaviour, ISaveable
{
    private static WorldState _host;

    /// <summary>
    /// Rien en scène ne porte « les faits du monde » : l'hôte est créé à l'exécution,
    /// comme ZoneStateSaver et EnemyStateSaver, et pour la même raison — un
    /// sauvegardable doit s'enregistrer avant qu'on sauvegarde, et rien ne l'appelle
    /// de lui-même.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureHost()
    {
        if (_host != null) return;
        var go = new GameObject("WorldState");
        _host = go.AddComponent<WorldState>();

        // 6m-2 BUILD FIX : hote runtime persistant (voir DeathSequence). Sans cela
        // il est detruit au changement de scene dans le .exe, et l etat du monde
        // n a plus d hote entre les scenes.
        DontDestroyOnLoad(go);
    }

    private static WorldState H()
    {
        if (_host == null) EnsureHost();
        return _host;
    }

    private void Awake()
    {
        if (_host != null && _host != this) { Destroy(gameObject); return; }
        _host = this;
    }

    private void OnEnable() => SaveSystem.Register(this);
    private void OnDisable() => SaveSystem.Unregister(this);

    private void OnRunStarted(OnRunStarted _) => _facts = new Facts();

    private void Start() => EventBus.Subscribe<OnRunStarted>(OnRunStarted);
    private void OnDestroy() => EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);

    // =========================================================================
    // Données
    // =========================================================================

    /// <summary>
    /// L'état écrit dans le fichier : des dictionnaires par type, que Newtonsoft
    /// sérialise sans aide. Les cases sont deux entiers (x, y).
    /// </summary>
    [System.Serializable]
    public class Facts
    {
        public Dictionary<string, bool> flags = new();
        public Dictionary<string, int> ints = new();
        public Dictionary<string, string> strings = new();
        public Dictionary<string, int[]> cells = new();
    }

    private Facts _facts = new();

    // =========================================================================
    // API statique — lecture / écriture des faits
    // =========================================================================

    public static void SetFlag(string key, bool value) { if (Valid(key)) H()._facts.flags[key] = value; }
    public static bool GetFlag(string key, bool def = false)
        => H()._facts.flags.TryGetValue(key, out var v) ? v : def;

    public static void SetInt(string key, int value) { if (Valid(key)) H()._facts.ints[key] = value; }
    public static int GetInt(string key, int def = 0)
        => H()._facts.ints.TryGetValue(key, out var v) ? v : def;

    public static void SetString(string key, string value) { if (Valid(key)) H()._facts.strings[key] = value; }
    public static string GetString(string key, string def = "")
        => H()._facts.strings.TryGetValue(key, out var v) ? v : def;

    public static void SetCell(string key, Vector2Int cell)
    {
        if (Valid(key)) H()._facts.cells[key] = new[] { cell.x, cell.y };
    }
    public static bool TryGetCell(string key, out Vector2Int cell)
    {
        if (H()._facts.cells.TryGetValue(key, out var a) && a != null && a.Length == 2)
        {
            cell = new Vector2Int(a[0], a[1]);
            return true;
        }
        cell = default;
        return false;
    }
    public static Vector2Int GetCell(string key, Vector2Int def)
        => TryGetCell(key, out var c) ? c : def;

    public static bool Has(string key)
    {
        var f = H()._facts;
        return f.flags.ContainsKey(key) || f.ints.ContainsKey(key)
            || f.strings.ContainsKey(key) || f.cells.ContainsKey(key);
    }

    public static void Remove(string key)
    {
        var f = H()._facts;
        f.flags.Remove(key); f.ints.Remove(key);
        f.strings.Remove(key); f.cells.Remove(key);
    }

    /// <summary>Efface TOUS les faits (utilisé sur une nouvelle partie).</summary>
    public static void Clear() => H()._facts = new Facts();

    private static bool Valid(string key)
    {
        if (!string.IsNullOrWhiteSpace(key)) return true;
        Debug.LogWarning("[WorldState] Clé vide ignorée.");
        return false;
    }

    // =========================================================================
    // Sauvegarde (ISaveable)
    // =========================================================================

    public string SaveId => "world.facts";

    /// <summary>
    /// 5 : très tôt. Les faits sont une fondation que d'autres systèmes pourront
    /// vouloir relire pendant LEUR propre restauration ; ils doivent donc déjà être là.
    /// </summary>
    public int RestoreOrder => 5;

    public object CaptureState()
    {
        // Rien à écrire si aucun fait : les sauvegardes restent vierges tant que
        // personne n'a rien déposé.
        if (_facts.flags.Count == 0 && _facts.ints.Count == 0
            && _facts.strings.Count == 0 && _facts.cells.Count == 0)
            return null;
        return _facts;
    }

    public void RestoreState(SaveState state)
    {
        // Sauvegarde antérieure à ce système, ou aucun fait : on repart vierge.
        _facts = state.IsEmpty ? new Facts() : state.As<Facts>();

        // As<T> ne renvoie jamais null, mais un JSON partiel pourrait laisser un
        // dictionnaire à null : on garantit des conteneurs utilisables.
        _facts.flags ??= new();
        _facts.ints ??= new();
        _facts.strings ??= new();
        _facts.cells ??= new();
    }
}
