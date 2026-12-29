using UnityEngine;

/// <summary>
/// GameModeConfig — Configuration du mode de jeu actif.
/// 
/// NORMAL  : paramètres de jeu standard
/// DEBUG   : paramètres développeur pour tester sans contraintes
///           (XP max, niveau ciblé, montagne visible immédiatement)
/// 
/// SETUP : Attacher sur un GO dans la scène.
///         Changer _mode dans l'Inspector avant de lancer.
/// </summary>
public class GameModeConfig : MonoBehaviour
{
    public static GameModeConfig Instance { get; private set; }

    public enum GameMode { Normal, Debug }

    [Header("=== Mode actif ===")]
    [SerializeField] private GameMode _mode = GameMode.Normal;

    [Header("=== Combat tour par tour ===")]
    [Tooltip("Active le systeme de combat tour par tour. " +
             "Desactive = mode libre (comportement actuel).")]
    [SerializeField] private bool _combatEnabled = true;

    /// <summary>Si true, le TurnManager peut s activer au reveal d un ennemi.</summary>
    public bool CombatEnabled => _combatEnabled;

    [Header("=== Paramètres Debug ===")]
    [Tooltip("Niveau de départ en mode Debug")]
    [SerializeField] private int _debugStartLevel = 1;
    [Tooltip("XP exponent en mode Debug (bas = monter vite)")]
    [SerializeField] private float _debugXpExponent = 0.01f;
    [Tooltip("Ratio de danger en mode Debug")]
    [SerializeField] private float _debugDangerRatio = 0.01f;
    [Tooltip("Spawner montagne immédiatement au niveau cible")]
    [SerializeField] private bool _debugSpawnMountainNow = true;
    [Tooltip("Révéler toute la grille au démarrage")]
    [SerializeField] private bool _debugRevealAll = false;

    [Header("=== Cheats de développement ===")]
    [Tooltip("ÉPÉE uniquement. Si activé : cliquer une case cachée LOINTAINE fait voyager " +
             "le héros jusqu'à elle (via FindBestLaunchPad) puis révèle — révélation « n'importe " +
             "où » pour le développement. Si désactivé (jeu réel) : l'épée ne révèle que ce qui " +
             "est à portée de saut + adjacent depuis la position ACTUELLE du héros. N'affecte " +
             "jamais l'arc ni le javelot.")]
    [SerializeField] private bool _cheatSwordRevealAnywhere = true;

    [Tooltip("Munitions INFINIES (arc/javelot) — pour le développement. Le tir ne décrémente " +
             "plus et n'est jamais bloqué à 0.")]
    [SerializeField] private bool _cheatInfiniteAmmo = false;

    [Tooltip("Objets deposables INFINIS (piege/fumigene) — pour le developpement. La pose/le " +
             "lancer ne decremente plus et n'est jamais bloque a 0.")]
    [SerializeField] private bool _cheatInfiniteDeployables = false;

    [Tooltip("Portails/indoors SANS deplacement — pour le developpement. Si active : cliquer " +
             "une entree OU sortie (grotte, cabane, tente) transite INSTANTANEMENT, sans que le " +
             "heros marche jusqu'a la porte.")]
    [SerializeField] private bool _cheatInstantPortals = false;

    [Tooltip("Endurance ILLIMITEE — pour le developpement. La stamina reste au maximum en " +
             "permanence : aucun deplacement/attaque ne la consomme et rien n'est jamais bloque " +
             "par la fatigue. Utile tant que l'equilibrage de l'endurance n'est pas finalise.")]
    [SerializeField] private bool _cheatUnlimitedStamina = false;

    [Tooltip("PARADE/ESQUIVE FACILE — pour le developpement. Si active : la fenetre de reaction " +
             "(parade ET esquive) est portee a 'Cheat Parry Window Seconds' et le SPAM du clic " +
             "droit est autorise (marteler le bouton pare facilement). Si desactive (jeu reel) : " +
             "fenetres normales du TurnManager + UN SEUL clic compte par attaque (anti-spam).")]
    [SerializeField] private bool _cheatEasyParry = false;

    [Tooltip("Fenetre de reaction (s) utilisee quand 'Cheat Easy Parry' est actif. Reglable. " +
             "1 s par defaut = tres permissif. Sans effet si le cheat est desactive.")]
    [SerializeField] private float _cheatParryWindowSeconds = 1f;

    // ─── Accesseurs ──────────────────────────────────────────────────────────

    public bool IsDebug => _mode == GameMode.Debug;
    public bool IsNormal => _mode == GameMode.Normal;
    public int DebugStartLevel => _debugStartLevel;
    public float DebugXpExponent => _debugXpExponent;
    public float DebugDangerRatio => _debugDangerRatio;
    public bool DebugSpawnMountain => _debugSpawnMountainNow;
    public bool DebugRevealAll => _debugRevealAll;

    /// <summary>ÉPÉE uniquement — cheat dev : révélation par voyage « n'importe où » au clic.
    /// OFF = jeu réel (épée révèle seulement à portée de saut + adjacent depuis la position
    /// actuelle). N'affecte jamais arc/javelot.</summary>
    public bool CheatSwordRevealAnywhere => _cheatSwordRevealAnywhere;

    /// <summary>Cheat dev : munitions infinies (arc/javelot).</summary>
    public bool CheatInfiniteAmmo => _cheatInfiniteAmmo;

    /// <summary>Cheat dev : objets deposables infinis (piege/fumigene).</summary>
    public bool CheatInfiniteDeployables => _cheatInfiniteDeployables;

    /// <summary>Cheat dev : entrer/sortir des portails et indoors sans deplacement (instantane).</summary>
    public bool CheatInstantPortals => _cheatInstantPortals;

    /// <summary>Cheat dev : endurance illimitee (reste au max, jamais de blocage fatigue).</summary>
    public bool CheatUnlimitedStamina => _cheatUnlimitedStamina;

    /// <summary>Cheat dev : parade/esquive facile — fenetre elargie (CheatParryWindowSeconds)
    /// + spam du clic droit autorise. OFF = jeu reel (fenetres normales + un seul clic/attaque).</summary>
    public bool CheatEasyParry => _cheatEasyParry;

    /// <summary>Fenetre de reaction (s) quand CheatEasyParry est actif (1 s par defaut).</summary>
    public float CheatParryWindowSeconds => _cheatParryWindowSeconds;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;

        if (IsDebug)
            Debug.Log($"[GameMode] MODE DEBUG actif — niveau {_debugStartLevel}, " +
                      $"xpExp={_debugXpExponent}, danger={_debugDangerRatio}");
        else
            Debug.Log("[GameMode] MODE NORMAL");
    }

    // ─── Raccourci clavier en jeu ─────────────────────────────────────────────
    private void Update()
    {
        // F1 = basculer mode Debug/Normal (en développement seulement)
#if UNITY_EDITOR
        if (UnityEngine.InputSystem.Keyboard.current?.f1Key.wasPressedThisFrame == true)
        {
            _mode = _mode == GameMode.Normal ? GameMode.Debug : GameMode.Normal;
            Debug.Log($"[GameMode] Basculé → {_mode}");
        }
#endif
    }
}
