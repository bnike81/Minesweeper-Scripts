using System.Collections;
using UnityEngine;

/// <summary>
/// DeathSequence — ce qui se passe entre « les coeurs tombent a zero » et « game over ».
///
/// ─── POURQUOI CE FICHIER EXISTE ───
///
/// Mourir et « game over » etaient le MEME INSTANT. PlayerStats.TriggerDeath
/// publiait OnPlayerDied puis appelait aussitot GameManager.TriggerGameOver(), qui
/// met Time.timeScale a zero. L animation de chute n avait donc pas une seule image
/// pour jouer : le jeu se figeait sur le coup fatal.
///
/// Les deux sont desormais separes. Mourir ouvre une SEQUENCE ; le game over en est
/// la derniere etape. Entre les deux, il y a de la place — aujourd hui pour la
/// chute, demain pour le rideau, les cranes et le titre.
///
/// ─── CE QU ELLE FAIT, ET DANS CET ORDRE ───
///
/// 1. Interrompre le combat. Sans cela, un ennemi continuerait son tour contre un
///    cadavre, et TurnManager attendrait la fin d un tour qui ne viendra plus — le
///    bug du chantier ⑥ 6i, dans l autre sens.
///
/// 2. Verrouiller les commandes. APRES l interruption du combat, et c est important :
///    TurnManager, en revenant a Inactive, DEVERROUILLE le heros. Verrouiller avant
///    serait annule dans la seconde.
///
/// 3. Jouer la chute jusqu au bout, en temps reel, sans rien precipiter.
///
/// 4. Alors, et alors seulement, le game over.
///
/// ─── POURQUOI UNE SEQUENCE ET PAS TROIS APPELS DANS PlayerStats ───
///
/// Parce qu elle va grandir. Le rideau, les cranes, le titre, plus tard un PNJ qui
/// parle et peut-etre une partie jouable : tout cela s inscrit ici, dans l ordre,
/// sans jamais retoucher au calcul des degats. PlayerStats dit que le heros est
/// mort ; il n a pas a savoir ce que le jeu en fait.
/// </summary>
public class DeathSequence : MonoBehaviour
{
    private static DeathSequence _host;

    /// <summary>
    /// Rien ne porte « la mort du heros » en scene : l hote est donc cree a
    /// l execution, comme EnemyStateSaver et ZoneStateSaver, et pour la meme raison —
    /// il doit etre a l ecoute avant que l evenement n arrive.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureHost()
    {
        if (_host != null) return;
        var go = new GameObject("DeathSequence");
        _host = go.AddComponent<DeathSequence>();
    }

    /// <summary>
    /// Duree maximale accordee a la chute. Un filet, pas un reglage : si une
    /// animation mal branchee ne se terminait jamais, le joueur resterait devant un
    /// ecran qui ne fait rien. Au-dela, on passe au game over en le disant.
    /// </summary>
    private const float MaxDeathSeconds = 10f;

    private bool _running;

    private void OnEnable()
    {
        EventBus.Subscribe<OnPlayerDied>(OnDied);
        EventBus.Subscribe<OnRunStarted>(OnRunStarted);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<OnPlayerDied>(OnDied);
        EventBus.Unsubscribe<OnRunStarted>(OnRunStarted);
    }

    private void OnRunStarted(OnRunStarted e)
    {
        // Nouvelle partie : on oublie qu on est mort. Sans cela, la sequence
        // refuserait de rejouer apres un « Continuer ».
        _running = false;
        StopAllCoroutines();
    }

    private void OnDied(OnPlayerDied e)
    {
        // Deux sources de degats dans la meme image tueraient deux fois. La premiere
        // mort est la seule qui compte.
        if (_running) return;
        _running = true;
        StartCoroutine(Run());
    }

    private IEnumerator Run()
    {
        // 1. Le combat s arrete. Il deverrouille le heros au passage — d ou l ordre.
        TurnManager.Instance?.AbortCombat("mort du heros");

        // 2. Les commandes se ferment. C est IsUILocked que l entree consulte
        //    (HeroState.IsBlocked), pas la phase : c est donc lui qu il faut poser.
        //    La phase passera a Dead dans la chute elle-meme.
        var hs = HeroState.Instance;
        if (hs != null) hs.IsUILocked = true;

        // 3. La chute, jusqu au bout.
        var hc = HeroCombat.Instance;
        if (hc != null)
        {
            hc.PlayDeath();

            float waited = 0f;
            while (hc.IsPlayingDeath && waited < MaxDeathSeconds)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            if (hc.IsPlayingDeath)
                Debug.LogWarning($"[Mort] La chute dure plus de {MaxDeathSeconds} s : " +
                                 $"on passe au game over sans l attendre. Les sprites de " +
                                 $"mort sont-ils bien renseignes sur HeroCombat ?");
        }

        Debug.Log("[Mort] Chute terminee — game over.");

        // 4. Et maintenant le game over, qui gele le temps. Tout ce qui precede s est
        //    donc deroule a vitesse normale, ce qui etait tout l objet de la 6k1.
        GameManager.Instance?.TriggerGameOver();
    }
}
