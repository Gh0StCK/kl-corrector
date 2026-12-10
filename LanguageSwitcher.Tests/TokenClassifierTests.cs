using System.Diagnostics;
using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.Tests;

internal static class TokenClassifierTests
{
    public static void BoundariesAndPrecedence()
    {
        var classifier = new TokenClassifier();
        (string Input, TokenKind Kind, string Core, string Reason)[] cases =
        [
            ("\t ", TokenKind.NonWord, "", "EmptyToken"),
            ("..", TokenKind.NonWord, "", "NoLetters"),
            ("yt", TokenKind.TooShort, "yt", "BelowMinimumLength"),
            ("hello", TokenKind.NormalWord, "hello", "NormalWord"),
            ("ghbdtn,", TokenKind.NormalWord, "ghbdtn", "NormalWord"),
            (" привет! ", TokenKind.NormalWord, "привет", "NormalWord"),
            ("abc-def", TokenKind.CodeOrCommand, "abc-def", "InnerPunctuation"),
            ("hello_world", TokenKind.MixedIdentifier, "hello_world", "IdentifierPattern"),
            ("hEllo", TokenKind.MixedIdentifier, "hEllo", "IdentifierPattern"),
            ("hello.тест", TokenKind.CodeOrCommand, "hello.тест", "InnerPunctuation"),
            ("foo.Б", TokenKind.CodeOrCommand, "foo.Б", "CodePattern"),
            ("hello.COM", TokenKind.CodeOrCommand, "hello.COM", "CodePattern"),
            ("a..com", TokenKind.CodeOrCommand, "a..com", "InnerPunctuation"),
            ("a.c", TokenKind.CodeOrCommand, "a.c", "InnerPunctuation"),
            ("a.-com", TokenKind.CodeOrCommand, "a.-com", "InnerPunctuation"),
            ("a.1b", TokenKind.ContainsDigits, "a.1b", "ContainsDigit"),
            ("foo.", TokenKind.NormalWord, "foo", "NormalWord"),
            ("(hello.com)", TokenKind.CodeOrCommand, "(hello.com)", "CodePattern"),
            ("'hello.com'", TokenKind.Url, "'hello.com'", "DomainPattern"),
            (".hello.com.", TokenKind.Url, ".hello.com.", "DomainPattern"),
            ("١.example", TokenKind.Url, "١.example", "DomainPattern"),
            ("foo.bar.baz", TokenKind.Url, "foo.bar.baz", "DomainPattern"),
            ("name@example.com,", TokenKind.Email, "name@example.com,", "EmailPattern"),
            ("https://a@b.com", TokenKind.Email, "https://a@b.com", "EmailPattern"),
            ("HTTP://example.com/", TokenKind.Url, "HTTP://example.com/", "UrlPrefix"),
            ("./a.txt", TokenKind.FilePath, "./a.txt", "FilePathPattern"),
            ("abc\\def", TokenKind.FilePath, "abc\\def", "FilePathPattern")
        ];
        foreach (var entry in cases)
        {
            var actual = classifier.Classify(entry.Input);
            var expected = new TokenClassification(entry.Kind,
                entry.Kind != TokenKind.NormalWord, entry.Core, entry.Reason);
            if (actual != expected)
                throw new InvalidOperationException(
                    $"{entry.Input}: expected {expected}; actual {actual}.");
        }

        var domainCount = 0;
        foreach (var stem in new[] { "a", "abc", "abc-def", "١", "foo.bar" })
            foreach (var suffix in new[] { "ab", "com", new string('a', 24) })
                foreach (var wrapper in new[] { "", "'", "\"", ".", "," })
                {
                    var token = wrapper + stem + "." + suffix + wrapper;
                    var actual = classifier.Classify(token);
                    if (actual != new TokenClassification(TokenKind.Url, true, token, "DomainPattern"))
                        throw new InvalidOperationException($"Domain boundary: {token}: {actual}.");
                    domainCount++;
                }
        var tooLong = "a." + new string('a', 25);
        if (classifier.Classify(tooLong).Kind != TokenKind.CodeOrCommand)
            throw new InvalidOperationException("A 25-character TLD must not become a domain.");
        Console.WriteLine($"      Classifier boundaries: {cases.Length + domainCount + 1} checks.");
    }

    public static void MeasureAllocations()
    {
        var classifier = new TokenClassifier();
        var tokens = RecognitionCorpus.LoadEmbedded().Select(entry => entry.Input).ToArray();
        for (var pass = 0; pass < 100; pass++)
            foreach (var token in tokens) classifier.Classify(token);

        const int passes = 500;
        var started = Stopwatch.GetTimestamp();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var pass = 0; pass < passes; pass++)
            foreach (var token in tokens) classifier.Classify(token);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var elapsed = Stopwatch.GetElapsedTime(started);
        var count = tokens.Length * passes;
        Console.WriteLine($"      Classifier: {count} tokens, " +
            $"{allocated / (double)count:F1} B/token, " +
            $"{elapsed.TotalMicroseconds / count:F2} µs/token.");
        if (allocated >= count * 220L)
            throw new InvalidOperationException("Token classification allocated 220 B/token or more.");
    }
}
