using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Lingua.Internal;
using static Lingua.Language;

namespace Lingua;

/// <summary>
/// Detects language of a given input text and computes confidence values for every language considered possible
/// for the given input text.
/// </summary>
public sealed partial class LanguageDetector
{
	private const int HighAccuracyModeMaxTextLength = 120;

	[GeneratedRegex("^[^\\p{L}]+$")]
	private static partial Regex NoLetter();

	private static readonly Dictionary<string, HashSet<Language>> CharsToLanguagesMapping = new()
	{
		["Ãã"] = [Portuguese, Vietnamese],
		["ĄąĘę"] = [Lithuanian, Polish],
		["Żż"] = [Polish, Romanian],
		["Îî"] = [French, Romanian],
		["Ññ"] = [Basque, Spanish],
		["ŇňŤť"] = [Czech, Slovak],
		["Ăă"] = [Romanian, Vietnamese],
		["İıĞğ"] = [Azerbaijani, Turkish],
		["ЈјЉљЊњ"] = [Macedonian, Serbian],
		["ẸẹỌọ"] = [Vietnamese, Yoruba],
		["ÐðÞþ"] = [Icelandic, Turkish],
		["Ûû"] = [French, Hungarian],
		["Ōō"] = [Maori, Yoruba],
		["ӨөҮү"] = [Kazakh, Mongolian],
		["ĀāĒēĪī"] = [Latvian, Maori, Yoruba],
		["Şş"] = [Azerbaijani, Romanian, Turkish],
		["Ďď"] = [Czech, Romanian, Slovak],
		["Ćć"] = [Bosnian, Croatian, Polish],
		["Đđ"] = [Bosnian, Croatian, Vietnamese],
		["Іі"] = [Belarusian, Kazakh, Ukrainian],
		["Ìì"] = [Italian, Vietnamese, Yoruba],
		["Øø"] = [Bokmal, Danish, Nynorsk],
		["Ūū"] = [Latvian, Lithuanian, Maori, Yoruba],
		["Ëë"] = [Afrikaans, Albanian, Dutch, French],
		["ÈèÙù"] = [French, Italian, Vietnamese, Yoruba],
		["Êê"] = [Afrikaans, French, Portuguese, Vietnamese],
		["Õõ"] = [Estonian, Hungarian, Portuguese, Vietnamese],
		["Ôô"] = [French, Portuguese, Slovak, Vietnamese],
		["ЁёЫыЭэ"] = [Belarusian, Kazakh, Mongolian, Russian],
		["ЩщЪъ"] = [Bulgarian, Kazakh, Mongolian, Russian],
		["Òò"] = [Catalan, Italian, Vietnamese, Yoruba],
		["Ææ"] = [Bokmal, Danish, Icelandic, Nynorsk],
		["Åå"] = [Bokmal, Danish, Nynorsk, Swedish],
		["Ýý"] = [Czech, Icelandic, Slovak, Turkish, Vietnamese],
		["Ää"] = [Estonian, Finnish, German, Slovak, Swedish],
		["Àà"] = [Catalan, French, Italian, Portuguese, Vietnamese],
		["Ââ"] = [French, Portuguese, Romanian, Turkish, Vietnamese],
		["Üü"] = [Azerbaijani, Catalan, Estonian, German, Hungarian, Spanish, Turkish],
		["ČčŠšŽž"] = [Bosnian, Czech, Croatian, Latvian, Lithuanian, Slovak, Slovene],
		["Çç"] = [Albanian, Azerbaijani, Basque, Catalan, French, Portuguese, Turkish],
		["Öö"] = [Azerbaijani, Estonian, Finnish, German, Hungarian, Icelandic, Swedish, Turkish],
		["Óó"] = [Catalan, Hungarian, Icelandic, Irish, Polish, Portuguese, Slovak, Spanish, Vietnamese, Yoruba],
		["ÁáÍíÚú"] = [Catalan, Czech, Icelandic, Irish, Hungarian, Portuguese, Slovak, Spanish, Vietnamese, Yoruba],
		["Éé"] = [Catalan, Czech, French, Hungarian, Icelandic, Irish, Italian, Portuguese, Slovak, Spanish, Vietnamese, Yoruba],
	};

	internal static readonly ConcurrentDictionary<Language, Lazy<FrozenDictionary<string, double>>> UnigramLanguageModels = new();
	internal static readonly ConcurrentDictionary<Language, Lazy<FrozenDictionary<string, double>>> BigramLanguageModels = new();
	internal static readonly ConcurrentDictionary<Language, Lazy<FrozenDictionary<string, double>>> TrigramLanguageModels = new();
	internal static readonly ConcurrentDictionary<Language, Lazy<FrozenDictionary<string, double>>> QuadrigramLanguageModels = new();
	internal static readonly ConcurrentDictionary<Language, Lazy<FrozenDictionary<string, double>>> FivegramLanguageModels = new();

	private readonly HashSet<Language> _languages;
	private readonly double _minimumRelativeDistance;
	private readonly bool _isLowAccuracyModeEnabled;
	private readonly Dictionary<Alphabet, Language> _oneLanguageAlphabets;
	private readonly (Language Language, string Characters)[] _languagesWithUniqueCharacters;
	private readonly string _languageModelsDirectory;

	private static readonly int[] LowAccuracyRange = [3];
	private static readonly int[] HighAccuracyRange = [1, 2, 3, 4, 5];
	private static readonly Lazy<FrozenDictionary<string, double>> Empty = new(() =>
		Enumerable.Empty<KeyValuePair<string, double>>().ToFrozenDictionary());

	internal LanguageDetector(
		HashSet<Language> languages,
		double minimumRelativeDistance = 0,
		bool isEveryLanguageModelPreloaded = false,
		bool isLowAccuracyModeEnabled = false,
		string? languageModelsDirectory = null)
	{
		_languages = languages;
		_minimumRelativeDistance = minimumRelativeDistance;
		_isLowAccuracyModeEnabled = isLowAccuracyModeEnabled;
		_oneLanguageAlphabets = AlphabetExtensions.AllSupportingExactlyOneLanguage()
			.Where(a => languages.Contains(a.Value)).ToDictionary();
		_languagesWithUniqueCharacters = languages
			.Where(l => !string.IsNullOrWhiteSpace(l.UniqueCharacters()))
			.Select(l => (l, l.UniqueCharacters()!))
			.ToArray();
		_languageModelsDirectory = languageModelsDirectory ?? Path.Combine(AppContext.BaseDirectory, "Lingua", "LanguageModels");

		if (isEveryLanguageModelPreloaded)
			PreloadLanguageModels();
	}

	/// <summary>
	/// Gets the set of languages that can be detected.
	/// </summary>
	public IReadOnlySet<Language> Languages => _languages;

	/// <summary>
	/// Detects the language of the given input text.
	/// </summary>
	/// <param name="text">The input text to detect the language for.</param>
	/// <returns>The identified language or <see cref="Language.Unknown"/></returns>
	public Language DetectLanguageOf(string text) => DetectLanguageFromLanguages(text, _languages) ?? Unknown;

	/// <summary>
	/// Attempts to detect multiple languages in mixed-language text.
	/// <para />
	/// This feature is experimental and under continuous development.
	/// <para />
	/// A list of <see cref="DetectionResult"/> is returned containing an entry for each contiguous
	/// single-language text section as identified by the library. Each entry consists of the identified
	/// language and a range. The range denotes the substring that has been identified as a contiguous
	/// single-language text section, and can be used to slice the input text directly.
	/// </summary>
	/// <param name="text">The input text to detect multiple languages for.</param>
	/// <returns>The list of detection results, in the order in which the sections appear in the text.</returns>
	public IReadOnlyList<DetectionResult> DetectMultipleLanguagesOf(string text)
	{
		if (text.Length == 0)
			return [];

		var tokensWithoutWhitespace = Tokenizer.FindTokensWithoutWhitespace(text);
		if (tokensWithoutWhitespace.Count == 0)
			return [];

		var results = new List<DetectionResult>();
		var languages = new HashSet<Language>();

		var languageOfWholeText = DetectLanguageOf(text);
		if (languageOfWholeText != Unknown)
			languages.Add(languageOfWholeText);

		foreach (var tokenRange in tokensWithoutWhitespace)
		{
			if (tokenRange.End.Value - tokenRange.Start.Value < 5)
				continue;

			var languageOfWord = DetectLanguageOf(text[tokenRange]);
			if (languageOfWord != Unknown)
				languages.Add(languageOfWord);
		}

		if (languages.Count == 1)
		{
			results.Add(new DetectionResult(0..text.Length, tokensWithoutWhitespace.Count, languages.Single()));
			return results;
		}

		var currentStartIndex = 0;
		var currentEndIndex = 0;
		var wordCount = 0;
		Language? currentLanguage = null;

		var tokenMatches = Tokenizer.FindTokensWithOptionalWhitespace(text);
		var lastIndex = tokenMatches.Count - 1;

		for (var i = 0; i < tokenMatches.Count; i++)
		{
			var tokenMatch = tokenMatches[i];
			var word = text[tokenMatch];
			var language = DetectLanguageFromLanguages(word, languages);

			if (i == 0 || (currentLanguage == null && language != null))
				currentLanguage = language;

			if (language != null && currentLanguage != null && language != currentLanguage)
			{
				results.Add(new DetectionResult(currentStartIndex..currentEndIndex, wordCount, currentLanguage.Value));
				currentStartIndex = currentEndIndex;
				currentLanguage = language;
				wordCount = 0;
			}

			currentEndIndex = tokenMatch.End.Value;
			wordCount++;

			if (i == lastIndex && currentLanguage != null)
				results.Add(new DetectionResult(currentStartIndex..text.Length, wordCount, currentLanguage.Value));
		}

		if (results.Count > 1)
		{
			var mergeableResultIndices = new List<int>();
			for (var i = 0; i < results.Count; i++)
			{
				if (results[i].WordCount == 1)
					mergeableResultIndices.Add(i);
			}

			MergeAdjacentResults(results, mergeableResultIndices);

			if (results.Count > 1)
			{
				mergeableResultIndices.Clear();
				for (var i = 0; i < results.Count - 1; i++)
				{
					if (results[i].Language == results[i + 1].Language)
						mergeableResultIndices.Add(i + 1);
				}

				MergeAdjacentResults(results, mergeableResultIndices);
			}
		}

		return results;
	}

	/// <summary>
	/// Computes confidence values for each language supported by this detector for the given
	/// input text. These values denote how likely it is that the given text has been written
	/// in any of the languages supported by this detector.
	/// <para />
	/// The <see cref="IReadOnlyDictionary{TKey,TValue}"/> returned by this method contains all languages supported by
	/// this detector, together with their confidence values. The entries are sorted by confidence value descending.
	/// Each confidence value is a probability between 0.0 and 1.0. The probabilities of all languages will
	/// sum to 1.0. If the language is unambiguously identified by the rule engine, the value
	/// 1.0 will always be returned for this language. The other languages will receive a value
	/// of 0.0.
	/// </summary>
	/// <param name="text">The input text to detect the language for.</param>
	/// <returns>A dictionary of all possible languages, sorted by their confidence value in descending order.</returns>
	public IReadOnlyDictionary<Language, double> ComputeLanguageConfidenceValues(string text) =>
		ComputeLanguageConfidenceValues(text, _languages);

	private Language? DetectLanguageFromLanguages(string text, HashSet<Language> languages)
	{
		var confidenceValues = ComputeLanguageConfidenceValues(text, languages);
		if (confidenceValues.Count == 0)
			return null;

		var mostLikelyLanguage = confidenceValues.First().Key;
		if (confidenceValues.Count == 1)
			return mostLikelyLanguage;

		var mostLikelyLanguageProbability = confidenceValues[mostLikelyLanguage];
		var secondMostLikelyLanguageProbability = confidenceValues.ElementAt(1).Value;

		return mostLikelyLanguageProbability.Equals(secondMostLikelyLanguageProbability)
			? null
			: mostLikelyLanguageProbability - secondMostLikelyLanguageProbability < _minimumRelativeDistance
				? null
				: mostLikelyLanguage;
	}

	private IReadOnlyDictionary<Language, double> ComputeLanguageConfidenceValues(string text, HashSet<Language> languages)
	{
		var values = new Dictionary<Language, double>(languages.Count);
		foreach (var language in languages)
			values[language] = 0;

		var cleanedUpText = CleanUpInputText(text);
		if (cleanedUpText.Length == 0 || NoLetter().IsMatch(cleanedUpText))
			return values;

		var words = SplitTextIntoWords(cleanedUpText);
		var languageDetectedByRules = DetectLanguageWithRules(words, languages);

		if (languageDetectedByRules != Unknown)
		{
			values[languageDetectedByRules] = 1;
			return values.OrderByDescending(p => p.Value).ToOrderedDictionary();
		}

		var filteredLanguages = FilterLanguagesByRules(words, languages);
		if (filteredLanguages.Count == 1)
		{
			var filteredLanguage = filteredLanguages.Single();
			values[filteredLanguage] = 1.0;
			return values.OrderByDescending(p => p.Value).ToOrderedDictionary();
		}

		if (_isLowAccuracyModeEnabled && cleanedUpText.Length < 3)
			return values;

		var ngramSizeRange = (cleanedUpText.Length >= HighAccuracyModeMaxTextLength || _isLowAccuracyModeEnabled
			? LowAccuracyRange
			: HighAccuracyRange)
			.Where(r => cleanedUpText.Length >= r)
			.ToArray();

		var allProbabilities = new Dictionary<Language, double>[ngramSizeRange.Length];
		var unigramCounts = new Dictionary<Language, int>();
		var startValue = ngramSizeRange[0];

		Parallel.ForEach(ngramSizeRange, i =>
		{
			var testDataModel = TestLanguageModel.FromText(cleanedUpText, i);
			var probabilities = ComputeLanguageProbabilities(testDataModel, filteredLanguages, _languageModelsDirectory);
			if (i == 1)
			{
				var unigramFilteredLanguages = languages.Count > 0
					? filteredLanguages.Where(f => languages.Contains(f)).ToHashSet()
					: filteredLanguages;
				unigramCounts = CountUnigrams(testDataModel, unigramFilteredLanguages, _languageModelsDirectory);
			}
			allProbabilities[i - startValue] = probabilities;
		});

		var summedUpProbabilities = SumUpProbabilities(allProbabilities, unigramCounts, filteredLanguages);
		return summedUpProbabilities.Count == 0
			? values.OrderByDescending(c => c.Value).ToOrderedDictionary()
			: ComputeConfidenceValues(values, allProbabilities, summedUpProbabilities);
	}

	/// <summary>
	/// Unloads all language models loaded by this <see cref="LanguageDetector"/> instance
	/// and frees associated resources.
	/// <para />
	/// This will be useful if the library is used within a web application inside
	/// an application server. By calling this method prior to undeploying the
	/// web application, the language models are removed and memory is freed.
	/// </summary>
	public void UnloadLanguageModels()
	{
		foreach (var language in _languages)
		{
			TrigramLanguageModels.TryRemove(language, out _);
			if (!_isLowAccuracyModeEnabled)
			{
				UnigramLanguageModels.TryRemove(language, out _);
				BigramLanguageModels.TryRemove(language, out _);
				QuadrigramLanguageModels.TryRemove(language, out _);
				FivegramLanguageModels.TryRemove(language, out _);
			}
		}
	}

	private IReadOnlyDictionary<Language, double> ComputeConfidenceValues(
		Dictionary<Language, double> values,
		Dictionary<Language, double>[] allProbabilities,
		Dictionary<Language, double> summedUpProbabilities)
	{
		var denominator = summedUpProbabilities.Values.Sum();

		// If the denominator is still zero, the exponent of the summed
		// log probabilities is too large to be computed for very long input strings.
		// So we simply set the probability of the most likely language to 1.0 and
		// leave the other languages at 0.0.
		if (denominator == 0)
		{
			var probabilityMap = allProbabilities[0];
			var mostLikelyLanguage = probabilityMap.MaxBy(p => p.Value).Key;
			UpdateConfidenceValues(values, mostLikelyLanguage, 1.0);
		}
		else
		{
			foreach (var (language, probability) in summedUpProbabilities)
			{
				// apply softmax function
				UpdateConfidenceValues(values, language, probability / denominator);
			}
		}

		return values.OrderByDescending(p => p.Value).ToOrderedDictionary();
	}

	/// <summary>
	/// Assigns <paramref name="probability"/> to <paramref name="language"/> if, and only if, it is already
	/// present in <paramref name="values"/>. A language that is absent is not added.
	/// </summary>
	private static void UpdateConfidenceValues(Dictionary<Language, double> values, Language language, double probability)
	{
		ref var value = ref CollectionsMarshal.GetValueRefOrNullRef(values, language);
		if (!Unsafe.IsNullRef(ref value))
			value = probability;
	}

	private static void MergeAdjacentResults(List<DetectionResult> results, List<int> mergeableResultIndices)
	{
		mergeableResultIndices.Sort();
		mergeableResultIndices.Reverse();

		foreach (var i in mergeableResultIndices)
		{
			if (i == 0)
			{
				results[i + 1] = new DetectionResult(
					results[i].Range.Start..results[i + 1].Range.End,
					results[i].WordCount + results[i + 1].WordCount,
					results[i + 1].Language);
			}
			else
			{
				results[i - 1] = new DetectionResult(
					results[i - 1].Range.Start..results[i].Range.End,
					results[i - 1].WordCount + results[i].WordCount,
					results[i - 1].Language);
			}

			results.RemoveAt(i);

			if (results.Count == 1)
				break;
		}
	}

	private static Dictionary<Language, double> SumUpProbabilities(
		Dictionary<Language, double>[] probabilities,
		Dictionary<Language, int> unigramCounts,
		HashSet<Language> filteredLanguages)
	{
		var summedUpProbabilities = new Dictionary<Language, double>();
		foreach (var language in filteredLanguages)
		{
			var sum = 0d;
			foreach (var probability in probabilities)
			{
				probability.TryGetValue(language, out var value);
				sum += value;
			}

			if (unigramCounts.TryGetValue(language, out var count))
				sum /= count;

			if (sum != 0)
				summedUpProbabilities[language] = Math.Exp(sum);
		}

		return summedUpProbabilities;
	}

	private static Dictionary<Language, int> CountUnigrams(TestLanguageModel unigramLanguageModel, HashSet<Language> filteredLanguages, string languageModelDirectory)
	{
		var unigramCounts = new Dictionary<Language, int>();
		foreach (var language in filteredLanguages)
		{
			foreach (var unigram in unigramLanguageModel.Ngrams)
			{
				var probability = LookupNgramProbability(language, unigram.AsSpan(), languageModelDirectory);
				if (probability > 0)
					unigramCounts.IncrementCounter(language);
			}
		}

		return unigramCounts;
	}

	internal static Dictionary<Language, double> ComputeLanguageProbabilities(TestLanguageModel testModel, IReadOnlySet<Language> filteredLanguages, string languageModelDirectory)
	{
		var probabilities = new Dictionary<Language, double>();
		foreach (var language in filteredLanguages)
		{
			var sum = ComputeSumOfNgramProbabilities(language, testModel.Ngrams, languageModelDirectory);
			if (sum < 0)
				probabilities[language] = sum;
		}

		return probabilities;
	}

	internal static double ComputeSumOfNgramProbabilities(Language language, HashSet<Ngram> ngrams, string languageModelDirectory)
	{
		var sum = 0d;
		foreach (var ngram in ngrams)
		{
			foreach (var elem in ngram.LowerOrderNGrams())
			{
				var probability = LookupNgramProbability(language, elem, languageModelDirectory);
				if (probability > 0)
				{
					sum += Math.Log(probability);
					break;
				}
			}
		}

		return sum;
	}

	internal static double LookupNgramProbability(Language language, ReadOnlySpan<char> ngram, string languageModelDirectory)
	{
		var model = LoadLanguageModel(language, ngram.Length, languageModelDirectory);
#if NET9_0_OR_GREATER
		var lookup = model.GetAlternateLookup<ReadOnlySpan<char>>();
		return lookup.TryGetValue(ngram, out var result) ? result : 0;
#else
		// ReSharper disable once CanSimplifyDictionaryTryGetValueWithGetValueOrDefault - skip the null check
		return model.TryGetValue(ngram.ToString(), out var result) ? result : 0;
#endif
	}

	private static FrozenDictionary<string, double> LoadLanguageModel(Language language, int ngramLength, string languageModelDirectory)
	{
		var languageModels = ngramLength switch
		{
			5 => FivegramLanguageModels,
			4 => QuadrigramLanguageModels,
			3 => TrigramLanguageModels,
			2 => BigramLanguageModels,
			1 => UnigramLanguageModels,
			0 => throw new ArgumentException("Zerogram detected"),
			_ => throw new ArgumentException($"unsupported ngram length detected: ${ngramLength}")
		};

		return LoadLanguageModels(languageModels, language, ngramLength, languageModelDirectory);
	}

	private void PreloadLanguageModels()
	{
		var range = _isLowAccuracyModeEnabled
			? LowAccuracyRange
			: HighAccuracyRange;

		var languagesAndRange =
			_languages.SelectMany(language => range.Select(ngramLength => (language, ngramLength)));

		Parallel.ForEach(languagesAndRange, li =>
		{
			var (language, ngramLength) = li;
			switch (ngramLength)
			{
				case 1:
					LoadLanguageModels(UnigramLanguageModels, language, ngramLength, _languageModelsDirectory);
					break;
				case 2:
					LoadLanguageModels(BigramLanguageModels, language, ngramLength, _languageModelsDirectory);
					break;
				case 3:
					LoadLanguageModels(TrigramLanguageModels, language, ngramLength, _languageModelsDirectory);
					break;
				case 4:
					LoadLanguageModels(QuadrigramLanguageModels, language, ngramLength, _languageModelsDirectory);
					break;
				case 5:
					LoadLanguageModels(FivegramLanguageModels, language, ngramLength, _languageModelsDirectory);
					break;
			}
		});
	}

	private static FrozenDictionary<string, double> LoadLanguageModels(ConcurrentDictionary<Language, Lazy<FrozenDictionary<string, double>>> languageModels, Language language, int ngramLength, string languageModelDirectory) =>
		languageModels.GetOrAdd(language, static (l, arg) =>
			new Lazy<FrozenDictionary<string, double>>(() =>
				ReadLanguageModel(l, arg.ngramLength, arg.languageModelDirectory)), (ngramLength, languageModelDirectory)).Value;

	private static FrozenDictionary<string, double> ReadLanguageModel(Language language, int ngramLength, string languageModelDirectory)
	{
		var isoCode = language.IsoCode6391().ToString().ToLowerInvariant();
		var nGramName = Ngram.GetNameByLength(ngramLength);
		var file = Path.Combine(languageModelDirectory, isoCode, $"{nGramName}s.json.br");

		try
		{
			using var stream = File.OpenRead(file);
			using var brotliStream = new BrotliStream(stream, CompressionMode.Decompress);
			return LanguageModel.FromJson(brotliStream);
		}
		catch (FileNotFoundException)
		{
			// there may not be a model for a given ngram/language
			return Empty.Value;
		}
	}

	internal HashSet<Language> FilterLanguagesByRules(List<string> words, HashSet<Language> languages)
	{
		var detectedAlphabets = new Dictionary<Alphabet, int>();
		foreach (var word in words)
		{
			foreach (var alphabet in AlphabetExtensions.Values)
			{
				if (alphabet.Matches(word))
				{
					detectedAlphabets.IncrementCounter(alphabet, word.Length);
					break;
				}
			}
		}

		switch (detectedAlphabets.Count)
		{
			case 0:
				return languages;
			case > 1:
				{
					var distinctAlphabets = new HashSet<int>();
					foreach (var count in detectedAlphabets.Values)
						distinctAlphabets.Add(count);

					if (distinctAlphabets.Count == 1)
						return languages;

					break;
				}
		}

		var mostFrequentAlphabet = detectedAlphabets.MaxBy(a => a.Value).Key;
		var filteredLanguages = languages
			.Where(l => l.Alphabets().Contains(mostFrequentAlphabet))
			.ToHashSet();
		var languageCounts = new Dictionary<Language, int>();

		foreach (var (characters, mappedLanguages) in CharsToLanguagesMapping)
		{
			var charactersSpan = characters.AsSpan();
			var matchingCharacterCount = 0;

			foreach (var word in words)
			{
				var wordSpan = word.AsSpan();
				foreach (var ch in charactersSpan)
				{
					if (wordSpan.Contains(ch))
						matchingCharacterCount++;
				}
			}

			// Every relevant language receives the same votes for this mapping.
			// Count each character once per word, then apply the total without an intersection set.
			if (matchingCharacterCount == 0)
				continue;

			foreach (var language in mappedLanguages)
			{
				if (filteredLanguages.Contains(language))
					languageCounts.IncrementCounter(language, matchingCharacterCount);
			}
		}

		var halfWordCount = 0.5 * words.Count;
		var languagesSubset = languageCounts
			.Where(l => l.Value >= halfWordCount)
			.Select(l => l.Key)
			.ToHashSet();

		return languagesSubset.Count == 0 ? filteredLanguages : languagesSubset;
	}

	internal Language DetectLanguageWithRules(List<string> words, HashSet<Language> languages)
	{
		var totalLanguageCounts = new Dictionary<Language, int>();
		foreach (var word in words)
		{
			var wordLanguageCounts = new Dictionary<Language, int>();

			foreach (var ch in word)
			{
				var script = ch.GetScript();
				var isMatch = false;
				foreach (var (alphabet, language) in _oneLanguageAlphabets)
				{
					if (alphabet.Matches(script))
					{
						wordLanguageCounts.IncrementCounter(language);
						isMatch = true;
						break;
					}
				}

				if (!isMatch)
				{
					if (Alphabet.Han.Matches(script))
						wordLanguageCounts.IncrementCounter(Chinese);
					else if (IsJapaneseAlphabet(script))
						wordLanguageCounts.IncrementCounter(Japanese);
					else if (Alphabet.Latin.Matches(script) || Alphabet.Cyrillic.Matches(script) || Alphabet.Devanagari.Matches(script))
					{
						foreach (var (language, characters) in _languagesWithUniqueCharacters)
						{
							if (characters.Contains(ch))
								wordLanguageCounts.IncrementCounter(language);
						}
					}
				}
			}

			switch (wordLanguageCounts.Count)
			{
				case 0:
					totalLanguageCounts.IncrementCounter(Unknown);
					break;
				case 1:
					{
						var language = wordLanguageCounts.Single().Key;
						totalLanguageCounts.IncrementCounter(languages.Contains(language) ? language : Unknown);
						break;
					}
				default:
					{
						using var sortedWordLanguageCounts = wordLanguageCounts
							.OrderByDescending(a => a.Value)
							.GetEnumerator();

						sortedWordLanguageCounts.MoveNext();
						var (mostFrequentLanguage, firstCharCount) = sortedWordLanguageCounts.Current;
						sortedWordLanguageCounts.MoveNext();
						var (_, secondCharCount) = sortedWordLanguageCounts.Current;

						if (firstCharCount > secondCharCount && languages.Contains(mostFrequentLanguage))
							totalLanguageCounts.IncrementCounter(mostFrequentLanguage);
						else
							totalLanguageCounts.IncrementCounter(Unknown);

						break;
					}
			}
		}

		totalLanguageCounts.TryGetValue(Unknown, out var unknownLanguageCount);
		var halfWordCount = 0.5 * words.Count;
		if (unknownLanguageCount < halfWordCount)
			totalLanguageCounts.Remove(Unknown);

		switch (totalLanguageCounts.Count)
		{
			case 0:
				return Unknown;
			case 1:
				return totalLanguageCounts.Keys.Single();
			case 2 when
				totalLanguageCounts.ContainsKey(Chinese) &&
				totalLanguageCounts.ContainsKey(Japanese):
				return Japanese;
		}

		using var sortedTotalLanguageCounts = totalLanguageCounts
			.OrderByDescending(l => l.Value)
			.GetEnumerator();

		sortedTotalLanguageCounts.MoveNext();
		var (mostFrequentTotalLanguage, firstTotalCharCount) = sortedTotalLanguageCounts.Current;
		sortedTotalLanguageCounts.MoveNext();
		var (_, secondTotalCharCount) = sortedTotalLanguageCounts.Current;

		return firstTotalCharCount == secondTotalCharCount ? Unknown : mostFrequentTotalLanguage;
	}

	private static bool IsJapaneseAlphabet(UnicodeScript script) =>
		script is UnicodeScript.Hiragana or UnicodeScript.Katakana or UnicodeScript.Han;

	internal static List<string> SplitTextIntoWords(string text)
	{
		var words = new List<string>();
		var nextWordStart = 0;
		for (var i = 0; i < text.Length; i++)
		{
			var ch = text[i];
			if (ch == ' ')
			{
				if (nextWordStart != i)
					words.Add(text.Substring(nextWordStart, i - nextWordStart));

				nextWordStart = i + 1;
			}
			else if (ch.IsLogogram())
			{
				if (nextWordStart != i)
					words.Add(text.Substring(nextWordStart, i - nextWordStart));

				words.Add(text[i].ToString());
				nextWordStart = i + 1;
			}
		}

		if (nextWordStart != text.Length)
			words.Add(text.Substring(nextWordStart));

		return words;
	}

	// Equivalent to trimming, lowercasing invariantly and then applying the regex replacements
	// \p{P} -> "", \p{N} -> "" and \s+ -> " " in that order, in a single pass over the text.
	internal static string CleanUpInputText(string text)
	{
		var start = 0;
		var end = text.Length;
		while (start < end && char.IsWhiteSpace(text[start]))
			start++;
		while (end > start && char.IsWhiteSpace(text[end - 1]))
			end--;

		var length = end - start;
		if (length == 0)
			return string.Empty;

		char[]? rented = null;
		var buffer = length <= 512 ? stackalloc char[512] : rented = ArrayPool<char>.Shared.Rent(length);
		var count = 0;
		var pendingWhitespace = false;

		for (var i = start; i < end; i++)
		{
			var ch = text[i];
			if (char.IsWhiteSpace(ch))
			{
				pendingWhitespace = true;
				continue;
			}

			if (char.IsHighSurrogate(ch) && i + 1 < end && char.IsLowSurrogate(text[i + 1]))
			{
				// surrogate pairs are lowercased as a single code point but are never removed,
				// because the character classes above operate on UTF-16 code units and
				// surrogates are neither punctuation, numbers nor whitespace
				var lowered = Rune.ToLowerInvariant(new Rune(ch, text[i + 1]));
				if (pendingWhitespace)
				{
					buffer[count++] = ' ';
					pendingWhitespace = false;
				}

				count += lowered.EncodeToUtf16(buffer[count..]);
				i++;
				continue;
			}

			var lowerCh = char.ToLowerInvariant(ch);
			if (char.IsPunctuation(lowerCh) || char.IsNumber(lowerCh))
				continue;

			if (pendingWhitespace)
			{
				buffer[count++] = ' ';
				pendingWhitespace = false;
			}

			buffer[count++] = lowerCh;
		}

		if (pendingWhitespace)
			buffer[count++] = ' ';

		var cleanedUpText = new string(buffer[..count]);
		if (rented != null)
			ArrayPool<char>.Shared.Return(rented);

		return cleanedUpText;
	}

	private bool Equals(LanguageDetector other) =>
		_languages.SetEquals(other._languages)
		&& _minimumRelativeDistance.Equals(other._minimumRelativeDistance)
		&& _isLowAccuracyModeEnabled == other._isLowAccuracyModeEnabled;

	/// <inheritdoc />
	public override bool Equals(object? obj)
	{
		if (ReferenceEquals(null, obj))
			return false;
		if (ReferenceEquals(this, obj))
			return true;
		if (obj.GetType() != GetType())
			return false;
		return Equals((LanguageDetector)obj);
	}

	/// <inheritdoc />
	public override int GetHashCode()
	{
		var hashCode = new HashCode();
		foreach (var language in _languages.Order())
			hashCode.Add(language);
		hashCode.Add(_minimumRelativeDistance);
		hashCode.Add(_isLowAccuracyModeEnabled);
		return hashCode.ToHashCode();
	}
}
