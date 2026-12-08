using UnityEngine;
using UnityEngine.UI;
using System;

/// <summary>
/// RestPanel — le petit panneau « Se reposer » + croix.
///
/// Chantier 6m-2. Le panneau est CONSTRUIT PAR BENOÎT dans le canvas (une seule
/// fois) et réutilisé par tous les sacs/lits : ce script ne dessine rien, il ne
/// fait qu'afficher/masquer le panneau et relayer les deux boutons.
///
/// SETUP (inspecteur) :
///   - Pose ce composant sur le GameObject racine de ton panneau (ou sur le canvas).
///   - « Panel »      → le GameObject du panneau à montrer/cacher.
///   - « Btn Rest »   → le bouton « Se reposer ».
///   - « Btn Close »  → la croix (fermer sans dormir).
///
/// RestController l'ouvre avec deux callbacks : un pour « Se reposer », un pour
/// la croix. Un seul panneau en scène (singleton).
/// </summary>
public class RestPanel : MonoBehaviour
{
    public static RestPanel Instance { get; private set; }

    [Header("=== UI à câbler ===")]
    [Tooltip("Le GameObject du panneau, montré/masqué. Masqué au démarrage.")]
    [SerializeField] private GameObject _panel;

    [Tooltip("Bouton « Se reposer ».")]
    [SerializeField] private Button _btnRest;

    [Tooltip("Bouton croix : ferme sans dormir.")]
    [SerializeField] private Button _btnClose;

    private Action _onRest;
    private Action _onClose;

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;

        if (_panel != null) _panel.SetActive(false);

        // Les écouteurs sont posés une seule fois ; seuls les callbacks changent
        // à chaque ouverture (Open).
        _btnRest?.onClick.AddListener(() => _onRest?.Invoke());
        _btnClose?.onClick.AddListener(() => _onClose?.Invoke());
    }

    /// <summary>Ouvre le panneau et branche les deux actions pour cette ouverture.</summary>
    public void Open(Action onRest, Action onClose)
    {
        _onRest = onRest;
        _onClose = onClose;
        if (_panel != null) _panel.SetActive(true);
    }

    public void Close()
    {
        if (_panel != null) _panel.SetActive(false);
    }
}
