using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DDRGpScoreViewer.Tests;

public sealed class LocalizationResourceConsistencyTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex LocalizationLiteralCallPattern = new(
        @"Localization\.(?:Get|Format)\(\s*""((?:[^""\\]|\\.)*)""",
        RegexOptions.Compiled);
    private static readonly Regex EscapeSequencePattern = new(@"\\(.)", RegexOptions.Compiled);

    [Fact]
    public void Strings_dictionaries_have_identical_non_empty_key_sets()
    {
        var resourcesDir = Path.Combine(FindAppSourceDirectory(), "Resources");
        var ja = LoadDictionary(Path.Combine(resourcesDir, "Strings.xaml"));
        var en = LoadDictionary(Path.Combine(resourcesDir, "Strings.en.xaml"));
        var ko = LoadDictionary(Path.Combine(resourcesDir, "Strings.ko.xaml"));

        Assert.Empty(ja.Keys.Except(en.Keys, StringComparer.Ordinal));
        Assert.Empty(en.Keys.Except(ja.Keys, StringComparer.Ordinal));
        Assert.Empty(ja.Keys.Except(ko.Keys, StringComparer.Ordinal));
        Assert.Empty(ko.Keys.Except(ja.Keys, StringComparer.Ordinal));

        Assert.All(ja, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"Empty ja value for key: {pair.Key}"));
        Assert.All(en, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"Empty en value for key: {pair.Key}"));
        Assert.All(ko, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"Empty ko value for key: {pair.Key}"));
    }

    [Fact]
    public void Localization_Get_and_Format_literal_keys_exist_in_all_dictionaries()
    {
        var sourceDir = FindAppSourceDirectory();
        var resourcesDir = Path.Combine(sourceDir, "Resources");
        var dictionaries = new (string Name, Dictionary<string, string> Entries)[]
        {
            ("Strings.xaml", LoadDictionary(Path.Combine(resourcesDir, "Strings.xaml"))),
            ("Strings.en.xaml", LoadDictionary(Path.Combine(resourcesDir, "Strings.en.xaml"))),
            ("Strings.ko.xaml", LoadDictionary(Path.Combine(resourcesDir, "Strings.ko.xaml"))),
        };

        var referencedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            if (relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = File.ReadAllText(file);
            foreach (Match match in LocalizationLiteralCallPattern.Matches(content))
            {
                referencedKeys.Add(UnescapeCSharpStringLiteral(match.Groups[1].Value));
            }
        }

        Assert.NotEmpty(referencedKeys);
        foreach (var (name, entries) in dictionaries)
        {
            var missing = referencedKeys
                .Where(key => !entries.ContainsKey(key))
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
            Assert.True(
                missing.Length == 0,
                $"{name} is missing {missing.Length} key(s): {string.Join(", ", missing)}");
        }
    }

    private static string FindAppSourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "app", "src", "DDRGpScoreViewer");
            if (File.Exists(Path.Combine(candidate, "Resources", "Strings.xaml")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("Could not locate app/src/DDRGpScoreViewer from test base directory.");
    }

    private static Dictionary<string, string> LoadDictionary(string path)
    {
        var document = XDocument.Load(path);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in document.Root!.Elements())
        {
            var rawKey = element.Attribute(XamlNamespace + "Key")?.Value;
            if (rawKey is null)
            {
                continue;
            }

            var key = rawKey.StartsWith("{}", StringComparison.Ordinal) ? rawKey[2..] : rawKey;
            Assert.True(entries.TryAdd(key, element.Value), $"Duplicate x:Key '{key}' in {Path.GetFileName(path)}");
        }

        return entries;
    }

    private static string UnescapeCSharpStringLiteral(string value) =>
        EscapeSequencePattern.Replace(
            value,
            static match => match.Groups[1].Value switch
            {
                "\"" => "\"",
                "\\" => "\\",
                "n" => "\n",
                "r" => "\r",
                "t" => "\t",
                var other => "\\" + other,
            });
}
