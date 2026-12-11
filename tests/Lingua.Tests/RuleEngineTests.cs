using FluentAssertions;
using Xunit;
using static Lingua.Language;

namespace Lingua.Tests;

public class RuleEngineTests
{
	[Theory]
	[InlineData("ääää house house house", false)]
	[InlineData("ä ä house house", true)]
	[InlineData("ä house house", false)]
	public void SharedCharactersCountOncePerCharacterPerWord(string text, bool onlyGerman)
	{
		var detector = LanguageDetectorBuilder.FromLanguages(English, German).Build();
		HashSet<Language> languages = [English, German];
		var words = LanguageDetector.SplitTextIntoWords(text);
		Language[] expected = onlyGerman ? [German] : [English, German];

		detector.FilterLanguagesByRules(words, languages).Should().BeEquivalentTo(expected);
	}

	[Fact]
	public void DifferentCharactersInTheSameMappingEachContributeAVote()
	{
		var detector = LanguageDetectorBuilder.FromLanguages(English, Czech).Build();
		HashSet<Language> languages = [English, Czech];

		detector.FilterLanguagesByRules(["čš", "house", "house", "house"], languages)
			.Should().BeEquivalentTo([Czech]);
	}

	[Fact]
	public void SharedCharactersDoNotAddLanguagesOutsideTheCandidates()
	{
		var detector = LanguageDetectorBuilder.FromLanguages(English, German).Build();
		HashSet<Language> languages = [English, German];

		detector.FilterLanguagesByRules(["ñ", "ñ"], languages).Should().BeEquivalentTo(languages);
	}

	[Theory]
	[InlineData("groß", German)]
	[InlineData("łódź", Unknown)]
	[InlineData("house", Unknown)]
	public void UniqueCharactersRespectTheConfiguredLanguages(string word, Language expected)
	{
		var detector = LanguageDetectorBuilder.FromLanguages(English, German).Build();

		detector.DetectLanguageWithRules([word], [English, German]).Should().Be(expected);
	}

	[Fact]
	public void UniqueCharactersRespectTheCandidatesOfEachCall()
	{
		var detector = LanguageDetectorBuilder.FromLanguages(English, German).Build();

		detector.DetectLanguageWithRules(["groß"], [English]).Should().Be(Unknown);
		detector.DetectLanguageWithRules(["groß"], [English, German]).Should().Be(German);
		detector.DetectLanguageWithRules(["house"], [English, German]).Should().Be(Unknown);
	}
}
