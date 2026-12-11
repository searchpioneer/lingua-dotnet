using FluentAssertions;
using Lingua.Internal;
using Xunit;

namespace Lingua.Tests;

public class AlphabetTests
{
	[Theory]
	[InlineData("")]
	[InlineData("hello")]
	[InlineData("über")]
	[InlineData("сопротивление")]
	[InlineData("上海大学")]
	[InlineData("aб")]
	[InlineData("hello world")]
	[InlineData("123")]
	[InlineData("ab\u0301")]
	[InlineData("𐐀")]
	public void MatchingRequiresEveryUtf16CharacterToHaveTheAlphabetScript(string text)
	{
		foreach (var alphabet in AlphabetExtensions.Values)
		{
			var expected = text.All(ch => ch.GetScript() == alphabet.Script());
			alphabet.Matches(text).Should().Be(expected, "alphabet {0} must match every character", alphabet);
		}
	}
}
