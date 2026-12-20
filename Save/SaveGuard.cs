using UnityEngine;

/// <summary>
/// SaveGuard — quand peut-on sauvegarder, et comment on repart propre.
///
/// ─── POURQUOI CE FICHIER EXISTE ───
///
/// Le chantier ⑥ a construit une sauvegarde fidele : grille, grotte, brouillard,
/// inventaire, equipement, ennemis, objets au sol, zone, position. Tout cela, ce
/// sont des DONNEES, et elles se relisent sans peine.
///
/// Ce qui ne se relit pas, ce sont les MACHINES A ETATS qui pilotent les
/// interactions. TurnManager porte son etat de tour — Inactive, HeroTurn, EnemyTurn —
/// plus _enemyTurnRunning et _ignoreNextHeroAction. HeroCombat porte son arme
/// degainee, son ennemi courant, son animation en cours. HeroState porte sa phase et
/// ses verrous. Aucune de ces choses n a jamais ete sauvegardee, et le chargement ne
/// les remettait pas a plat.
///
/// Sauvegarder au moment ou un ennemi attaque, puis charger, laissait donc le jeu
/// attendre la fin d un tour d ennemi qui ne viendrait jamais — cet ennemi ayant ete
/// detruit et recree par la reconciliation de la grille. De la suivaient, dans
/// l ordre : l endurance consommee a chaque pas parce que le mode combat etait
/// actif, la perception muette parce que la machine etait coincee entre deux etats,
/// l arme bloquee en main parce que le verrou de phase n etait jamais leve, et une
/// attaque qui deplacait le heros parce que la cible suivie n existait plus.
///
/// ─── LES DEUX ISSUES, ET CELLE QU ON A CHOISIE ───
///
/// On pouvait sauvegarder et restaurer ces machines a etats. C est fragile, et c est
/// a refaire pour chaque systeme que le jeu gagnera.
///
/// On peut aussi GARANTIR qu une sauvegarde n est jamais prise dans un etat sale, et
/// qu un chargement repart toujours d un etat propre. Alors il n y a plus rien a
/// restaurer : plus de combat en cours, plus d animation, plus de verrou. C est le
/// parti pris de ce fichier, et c est ce qui transforme la sauvegarde rapide
/// « n importe quand » en une sauvegarde de repos.
///
/// ─── POURQUOI LES DEUX MOITIES SONT ENSEMBLE ───
///
/// « Peut-on sauvegarder ? » et « comment repart-on propre ? » sont la meme
/// connaissance, prise par les deux bouts : la definition d un etat propre. Les
/// separer, c est se condamner a ce qu elles divergent. SaveSystem, lui, reste
/// generique — il ne connait que ce fichier.
/// </summary>
public static class SaveGuard
{
    // =========================================================================
    // Peut-on sauvegarder maintenant ?
    // =========================================================================

    /// <summary>
    /// L etat du jeu permet-il d enregistrer ? Si non, <paramref name="raison"/>
    /// porte une phrase montrable au joueur.
    ///
    /// Les refus sont ordonnes du plus general au plus precis, pour que la raison
    /// donnee soit celle qui parle le plus : « tu es en combat » vaut mieux que
    /// « une animation est en cours », meme si les deux sont vraies.
    ///
    /// Un systeme ABSENT ne bloque jamais. Un garde-fou qui empeche de sauvegarder
    /// parce qu il ne trouve pas le gestionnaire de tours serait pire que le mal :
    /// la sauvegarde doit echouer sur un etat sale, pas sur une scene incomplete.
    /// </summary>
    public static bool CanSaveNow(out string raison) => CanSaveNow(out raison, false);

    /// <summary>
    /// systemSnapshot : sauvegarde SYSTÈME (non déclenchée par le joueur), telle que
    /// la save initiale automatique au démarrage d'une aventure — prise APRÈS la
    /// génération de la grille mais AVANT le premier clic, donc alors que le héros
    /// n'est pas encore entré en jeu. Dans ce cas on saute le bloc « héros
    /// disponible » (HasAppeared / IsMoving / IsJumping / IsCalculating / IsUILocked)
    /// qui, légitimement, refuserait. On GARDE les vérifs essentielles : partie en
    /// cours, aucune transition de zone, aucun combat — toutes vraies au démarrage.
    /// </summary>
    public static bool CanSaveNow(out string raison, bool systemSnapshot)
    {
        // ─── La partie est-elle en cours ? ───
        var gm = GameManager.Instance;
        if (gm != null && !gm.IsPlaying)
        {
            raison = gm.CurrentState switch
            {
                GameState.MainMenu => "Aucune partie en cours.",
                GameState.Paused => "Le jeu est en pause.",
                GameState.GameOver => "La partie est terminee.",
                GameState.Victory => "La partie est terminee.",
                GameState.LevelTransition => "Changement de niveau en cours.",
                _ => "La partie n est pas en cours."
            };
            return false;
        }

        // ─── Une transition de zone en vol ───
        // Elle deplace le heros et change la grille active : sauvegarder au milieu
        // ecrirait un etat qui n appartient ni a la zone de depart ni a celle
        // d arrivee.
        var sl = SceneLoader.Instance;
        if (sl != null && sl.IsTransitioning)
        {
            raison = "Changement de zone en cours.";
            return false;
        }

        // ─── Le combat ───
        // C est LE refus qui compte : c est de la qu est venue toute la famille de
        // bugs. Un tour engage se finit, on ne l interrompt pas.
        var tm = TurnManager.Instance;
        if (tm != null && tm.IsActive)
        {
            raison = "Impossible de se reposer pendant un combat.";
            return false;
        }

        // ─── Le heros est-il disponible ? ───
        // Sauté pour une save SYSTÈME : au démarrage, le héros n'est pas encore
        // apparu (c'est précisément l'état « grille générée, avant premier clic »
        // qu'on veut capturer), donc ces vérifs refuseraient à tort.
        var hs = HeroState.Instance;
        if (!systemSnapshot && hs != null)
        {
            if (!hs.HasAppeared)
            {
                raison = "Le heros n est pas encore entre en jeu.";
                return false;
            }
            if (hs.IsMoving)
            {
                raison = "Attends la fin du deplacement.";
                return false;
            }
            if (hs.IsJumping)
            {
                raison = "Attends la fin du saut.";
                return false;
            }
            if (hs.IsCalculating)
            {
                raison = "Une revelation est en cours.";
                return false;
            }
            if (hs.IsUILocked)
            {
                raison = "Une action est en cours.";
                return false;
            }
        }

        // ─── Une animation de combat ───
        // Degainer, frapper, rengainer : court, mais le verrou de phase y vit.
        var hc = HeroCombat.Instance;
        if (hc != null && (hc.IsAnimating || hc.IsInCombat))
        {
            raison = "Une action de combat est en cours.";
            return false;
        }

        raison = null;
        return true;
    }

    /// <summary>Version courte, quand la raison n interesse pas l appelant.</summary>
    public static bool CanSaveNow() => CanSaveNow(out _);

    // =========================================================================
    // Repartir propre
    // =========================================================================

    /// <summary>
    /// Remet le jeu dans l etat ou une sauvegarde aurait pu etre prise, AVANT
    /// d appliquer les morceaux du fichier. Appele par SaveSystem.Load.
    ///
    /// ─── POURQUOI C EST NECESSAIRE MEME AVEC LE GARDE-FOU ───
    ///
    /// Le garde-fou garantit que le FICHIER decrit un etat propre. Il ne garantit
    /// rien sur l etat du jeu AU MOMENT DU CHARGEMENT : on charge depuis un menu,
    /// depuis un game over, ou — pendant le developpement — avec une touche, en
    /// pleine partie. C est le chargement qui doit faire le vide, pas la sauvegarde.
    ///
    /// ─── L ORDRE EST VOULU ───
    ///
    /// 1. TurnManager sort du combat : il libere le heros en entrant dans Inactive,
    ///    et surtout il arrete ses coroutines de tour, qui sinon continueraient a
    ///    attendre des ennemis qu on va detruire.
    ///
    /// 2. HeroState.ResetAll : il efface deplacement, calcul et verrous, remet la
    ///    machine de phase a zero, et cascade vers HeroCombat.ForceReset — qui
    ///    annule une fente en cours en restaurant la position, vide l ennemi
    ///    courant, RANGE l arme et repose le sprite de repos. C est la routine que
    ///    le projet utilise deja au debut d une partie : un chargement est un debut
    ///    de partie.
    ///
    ///    Elle laisse la phase a NotAppeared ; hero.position (rang 20) remet
    ///    HasAppeared a vrai, ce qui fait repasser la machine en Idle. L ordre des
    ///    rangs couvre donc le trou.
    ///
    /// 3. Les visuels de survol partent en dernier, parce qu ils ne dependent de
    ///    rien et que les etapes precedentes peuvent detruire des ennemis.
    /// </summary>
    public static void ApplyLoadCleanSlate(string origine)
    {
        TurnManager.Instance?.AbortCombat("chargement : " + origine);
        HeroState.Instance?.ResetAll();
        EnemyInstance.ResetAllHoverVisuals();

        // 6m-2d : un chargement n est pas une nouvelle partie et ne publie pas
        // OnRunStarted ; sans cela, DeathSequence resterait « deja en cours » apres un
        // « Continuer » et refuserait toute mort suivante (heros fige au coup fatal).
        DeathSequence.ResetForLoad();

        // 6k2 : sans cela, le limbe et les skulls resteraient poses sur la partie
        // reprise. Le REGISTRE des morts n est pas vide, lui : « Continuer » garde
        // la memoire des morts de la partie. Seule une nouvelle partie l oublie.
        GameOverCurtain.RetirerSiPresent("chargement : " + origine);

        Debug.Log($"[Save] Remise au propre avant chargement ({origine}) : combat " +
                  $"interrompu, heros deverrouille, arme rangee, survols effaces.");
    }
}
