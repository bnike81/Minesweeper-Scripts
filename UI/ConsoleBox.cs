using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// ConsoleBox — journal de jeu scrollable, sous la DialogueBox.
///
/// Reinterpretation SIMPLE de la DialogueBox : un seul TextMeshProUGUI qui contient tout
/// l'historique, dans un ScrollRect. PAS de typewriter (ajout instantane), PAS de queue :
/// chaque evenement de jeu ajoute une ligne coloree et on auto-scroll en bas (sauf si le
/// joueur a scrolle pour relire l'historique).
///
/// La taille de la box est reglee DANS L'EDITEUR et reste fixe en jeu (pas de resize runtime).
///
/// La console n'emet RIEN : elle ne fait qu'ECOUTER des evenements EventBus deja existants.
///  - OnNotification      : le gros du contenu (degats infliges/subis, ennemi vaincu, parade,
///                          epuise, soins, pieges, boutique, sauts, niveau, quetes...). Couleur
///                          selon NotificationType.
///  - OnItemPickedUp      : « Ramasse : <nom FR> » (nom via Inventory.Database). L'or ramasse
///                          passe aussi par la (PieceOr est un ItemID).
///  - OnAmmoEmpty         : « Plus de munitions ! »
///  - OnDeployableAmmoEmpty : « Plus d'objets a poser ! »
///  - OnRunStarted        : vide le journal (nouvelle partie).
///
/// Anti-doublon : on NE s'abonne PAS a OnLevelUp / OnGoldChanged / OnXPGained — ils sont deja
/// couverts par OnNotification (niveau) ou par le ramassage (or), sinon chaque ligne sortirait
/// en double.
///
/// SETUP EDITEUR : dupliquer le prefab DialogueBox sous la dialog box, retirer le script
/// DialogueBox, ajouter CE script, et re-brancher _panel / _scrollRect / _historyText /
/// _scrollContent (le ScrollRect garde DialogueScrollHandler pour la molette).
/// </summary>
public class ConsoleBox : MonoBehaviour
{
    public static ConsoleBox Instance { get; private set; }

    [Header("Refs (prefab duplique de la DialogueBox)")]
    [SerializeField] private GameObject _panel;
    [SerializeField] private ScrollRect _scrollRect;
    [Tooltip("Un seul TextMeshPro qui contient tout l'historique du journal.")]
    [SerializeField] private TextMeshProUGUI _historyText;
    [Tooltip("RectTransform du Content dans le ScrollRect.")]
    [SerializeField] private RectTransform _scrollContent;

    [Header("Couleurs par type de notification")]
    [SerializeField] private Color _colorInfo = new Color(0.82f, 0.82f, 0.82f);
    [SerializeField] private Color _colorItem = new Color(0.50f, 0.90f, 1.00f);
    [SerializeField] private Color _colorDamage = new Color(1.00f, 0.50f, 0.45f);
    [SerializeField] private Color _colorLevelUp = new Color(1.00f, 0.85f, 0.30f);
    [SerializeField] private Color _colorWarning = new Color(1.00f, 0.75f, 0.30f);
    [SerializeField] private Color _colorXP = new Color(0.70f, 0.90f, 0.50f);

    [Header("Historique")]
    [Tooltip("Nombre max de lignes conservees (les plus anciennes sont retirees).")]
    [SerializeField, Range(20, 1000)] private int _maxLines = 200;
    [Tooltip("Si le joueur est a moins de ce ratio du bas, une nouvelle ligne auto-scrolle en bas. " +
             "Sinon on le laisse lire l'historique sans sauter.")]
    [SerializeField, Range(0f, 0.3f)] private float _autoScrollThreshold = 0.05f;

    private readonly System.Collections.Generic.List<string> _lines =
        new System.Collections.Generic.List<string>();

    // =========================================================================
    // Lifecycle
    // =========================================================================

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }

    private void OnEnable()
    {
        EventBus.Subscribe<OnNotification>(OnNotif);
        EventBus.Subscribe<OnItemPickedUp>(OnItemPicked);
        EventBus.Subscribe<OnAmmoEmpty>(OnAmmoOut);
        EventBus.Subscribe<OnDeployableAmmoEmpty>(OnDeployableOut);
        EventBus.Subscribe<OnRunStarted>(OnRun);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnNotification>(OnNotif);
        EventBus.Unsubscribe<OnItemPickedUp>(OnItemPicked);
        EventBus.Unsubscribe<OnAmmoEmpty>(OnAmmoOut);
        EventBus.Unsubscribe<OnDeployableAmmoEmpty>(OnDeployableOut);
        EventBus.Unsubscribe<OnRunStarted>(OnRun);
    }

    // =========================================================================
    // Handlers d'evenements
    // =========================================================================

    private void OnNotif(OnNotification e)
    {
        // Les discussions (PNJ/quete/marchand) sont deja dans la DialogueBox → pas de doublon ici.
        if (e.Type == NotificationType.Dialogue) return;
        Append(e.Message, ColorFor(e.Type));
    }

    private void OnItemPicked(OnItemPickedUp e)
    {
        string name = null;
        if (Inventory.Database != null)
        {
            var data = Inventory.Database.Get(e.ItemID);
            if (data != null) name = data.displayName;
        }
        if (string.IsNullOrEmpty(name)) name = e.ItemID.ToString();

        // Compte TOUJOURS affiche, format « 1x pomme ».
        int qty = e.Quantity > 0 ? e.Quantity : 1;
        Append("Ramasse : " + qty + "x " + name, _colorItem);
    }

    private void OnAmmoOut(OnAmmoEmpty e) => Append("Plus de munitions !", _colorWarning);
    private void OnDeployableOut(OnDeployableAmmoEmpty e) => Append("Plus d'objets a poser !", _colorWarning);
    private void OnRun(OnRunStarted e) { _lines.Clear(); Rebuild(false); }

    private Color ColorFor(NotificationType t)
    {
        switch (t)
        {
            case NotificationType.Item: return _colorItem;
            case NotificationType.Damage: return _colorDamage;
            case NotificationType.LevelUp: return _colorLevelUp;
            case NotificationType.Warning: return _colorWarning;
            case NotificationType.XP: return _colorXP;
            default: return _colorInfo;   // Info
        }
    }

    // =========================================================================
    // Rendu
    // =========================================================================

    /// <summary>Ajoute une ligne coloree au journal et rafraichit l'affichage.</summary>
    public void Append(string text, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;

        string hex = ColorUtility.ToHtmlStringRGB(color);
        _lines.Add("<color=#" + hex + ">" + text + "</color>");
        while (_lines.Count > _maxLines) _lines.RemoveAt(0);

        Rebuild(true);
    }

    private void Rebuild(bool autoScroll)
    {
        if (_historyText == null) return;

        // On n'auto-scrolle que si le joueur etait deja (quasi) en bas, pour ne pas le
        // yank pendant qu'il relit l'historique.
        bool atBottom = _scrollRect == null
                        || _scrollRect.verticalNormalizedPosition <= _autoScrollThreshold;

        _historyText.text = string.Join("\n", _lines);
        _historyText.ForceMeshUpdate();

        if (_scrollContent != null)
            _scrollContent.SetSizeWithCurrentAnchors(
                RectTransform.Axis.Vertical, _historyText.preferredHeight);

        Canvas.ForceUpdateCanvases();

        if (autoScroll && atBottom && _scrollRect != null)
            _scrollRect.verticalNormalizedPosition = 0f;   // 0 = bas
    }

    // =========================================================================
    // API publique
    // =========================================================================

    /// <summary>Affiche / masque la console (ex. bouton ou raccourci).</summary>
    public void TogglePanel()
    {
        if (_panel != null) _panel.SetActive(!_panel.activeSelf);
    }

    /// <summary>Permet d'ecrire une ligne « systeme » depuis du code de jeu si besoin.</summary>
    public void Log(string text) => Append(text, _colorInfo);
}
