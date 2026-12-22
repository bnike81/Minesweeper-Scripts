using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Chantier ⑥ — 6k2 : le registre des morts de la partie.
///
/// Une mort n est qu un couple : la CASE ou le heros est tombe, et l orientation
/// de sa chute. La couche n y figure pas, volontairement : mourir en (12,7) en
/// surface puis en (12,7) en grotte doit donner UN seul skull. Les grilles se
/// replient sur une seule carte, et un emplacement ne porte qu un visuel.
///
/// La PREMIERE mort d un emplacement fixe son orientation. Les suivantes au meme
/// endroit ne changent rien : le visuel ne bouge plus, qu on y meure une fois ou
/// dix. C est pour cela que Enregistrer ne remplace jamais une entree existante.
///
/// La liste vit le temps de la PARTIE : elle traverse les morts et les
/// « Continuer », et se vide a OnRunStarted. Elle n est pas sauvegardee — la
/// mettre dans la sauvegarde sera une petite bouchee quand ce sera utile.
///
/// Statique et sans MonoBehaviour : rien a poser dans la scene, et le rideau
/// comme la future carte scrollable lisent la meme source.
/// </summary>
public static class DeathRegistry
{
    /// <summary>Une mort retenue : ou, et dans quel sens.</summary>
    public struct Mort
    {
        public int X;
        public int Y;
        public bool FaceDroite;
    }

    private static readonly List<Mort> _morts = new List<Mort>();

    /// <summary>Les morts de la partie, dans l ordre ou elles sont arrivees.</summary>
    public static IReadOnlyList<Mort> Morts => _morts;

    public static int Compte => _morts.Count;

    /// <summary>
    /// Retient une mort. Si l emplacement en porte deja une, on ne touche a RIEN :
    /// ni doublon, ni changement d orientation.
    /// Retourne true seulement si une nouvelle entree a ete creee.
    /// </summary>
    public static bool Enregistrer(int x, int y, bool faceDroite)
    {
        for (int i = 0; i < _morts.Count; i++)
            if (_morts[i].X == x && _morts[i].Y == y)
            {
                Debug.Log($"<color=#FF3366>[Morts]</color> ({x},{y}) portait deja un skull — " +
                          $"on garde le premier. Total : {_morts.Count}.");
                return false;
            }

        _morts.Add(new Mort { X = x, Y = y, FaceDroite = faceDroite });
        Debug.Log($"<color=#FF3366>[Morts]</color> Mort retenue en ({x},{y}) " +
                  $"regard {(faceDroite ? "droite" : "gauche")}. Total : {_morts.Count}.");
        return true;
    }

    /// <summary>Un emplacement porte-t-il un skull ?</summary>
    public static bool PorteUnSkull(int x, int y)
    {
        for (int i = 0; i < _morts.Count; i++)
            if (_morts[i].X == x && _morts[i].Y == y) return true;
        return false;
    }

    /// <summary>Nouvelle partie : on oublie tout.</summary>
    public static void Vider()
    {
        if (_morts.Count == 0) return;
        Debug.Log($"<color=#AAFFFF>[Morts]</color> Registre vide ({_morts.Count} oubliee(s)).");
        _morts.Clear();
    }

    /// <summary>
    /// Copie des morts courantes. Sert a PRESERVER les skulls au travers d un reset
    /// (le « Continuer » depuis l autosave initiale repart en nouvelle partie, ce qui
    /// publie OnRunStarted -> Vider() ; on capture avant, on restaure apres).
    /// </summary>
    public static List<Mort> Snapshot() => new List<Mort>(_morts);

    /// <summary>
    /// Remplace le registre par la liste fournie (preservation au continue). Les
    /// skulls reapparaitront a la prochaine mort — cumul des morts a travers les runs.
    /// </summary>
    public static void Restore(IReadOnlyList<Mort> morts)
    {
        _morts.Clear();
        if (morts != null)
            for (int i = 0; i < morts.Count; i++)
                _morts.Add(morts[i]);
        Debug.Log($"<color=#AAFFFF>[Morts]</color> Registre restaure ({_morts.Count} conservee(s)).");
    }
}
