using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// EventBus - Systeme d'evenements central.
/// </summary>
public static class EventBus
{
    private static readonly Dictionary<Type, List<Delegate>> _handlers = new();

    public static void Subscribe<T>(Action<T> handler)
    {
        var type = typeof(T);
        if (!_handlers.ContainsKey(type)) _handlers[type] = new List<Delegate>();
        _handlers[type].Add(handler);
    }

    public static void Unsubscribe<T>(Action<T> handler)
    {
        var type = typeof(T);
        if (_handlers.ContainsKey(type)) _handlers[type].Remove(handler);
    }

    public static void Clear()
    {
        _handlers.Clear();
    }

    public static void Publish<T>(T evt)
    {
        var type = typeof(T);
        if (!_handlers.TryGetValue(type, out var list) || list.Count == 0) return;

        // ToArray() pour snapshot — évite les problèmes si un handler se désubscrit
        var snapshot = list.ToArray();
        foreach (var h in snapshot)
        {
            try { ((Action<T>)h)(evt); }
            catch (Exception e)
            {
                Debug.LogError("[EventBus] Erreur handler " + typeof(T).Name + ": " + e);
            }
        }
    }
}

// ---- Etat du jeu ------------------------------------------------------------
public struct OnRunStarted { }
public struct OnRunEnded { public bool Victory; }
public struct OnGameOver { public string Reason; }
public struct OnVictory { }

// Munitions (arc / javelot) — barre contextuelle
public struct OnAmmoChanged { public bool Visible; public int Count; public Sprite Icon; public bool Infinite; public bool HideCount; }
public struct OnAmmoEmpty { }
// Canal SEPARE pour les objets deposables (barre a cote de celle des armes, ne la remplace pas).
public struct OnDeployableAmmoChanged { public bool Visible; public int Count; public Sprite Icon; public bool Infinite; public bool HideCount; }
public struct OnDeployableAmmoEmpty { }
public struct OnFirstClick { public int X, Y; }
public struct OnGameStateChanged { public GameState OldState, NewState; }

// ---- Grille -----------------------------------------------------------------
public struct OnGridGenerated { public int Width, Height; }
public struct OnGridDataReady { public int Width, Height; }
public struct OnGridExtended { public int NewHeight, Level; }

// Monde recharge depuis une sauvegarde (bouton Continuer / chargement). Publie en
// FIN de SaveSystem.Load, une fois toutes les restaurations faites. Au chargement,
// aucun OnGridGenerated / OnRunStarted / OnGridExtended ne se declenche — c est tout
// l interet (pas de tempete d evenements) — donc RIEN ne se nettoie ni ne se
// reconstruit tout seul. Les systemes de decor (ferme/moutons, montagnes/HighGrid) et
// les vues de case s en servent pour se re-synchroniser sur l etat charge.
public struct OnWorldReloaded { public int Width, Height, Level; }
public struct OnCellRevealed { public int X, Y; public CellContent Content; }
public struct OnCellsRevealed
{
    public System.Collections.Generic.List<Cell> Cells;
    // true = publication récapitulative de fin de batch (liste complète).
    // Fog/Loot/WorldObject l'ignorent (déjà traité en batches).
    // Les archers ne traitent QUE celle-ci (une seule vérification par révélation).
    public bool IsSummary;
}
public struct OnCellFlagged { public int X, Y; public bool IsFlagged; }
public struct OnBossRevealed { public int X, Y; }
public struct OnItemCollected { public string ItemId; }

// ---- Joueur -----------------------------------------------------------------
// Damage : degats en COEURS entiers (legacy : pieges, projectiles, danger a la revelation).
// DamageHalfHearts : degats en DEMI-COEURS (0.5 HP = 1). Prioritaire si > 0, sinon on
// retombe sur Damage*2. Permet aux ennemis (chauve-souris volante, etc.) d infliger 0.5.
public struct OnPlayerDamaged { public int Damage, CurrentHP, MaxHP, DamageHalfHearts; }
public struct OnPlayerHealed { public int Amount, CurrentHP, MaxHP; }
public struct OnPlayerDied { }
public struct OnXPGained { public int Amount; public int TotalXP; }
public struct OnLevelUp { public int OldLevel, NewLevel; }
public struct OnHUDRefreshRequest { }
public struct OnHeroActionPerformed { }

// ---- Notifications ----------------------------------------------------------
public struct OnNotification { public string Message; public NotificationType Type; }

// ---- Inventaire -------------------------------------------------------------
public struct OnInventoryChanged { }
public struct OnGoldChanged { public int Amount, Total; }
public struct OnItemPickedUp { public ItemID ItemID; public int Quantity; public Vector3 WorldPos; }

// ---- Equipement -------------------------------------------------------------
public struct OnEquipmentChanged { }

// ---- Tour par tour ----------------------------------------------------------
public enum TurnState { Inactive, HeroTurn, EnemyTurn }
/// <summary>Le heros a termine son action (deplacement, attaque, revelation).</summary>
public struct OnHeroActionComplete { }
/// <summary>Tous les ennemis actifs ont joue leur tour.</summary>
public struct OnEnemyTurnComplete { }
/// <summary>Le TurnManager change d etat.</summary>
public struct OnTurnStateChanged { public TurnState OldState, NewState; }
/// <summary>L endurance du heros a change.</summary>
public struct OnStaminaChanged { public int Current, Max; }

// ---- Statuts (chantier ③) ---------------------------------------------------
/// <summary>
/// Un statut vient d etre applique, renouvele, decompte ou retire sur une
/// creature. Applied = false signifie retire ou expire.
///
/// Publie par StatusHolder a chaque changement, pour que l interface puisse
/// afficher les icones de statut plus tard sans qu on ait a y revenir. Personne
/// ne le consomme en sous-etape 3a, et c est voulu.
/// </summary>
public struct OnStatusChanged
{
    public GameObject Target;
    public string Id;
    public bool Applied;
    public int RemainingTurns;
}

// Publie avant placement dangers lors d'une extension de grille
public struct OnGridExtending { public int OldHeight, NewHeight, Level, Width; }
