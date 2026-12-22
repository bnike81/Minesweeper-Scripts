// Événement publié UNIQUEMENT à la fin d'une restauration de monde (« Continuer » /
// chargement d'une sauvegarde). Jamais en nouvelle partie.
//
// Rôle : réinitialiser l'état persistant des générateurs de biome (côte, montagne) que
// seul OnRunStarted remettait à zéro — or OnRunStarted ne se déclenche PAS au « Continuer »
// (pas de rechargement de scène). Après ce reset, la régénération normale (via
// OnGridExtended, à la montée) reprend en sync avec la plage et les distances, sans
// toucher au chemin de génération d'une partie fraîche.
//
// NOTE : volontairement dans SON PROPRE fichier (et non dans EventBus.cs) pour éviter
// toute confusion avec le EventBus.cs du package Unity Visual Scripting. C'est un simple
// struct d'événement du namespace global, exactement comme les autres OnXxx.
public struct OnWorldRestored { }
