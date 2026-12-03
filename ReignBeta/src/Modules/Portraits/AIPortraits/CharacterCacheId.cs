using System.IO;
using ReignBeta.Portraits.Integration;
using ReignBeta.Platform.Runtime;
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
		string id = Build(CacheDisplayName(hero), hero.CharacterObject.StringId);
		ReignCampaignPortraitClient.RememberHero(id, hero.StringId);
		return id;
	}

	public static string ForCharacter(CharacterObject character)
	{
		if (character == null)
		{
			return null;
		}
		string name = character.HeroObject != null
			? CacheDisplayName(character.HeroObject)
			: character.Name?.ToString();
		string id = Build(name, character.StringId);
		ReignCampaignPortraitClient.RememberHero(id, character.HeroObject?.StringId);
		return id;
	}

	private static string CacheDisplayName(Hero hero)
	{
		string tavernCacheName = ReignServices.TavernHouse?.GetPerson(hero)?.PortraitCacheName;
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
