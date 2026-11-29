/// <summary>
/// IHeroTrap - piege capable d'attraper le HEROS (debattement au clic).
/// Implemente par TrapInstance (piege ennemi) ET WolfTrapEffect (piege deposable retourne
/// contre le heros). Permet a HeroController de gerer les deux via la meme boucle _activeTrap.
/// </summary>
public interface IHeroTrap
{
    /// <summary>Le piege est-il encore arme (capable d'attraper le heros) ?</summary>
    bool IsArmedForHero { get; }

    /// <summary>Le heros arrive sur la case. Retourne true si le piege le BLOQUE.</summary>
    bool OnHeroStepOn();

    /// <summary>Un clic de debattement. Retourne true si le heros est ENCORE bloque.</summary>
    bool OnHeroStruggle();
}