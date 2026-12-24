using UnityEngine;
using UnityEngine.InputSystem;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// HeroJump - Saut vers case non decouverte.
/// Appele par HeroController.ApproachAndJump apres approche.
/// Accepte dist 1 a maxJumpDistance depuis la position du heros.
/// Arc parabolique : envol frame 2, atterrissage frame 6.
/// </summary>
public class HeroJump : MonoBehaviour
{
    public static HeroJump Instance { get; private set; }

    [Header("=== Sprites Saut Face Droite (7 frames) ===")]
    [SerializeField] private Sprite[] _jumpFrontRight = new Sprite[7];
    [Header("=== Sprites Saut Face Gauche ===")]
    [SerializeField] private Sprite[] _jumpFrontLeft = new Sprite[7];
    [Header("=== Sprites Saut Dos Droite ===")]
    [SerializeField] private Sprite[] _jumpBackRight = new Sprite[7];
    [Header("=== Sprites Saut Dos Gauche ===")]
    [SerializeField] private Sprite[] _jumpBackLeft = new Sprite[7];
    [Header("=== Sprites Saut Lateral Droite ===")]
    [SerializeField] private Sprite[] _jumpSideRight = new Sprite[7];
    [Header("=== Sprites Saut Lateral Gauche ===")]
    [SerializeField] private Sprite[] _jumpSideLeft = new Sprite[7];

    [Header("=== Parametres ===")]
    [SerializeField, Range(1, 3)] private int _maxJumpDistance = 3;
    [SerializeField, Range(0.2f, 3f)] private float _jumpArcHeight = 1.2f;
    [SerializeField, Range(0.3f, 1.5f)] private float _jumpDuration = 0.65f;
    [SerializeField, Range(0.03f, 0.15f)] private float _frameTime = 0.07f;

    public bool IsJumping { get; private set; } = false;
    public int MaxJumpDistance => _maxJumpDistance;

    private HeroController _hero;
    private SpriteRenderer _heroSR;
    private float _cellStep = GridGeometry.CellStep;

    // -------------------------------------------------------------------------

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void Start()
    {
        _hero = HeroController.Instance;
        _heroSR = _hero?.GetComponent<SpriteRenderer>();
        _cellStep = ActiveGrid.Current?.CellStep ?? GridGeometry.CellStep;
    }

    private void OnEnable() { EventBus.Subscribe<OnGridGenerated>(OnGrid); }
    private void OnDisable() { EventBus.Unsubscribe<OnGridGenerated>(OnGrid); }
    private void OnGrid(OnGridGenerated e) { _cellStep = ActiveGrid.Current?.CellStep ?? _cellStep; }

    // -------------------------------------------------------------------------
    // API publique
    // -------------------------------------------------------------------------

    /// <summary>
    /// Lance le saut. Appelee apres que le heros soit arrive au launchpad.
    /// dist 1 = saut court, dist 2-3 = saut avec arc.
    /// </summary>
    public bool TryJump(Vector2Int from, Vector2Int target, IGridContext gm)
    {
        if (IsJumping) return false;

        var cell = gm.GetCell(target.x, target.y);
        // Cible interdite : révélée, ou MUR DUR (montagne, mer, mur/contour de
        // grotte, mur de bâtiment) — on ne peut jamais atterrir dessus ni franchir
        // ainsi. La grille décide ce qui est dur via IsHardWall : en grotte, le sol
        // caché sous le brouillard N'EST PAS dur, donc reste une cible de saut valide.
        if (cell == null || cell.IsRevealed || gm.IsHardWall(target.x, target.y)) return false;

        int dist = Mathf.Max(
            Mathf.Abs(target.x - from.x),
            Mathf.Abs(target.y - from.y));

        if (dist < 1 || dist > _maxJumpDistance)
        {
            EventBus.Publish(new OnNotification
            {
                Message = "Trop loin pour sauter ! (max " + _maxJumpDistance + " cases)",
                Type = NotificationType.Warning
            });
            return false;
        }

        // Interdire de survoler un obstacle (mur de grotte, eau, vide, montagne) :
        // on ne saute que par-dessus des cases cachées franchissables (arbres,
        // palmiers, roche cachée). Si un mur est sur la trajectoire, le héros
        // contournera (le launchpad est déjà choisi hors des cases bloquées).
        if (!IsJumpPathClear(from, target, gm))
        {
            EventBus.Publish(new OnNotification
            {
                Message = "Un mur bloque la trajectoire du saut !",
                Type = NotificationType.Warning
            });
            return false;
        }

        // Saut ISOLÉ (ex. saut de révélation) : la destination finale EST l'atterrissage.
        StartCoroutine(JumpRoutine(from, target, gm, decideDrawAtLanding: true));
        return true;
    }

    /// <summary>
    /// Saut automatique vers une case DEJA REVELEE de l autre cote d arbres.
    /// Utilise par HeroMover.NavigateLoop - pas de revelation, juste traversee.
    /// </summary>
    public bool TryJumpToRevealed(Vector2Int from, Vector2Int target, IGridContext gm)
    {
        if (IsJumping) return false;
        if (!CanJump(from, target, gm)) return false;
        // Navigation (chemin mixte) : la décision dégaine/rengaine se prend à la
        // DESTINATION FINALE du chemin (ExecuteMixedPath), pas entre deux sauts.
        StartCoroutine(JumpRoutine(from, target, gm, decideDrawAtLanding: false));
        return true;
    }

    /// <summary>
    /// Validation PURE d un saut, SANS l executer : cible non-obstacle (mur/eau/montagne/
    /// plateau verrouille), distance 1..MaxJumpDistance, et trajectoire degagee (survol de
    /// fog autorise, jamais un obstacle). Accepte une cible revelee OU non revelee.
    ///
    /// Source de verite PARTAGEE : l A* unifie (HeroJumpNavigator.JumpNeighbours) teste la
    /// faisabilite d un saut candidat avec exactement cette methode, pour ne jamais proposer
    /// un saut que TryJumpToRevealed refuserait ensuite (plus de « Saut refuse »).
    /// </summary>
    public bool CanJump(Vector2Int from, Vector2Int target, IGridContext gm)
    {
        var cell = gm.GetCell(target.x, target.y);
        if (cell == null) return false;
        // Mur dur = jamais une cible de saut (montagne/mer en surface, mur/contour
        // en grotte). Le sol caché de grotte, lui, n'est pas dur : saut autorisé.
        if (gm.IsHardWall(target.x, target.y)) return false;

        int dist = Mathf.Max(
            Mathf.Abs(target.x - from.x),
            Mathf.Abs(target.y - from.y));
        if (dist < 1 || dist > _maxJumpDistance) return false;

        return IsJumpPathClear(from, target, gm);
    }

    /// <summary>
    /// Vérifie que les cases STRICTEMENT entre le départ et l arrivée ne sont pas
    /// des obstacles (mur de grotte, eau, vide, montagne). On n autorise le survol
    /// que de cases cachées franchissables. Corrige le piège « sauter par-dessus un
    /// mur d une case d épaisseur » (arène ET grotte de l aventure).
    /// </summary>
    private bool IsJumpPathClear(Vector2Int from, Vector2Int target, IGridContext gm)
    {
        int dx = target.x - from.x, dy = target.y - from.y;
        int steps = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
        if (steps <= 1) return true; // adjacent : rien à survoler
        for (int i = 1; i < steps; i++)
        {
            int x = from.x + Mathf.RoundToInt((float)dx * i / steps);
            int y = from.y + Mathf.RoundToInt((float)dy * i / steps);
            var c = gm.GetCell(x, y);
            // Survol autorisé seulement des cases cachées franchissables : un MUR
            // DUR sur la trajectoire (montagne/mer en surface, mur/contour de grotte)
            // bloque le saut. En grotte, le sol caché n'est pas dur → survolable.
            if (c == null || gm.IsHardWall(x, y)) return false; // mur dur sur la trajectoire
        }
        return true;
    }

    /// <summary>
    /// Trouve le meilleur launchpad depuis hero vers target.
    /// Case revelee a dist 1-3 de target, la plus proche du heros.
    /// </summary>
    public Vector2Int? FindLaunchPad(Vector2Int hero, Vector2Int target, IGridContext gm)
    {
        Vector2Int? best = null;
        float bestScore = float.MaxValue;

        for (int maxD = 1; maxD <= _maxJumpDistance; maxD++)
            for (int dx = -maxD; dx <= maxD; dx++)
                for (int dy = -maxD; dy <= maxD; dy++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) != maxD) continue;

                    var c = new Vector2Int(target.x + dx, target.y + dy);
                    if (!InBounds(c, gm)) continue;

                    var cell = gm.GetCell(c.x, c.y);
                    if (cell == null || !cell.IsRevealed) continue;
                    // Exclure les murs (révélés mais non-sol) et cases bloquées
                    if (gm.IsBlocked(c.x, c.y)) continue;

                    float distFromHero = Mathf.Max(
                        Mathf.Abs(c.x - hero.x),
                        Mathf.Abs(c.y - hero.y));

                    // Score : priorite dist 1 de target, puis proximite heros
                    float score = maxD * 100f + distFromHero;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = c;
                    }
                }
        return best;
    }

    // -------------------------------------------------------------------------
    // Animation saut
    // -------------------------------------------------------------------------

    private IEnumerator JumpRoutine(Vector2Int from, Vector2Int landing, IGridContext gm, bool decideDrawAtLanding)
    {
        IsJumping = true;
        if (_hero != null) _hero.IsLocked = true;

        // ─── C1-c : en combat, RENGAINER avant de bondir (pas de saut arme en main) ───
        // Le déplacement jusqu'à la case de saut s'est fait épée en main (C1-b) ; ici,
        // arrivé à la case, on rengaine puis on bondit — que l'on soit encore en
        // confrontation ou non. Hors combat, rien à faire.
        var combatJ = HeroCombat.Instance;
        if (combatJ != null && combatJ.IsInCombat)
        {
            bool sheathed = false;
            combatJ.SheatheForJump(() => sheathed = true);
            float toS = 2f;
            while (!sheathed && toS > 0f) { toS -= Time.deltaTime; yield return null; }
        }

        // ─── v13 Jour 6 : transitionner vers Jumping ───
        var hs = HeroState.Instance;
        bool smOwned = false;
        if (hs != null)
        {
            smOwned = hs.TryTransition(HeroPhase.Jumping, "HeroJump.JumpRoutine start");
        }
        // ─── fin transition ───

        var sprites = GetJumpSprites(landing - from);
        Vector3 start = GridToWorld(from);
        Vector3 end = GridToWorld(landing);

        int frame = 0;
        bool revealed = false;
        float elapsed = 0f;

        while (elapsed < _jumpDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / _jumpDuration);

            int targetFrame = Mathf.Min((int)(t * 7f), 6);
            if (targetFrame != frame)
            {
                frame = targetFrame;
                if (sprites != null && frame < sprites.Length && sprites[frame] != null)
                    if (_heroSR != null) _heroSR.sprite = sprites[frame];
            }

            // Arc actif entre frame 2 et 6
            float arcT = Mathf.Clamp01(Mathf.InverseLerp(2f / 7f, 6f / 7f, t));
            float arcY = Mathf.Sin(arcT * Mathf.PI) * _jumpArcHeight;

            // Deplacement actif entre frame 1 et 6
            float moveT = Mathf.Clamp01(Mathf.InverseLerp(1f / 7f, 6f / 7f, t));
            var pos = Vector3.Lerp(start, end, moveT);
            pos.y += arcY;
            pos.z = -0.5f;

            if (_hero != null) _hero.transform.position = pos;

            // Reveler a l atterrissage seulement si case non encore revelee
            if (!revealed && frame >= 6)
            {
                revealed = true;
                var landCell = gm.GetCell(landing.x, landing.y);
                if (landCell != null && !landCell.IsRevealed)
                    gm.RevealCell(landing.x, landing.y);
                if (_hero != null) _hero.SetGridPosition(landing);
            }

            yield return null;
        }

        if (_hero != null) _hero.transform.position = end;
        if (!revealed)
        {
            var lc = gm.GetCell(landing.x, landing.y);
            if (lc != null && !lc.IsRevealed) gm.RevealCell(landing.x, landing.y);
        }
        if (_hero != null) _hero.SetGridPosition(landing);

        IsJumping = false;
        if (_hero != null)
        {
            _hero.IsLocked = false;
            _hero.RestoreIdleSprite();
        }

        // ─── v13 Jour 6 : retour a Idle (si on a bien transitionne et qu on est encore en Jumping) ───
        if (smOwned && hs != null && hs.SM != null
            && hs.SM.CurrentPhase == HeroPhase.Jumping)
        {
            hs.TryTransition(HeroPhase.Idle, "HeroJump.JumpRoutine end");
        }

        // ─── C1-c : à l'ATTERRISSAGE, redégainer SEULEMENT pour un saut ISOLÉ
        // (decideDrawAtLanding), SI encore en confrontation (indicateur != blanc) et que
        // l'épée est l'arme en main. En navigation multi-saut, la décision est reportée à
        // la destination finale du chemin (ExecuteMixedPath) → on reste rengainé entre les
        // sauts. Sinon, on reste rengainé. ───
        if (decideDrawAtLanding
            && combatJ != null
            && combatJ.CurrentWeapon == HeroWeapon.Sword
            && TurnManager.Instance != null
            && TurnManager.Instance.HeroPerceived)   // perçu à l'instant = en confrontation
        {
            bool drawn = false;
            combatJ.DrawForJump(() => drawn = true);
            float toD = 2f;
            while (!drawn && toD > 0f) { toD -= Time.deltaTime; yield return null; }
        }
    }

    /// <summary>
    /// Annule un saut EN COURS proprement. A appeler quand un teleport (entree/sortie
    /// de grotte ou de batiment) interrompt le heros : la coroutine de saut est alors
    /// coupee AVANT d atteindre sa fin, donc IsJumping resterait VRAI pour toujours —
    /// et comme HeroState.IsBlocked inclut IsJumping, CanMove resterait faux : le
    /// heros serait bloque, incapable de bouger, apres la transition (bug « entre en
    /// grotte via le saut sur le portail puis reste fige »). On refait donc ici ce que
    /// la fin de JumpRoutine aurait fait : couper la coroutine, lever IsJumping,
    /// deverrouiller le heros, remettre le sprite Idle et sortir la FSM de Jumping.
    /// </summary>
    public void CancelJump()
    {
        if (!IsJumping) return;

        StopAllCoroutines();
        IsJumping = false;

        if (_hero != null)
        {
            _hero.IsLocked = false;
            _hero.RestoreIdleSprite();
        }

        var hs = HeroState.Instance;
        if (hs != null && hs.SM != null && hs.SM.CurrentPhase == HeroPhase.Jumping)
            hs.TryTransition(HeroPhase.Idle, "HeroJump.CancelJump");
    }

    // -------------------------------------------------------------------------

    private Sprite[] GetJumpSprites(Vector2Int dir)
    {
        bool right = dir.x >= 0;
        if (Mathf.Abs(dir.x) > Mathf.Abs(dir.y))
            return right ? _jumpSideRight : _jumpSideLeft;
        if (dir.y > 0) return right ? _jumpBackRight : _jumpBackLeft;
        return right ? _jumpFrontRight : _jumpFrontLeft;
    }

    // Bornes demandées à la grille ACTIVE, et non plus supposées 0-basées.
    // IndoorTilemapGrid tire ses bornes du cellBounds de sa Tilemap, donc son
    // origine peut être négative : Width/Height n y sont que la taille, pas le
    // maximum. Pour la surface, la grotte et l arène, le résultat est identique.
    private bool InBounds(Vector2Int p, IGridContext gm)
        => gm != null && gm.IsInBounds(p.x, p.y);

    private Vector3 GridToWorld(Vector2Int p)
    {
        var grid = ActiveGrid.Current;
        if (grid != null) return grid.GridToWorld(p.x, p.y, -0.5f);
        return new Vector3(p.x * _cellStep, p.y * _cellStep, -0.5f);
    }
}
