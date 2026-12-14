using System.IO;
using Reign.Client.Portraits.Integration;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;

namespace AIPortraits;

public static class CharacterCacheId
{
	public static string ForHero(Hero hero)
	{
		if (hero?.CharacterObject == null)
		{
			return null;
		}
		return Bind(hero.CharacterObject, hero);
	}

	public static string ForCharacter(CharacterObject character)
	{
		if (character == null)
		{
			return null;
		}
		return Bind(character, character.HeroObject);
	}

	private static string Bind(CharacterObject character, Hero hero)
	{
		var tavernPerson = ReignServices.TavernHouse?.GetPerson(hero);
		string name = hero != null
			? CacheDisplayName(hero, tavernPerson?.PortraitCacheName)
			: character.Name?.ToString();
		string id = Build(name, character.StringId);
		string castId = tavernPerson == null ? null : ReignSharedPortraitProduct.AuthoredCastKey(tavernPerson.CastId,
			tavernPerson.Generation, tavernPerson.Initialized, tavernPerson.HeroId, hero?.StringId);
		ReignCampaignPortraitClient.RememberHero(id, hero?.StringId, castId);
		return id;
	}

	private static string CacheDisplayName(Hero hero, string tavernCacheName)
	{
		if (!string.IsNullOrEmpty(tavernCacheName)) return tavernCacheName;
		string name = hero?.Name?.ToString();
		string heroId = hero?.StringId ?? string.Empty;
		string clanId = hero?.Clan?.StringId ?? string.Empty;
		string clanName = hero?.Clan?.Name?.ToString();
		if (heroId.StartsWith("reign_court_")
			&& clanId.StartsWith("reign_house_")
			&& !string.IsNullOrWhiteSpace(name)
			&& !string.IsNullOrWhiteSpace(clanName)
			&& !name.EndsWith(" " + clanName, System.StringComparison.OrdinalIgnoreCase))
		{
			return name + " " + clanName;
		}
		return name;
	}

	private static string Build(string name, string stringId)
	{
		if (string.IsNullOrEmpty(stringId))
		{
			return null;
		}
		return Sanitize(name ?? "Unknown") + " (" + Sanitize(stringId) + ")";
	}

	public static string Fallback(string anyKey)
	{
		return "Unknown_" + Sanitize(anyKey ?? "portrait");
	}

	public static string Sanitize(string s)
	{
		if (string.IsNullOrEmpty(s))
		{
			return "Unknown";
		}
		char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
		foreach (char c in invalidFileNameChars)
		{
			s = s.Replace(c.ToString(), "");
		}
		return s.Replace(' ', '_');
	}
}
