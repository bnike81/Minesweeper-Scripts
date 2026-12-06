using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Collections;

/// <summary>
/// CampfireUI - Interface de cuisson du feu de camp.
/// Drag and drop depuis inventaire. Cuisson temps reel.
/// </summary>
public class CampfireUI : MonoBehaviour
{
    public static CampfireUI Instance { get; private set; }

    [Header("=== Panel ===")]
    [SerializeField] private GameObject _panel;
    [SerializeField] private Button _btnClose;
    [SerializeField] private Button _btnCook;

    /// <summary>
    /// Bouton « se reposer » (chantier ⑥ 6j). A poser dans le panneau et a glisser
    /// ici. S il reste vide, le feu de camp fonctionne exactement comme avant : rien
    /// ne casse, il n y a simplement pas de point de repos.
    /// </summary>
    [SerializeField] private Button _btnRest;
    [SerializeField] private TextMeshProUGUI _statusText;

    [Header("=== Feu de Camp ===")]
    [SerializeField] private CampfireNPC _campfireNPC;

    [Header("=== Slots ===")]
    [SerializeField] private CookingSlot _slotInput;
    [SerializeField] private CookingSlot _slotFuel;
    [SerializeField] private CookingSlot _slotOutput;

    [Header("=== Barres ===")]
    [SerializeField] private Image _cookBar;
    [SerializeField] private Image _fuelBar;
    [SerializeField] private TextMeshProUGUI _cookBarText;
    [SerializeField] private TextMeshProUGUI _fuelBarText;

    [Header("=== Recette ===")]
    [SerializeField, Range(1, 6)] private int _branchesPerSteak = 3;
    [SerializeField, Range(1f, 15f)] private float _cookTimePerBranch = 5f;

    [Header("=== Items ===")]
    [SerializeField] private ItemData _itemSteackCru;
    [SerializeField] private ItemData _itemSteackCuit;
    [SerializeField] private ItemData _itemBranche;

    // Etat
    private bool _isCooking = false;
    private int _steaksQueued = 0;
    private int _branchesQueued = 0;
    private int _steaksCooked = 0;
    private int _branchesUsed = 0;

    // -------------------------------------------------------------------------

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        if (_panel != null) _panel.SetActive(false);
    }

    private void Start()
    {
        _btnClose?.onClick.AddListener(CloseUI);
        _btnCook?.onClick.AddListener(StartCooking);
        _btnRest?.onClick.AddListener(RestHere);     // 6j
        if (_cookBar != null) _cookBar.fillAmount = 0f;
        if (_fuelBar != null) _fuelBar.fillAmount = 1f;


    }

    // -------------------------------------------------------------------------
    // Ouverture / Fermeture
    // -------------------------------------------------------------------------

    public void OpenUI()
    {
        if (_panel != null) _panel.SetActive(true);
        RefreshSlots();
        RefreshRestButton();                 // 6j

        if (_isCooking)
            SetStatus("Cuisson en cours - " + _steaksCooked + "/" + _steaksQueued + " steack(s) cuit(s)");
        else
            SetStatus("Glisse un steack et des branches pour cuire !");
    }

    // -------------------------------------------------------------------------
    // Point de repos (chantier ⑥ 6j)
    // -------------------------------------------------------------------------
    //
    // Le feu de camp est le premier endroit du jeu ou l on peut enregistrer. Tout le
    // travail est dans SaveSpot ; ici on ne fait que l atteindre et montrer ce qu il
    // repond.
    //
    // Pourquoi l objet du MONDE porte le point de repos, et pas ce panneau : c est
    // le feu de camp qui est reposable, pas son interface. Le jour ou un sac de
    // couchage arrive, il portera le sien et n aura rien a emprunter ici.

    /// <summary>
    /// Le point de repos de ce feu de camp, cree a la volee s il n existe pas —
    /// aucune pose en scene n est donc necessaire, seulement le bouton.
    /// </summary>
    private SaveSpot Spot()
    {
        var hote = _campfireNPC != null ? _campfireNPC.gameObject : gameObject;
        return SaveSpot.For(hote, "feu de camp");
    }

    /// <summary>
    /// Allume ou eteint le bouton selon ce que l etat du jeu permet, a l ouverture du
    /// panneau. Un bouton eteint vaut mieux qu un bouton qui refuse apres le clic.
    /// </summary>
    private void RefreshRestButton()
    {
        if (_btnRest == null) return;
        _btnRest.interactable = !_isCooking && SaveSystem.CanSaveNow(out _);
    }

    private void RestHere()
    {
        // L objection propre a l hote, et lui seul la connait : la cuisson n est pas
        // sauvegardee (ni _isCooking, ni la file de steacks, ni le combustible).
        // Enregistrer au milieu la perdrait, ou pire la laisserait en suspens au
        // chargement. On refuse, dans l esprit du chantier ⑥ 6i : on refuse un etat
        // sale plutot que de pretendre le restaurer.
        if (_isCooking)
        {
            SetStatus("Attends la fin de la cuisson pour te reposer.");
            return;
        }

        var spot = Spot();
        if (spot == null) { SetStatus("Impossible de se reposer ici."); return; }

        if (spot.Rest(out string message))
        {
            SetStatus(message);
            if (_btnRest != null) _btnRest.interactable = false;   // deja fait
        }
        else
        {
            SetStatus(message);
            RefreshRestButton();
        }
    }

    public void CloseUI()
    {
        // Ferme juste le panel - la cuisson continue en arriere-plan
        if (_panel != null) _panel.SetActive(false);
    }

    // -------------------------------------------------------------------------
    // Helpers NPC
    // -------------------------------------------------------------------------

    private CampfireNPC GetNPC()
    {
        if (_campfireNPC != null) return _campfireNPC;

        // Cherche parmi tous les CampfireNPC celui avec un SpriteRenderer
        var all = FindObjectsOfType<CampfireNPC>();
        foreach (var npc in all)
        {
            var sr = npc.GetComponent<SpriteRenderer>();
            if (sr == null) sr = npc.GetComponentInChildren<SpriteRenderer>();
            if (sr != null) { _campfireNPC = npc; break; }
        }
        if (_campfireNPC == null && all.Length > 0)
            _campfireNPC = all[0];

        Debug.Log("<color=#FF8800>[CampfireUI]</color> NPC trouve: "
            + (_campfireNPC != null ? _campfireNPC.gameObject.name : "NULL"));
        return _campfireNPC;
    }

    // -------------------------------------------------------------------------
    // Cuisson
    // -------------------------------------------------------------------------

    public void StartCooking()
    {
        if (_isCooking) return;

        int steaks = _slotInput?.Quantity ?? 0;
        int branches = _slotFuel?.Quantity ?? 0;

        if (steaks <= 0) { SetStatus("Pas de steack a cuire !"); return; }
        if (branches < _branchesPerSteak) { SetStatus("Il faut " + _branchesPerSteak + " branches par steack !"); return; }

        int steaksPossible = branches / _branchesPerSteak;
        int steaksToCook = Mathf.Min(steaks, steaksPossible);

        _steaksQueued = steaksToCook;
        _branchesQueued = steaksToCook * _branchesPerSteak;
        _steaksCooked = 0;
        _branchesUsed = 0;

        GetNPC()?.Light();
        SetStatus("Cuisson de " + steaksToCook + " steack(s)...");
        StartCoroutine(CookRoutine());
    }

    private IEnumerator CookRoutine()
    {
        _isCooking = true;
        if (_btnCook != null) _btnCook.interactable = false;

        while (_steaksCooked < _steaksQueued)
        {
            // Cuire 1 steack = branchesPerSteak branches
            for (int b = 0; b < _branchesPerSteak; b++)
            {
                _branchesUsed++;
                float elapsed = 0f;
                float cookStart = (float)b / _branchesPerSteak;

                while (elapsed < _cookTimePerBranch)
                {
                    elapsed += Time.deltaTime;
                    float t = elapsed / _cookTimePerBranch;

                    if (_fuelBar != null) _fuelBar.fillAmount = 1f - t;
                    if (_cookBar != null) _cookBar.fillAmount = cookStart + t / _branchesPerSteak;

                    if (_fuelBarText != null)
                        _fuelBarText.text = (_branchesQueued - _branchesUsed + 1) + " branche(s)";
                    if (_cookBarText != null)
                        _cookBarText.text = _steaksCooked + "/" + _steaksQueued;

                    yield return null;
                }
                if (_fuelBar != null) _fuelBar.fillAmount = 1f;
            }

            // Steack cuit !
            _steaksCooked++;
            if (_slotOutput != null && _itemSteackCuit != null)
                _slotOutput.SetItem(_itemSteackCuit, _steaksCooked);

            if (_cookBar != null) _cookBar.fillAmount = 0f;
            SetStatus(_steaksCooked + "/" + _steaksQueued + " steack(s) cuit(s) !");

            // Flash vert
            if (_cookBar != null)
            {
                _cookBar.color = Color.green;
                yield return new WaitForSeconds(0.2f);
                _cookBar.color = new Color(1f, 0.5f, 0f);
            }
        }

        FinishCooking();
    }

    private void FinishCooking()
    {
        _isCooking = false;
        GetNPC()?.Extinguish();
        if (_btnCook != null) _btnCook.interactable = true;
        RefreshRestButton();                 // 6j : la cuisson finie, on peut se reposer

        // Retirer les items utilises des slots
        _slotInput?.RemoveQuantity(_steaksCooked);
        _slotFuel?.RemoveQuantity(_steaksCooked * _branchesPerSteak);
        // Les steacks cuits restent dans slotOutput - joueur doit les glisser

        SetStatus("Cuisson terminee ! Glisse les steacks dans ton sac !");
        EventBus.Publish(new OnNotification
        {
            Message = _steaksCooked + " steack(s) cuit(s) - recupère-les !",
            Type = NotificationType.Item
        });
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private void ReturnItemsToInventory()
    {
        int steaks = _slotInput?.Quantity ?? 0;
        int branches = _slotFuel?.Quantity ?? 0;
        int cooked = _slotOutput?.Quantity ?? 0;

        if (steaks > 0 && _itemSteackCru != null) Inventory.Instance?.AddItem(_itemSteackCru, steaks);
        if (branches > 0 && _itemBranche != null) Inventory.Instance?.AddItem(_itemBranche, branches);
        if (cooked > 0 && _itemSteackCuit != null) Inventory.Instance?.AddItem(_itemSteackCuit, cooked);

        _slotInput?.Clear();
        _slotFuel?.Clear();
        _slotOutput?.Clear();
    }

    private void RefreshSlots()
    {
        _slotInput?.RefreshVisual();
        _slotFuel?.RefreshVisual();
        _slotOutput?.RefreshVisual();
    }

    private void SetStatus(string msg)
    {
        if (_statusText != null) _statusText.text = msg;
    }
}
