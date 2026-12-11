using BenchmarkDotNet.Attributes;

namespace Lingua.Benchmarks;

/// <summary>
/// Isolates the rule engine from model loading and statistical scoring.
/// Tokenization and detector construction are excluded from the measurements.
/// </summary>
[ShortRunJob]
[MemoryDiagnoser]
public class RuleEngineBenchmarks
{
	private LanguageDetector _detector = null!;
	private HashSet<Language> _languages = null!;
	private List<string> _words = null!;

	[ParamsSource(nameof(Texts))]
	public TokenizerBenchmarks.NamedText Text { get; set; }

	public static IEnumerable<TokenizerBenchmarks.NamedText> Texts() =>
	[
		new("English", "On numerous occasions, slight disturbances have caused computers to malfunction and entire industrial facilities to shutdown."),
		new("German", "Weltweit gibt es ungefähr 6.000 Sprachen, wobei laut Schätzungen zufolge ungefähr 90 Prozent davon am Ende dieses Jahrhunderts verdrängt sein werden."),
		new("Cyrillic", "сопротивление раскрывае этот огнём плаваща довършат павінен үндсэн дөхөж затоплување"),
	];

	[GlobalSetup]
	public void Setup()
	{
		_languages = LanguageInfo.All();
		_detector = LanguageDetectorBuilder.FromAllLanguages().Build();
		_words = LanguageDetector.SplitTextIntoWords(LanguageDetector.CleanUpInputText(Text.Value));
	}

	[Benchmark]
	public Language DetectLanguageWithRules() => _detector.DetectLanguageWithRules(_words, _languages);

	[Benchmark]
	public object FilterLanguagesByRules() => _detector.FilterLanguagesByRules(_words, _languages);
}
