using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopTranslator;

internal sealed class TranslationText
{
    internal const int MaxLength = 1500;
    internal const string TooLong = "选区超过1500字符，请分段翻译。";

    private static readonly Regex ParagraphBreak = new(@"\n(?:[ \t]*\n)+", RegexOptions.CultureInvariant);
    private static readonly Regex Markers = new(@"\[\[P[0-9]+\]\]", RegexOptions.CultureInvariant);
    private static readonly Regex English = new(@"[A-Za-z]", RegexOptions.CultureInvariant);
    private static readonly Regex SingleWord = new(@"^[A-Za-z]+(?:[-'][A-Za-z]+)*$", RegexOptions.CultureInvariant);
    private static readonly Regex NumberedEntry = new(@"^\p{Nd}+[.．、)）]", RegexOptions.CultureInvariant);
    private static readonly Regex CodeLine = new(
        @"^(?:(?:using|import|var|let|const|return)\b.*;|(?:def|function)\s+\w+\s*\(.*|[\w.]+\s*\([^)]*\)\s*;?|[\w.]+\s*=\s*[-+.\d]+;?|[{};]+)$",
        RegexOptions.CultureInvariant);
    private static readonly Regex ProtectedSpans = new(
        """
        \x60{3}[\s\S]*?\x60{3}
        | \x60[^\x60\n]+\x60
        | \{\{[^\n{}]+\}\}
        | \[\[P[0-9]+\]\]
        | \b(?:https?://|www\.)[^\s<>()\x60"“”，。；！？]+(?<![.,;:!?])
        | \b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b
        | (?<![\w$])\$(?![\s$])[^$\r\n]+(?<!\s)\$(?![\w$])
        | \\\([^\r\n]+?\\\)
        | √[ \t]*(?:\([^()\r\n]+\)|[\p{L}\d_₀-₉ₐ-ₜ]+)
        | (?<![\p{L}\d_])[\p{L}](?:_[\p{L}\d]+|[₀-₉ₐ-ₜ]+)(?:\^(?:\{[^{}\r\n]+\}|[+-]?[\p{L}\d]+)|[⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻]+)?
        | (?<![\p{L}\d_])[\p{L}](?:\^(?:\{[^{}\r\n]+\}|[+-]?[\p{L}\d]+)|[⁰¹²³⁴⁵⁶⁷⁸⁹]+)
        | \bv\d+(?:\.\d+)+\b
        | \b[A-Z][A-Z0-9]*_[A-Z0-9_]+\b
        | (?<![\p{L}\d_])[-+]?\d+(?:[.,]\d+)*(?:e[+-]?\d+)?
          (?:[ \t]*(?:%|‰|°[CF]|(?:GHz|MHz|kHz|Hz|rpm|kg|mg|g|km/h|m/s[²2]?|km|cm|mm|m|ms|ns|s|min|h|kWh|Wh|kW|mW|W|mV|kV|V|mA|A|kPa|MPa|Pa|bar|dB|Nm|N|GB|MB|KB|px)(?![A-Z])))?
        """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Dictionary<string, string> _protected;

    private TranslationText(string maskedText, Dictionary<string, string> protectedSpans)
    {
        MaskedText = maskedText;
        _protected = protectedSpans;
    }

    internal string MaskedText { get; }

    internal static TranslationText Prepare(string original)
    {
        if (original.Length > MaxLength)
            throw new TranslationException(TooLong);

        if (original.Contains('\uFFFD'))
            throw new TranslationException($"PDF 选区返回乱码。请按 {GlobalHotkey.ScreenshotShortcut} 框选英文，松开鼠标后自动识别。");

        string normalized = ReaderSelectionText.JoinWrappedProse(original).Trim();
        if (normalized.Length == 0)
            throw new TranslationException("请先选择或粘贴英文。");

        var spans = new Dictionary<string, string>(StringComparer.Ordinal);
        int sequence = 0;
        string masked = ProtectedSpans.Replace(normalized, span =>
        {
            string marker;
            do
            {
                marker = $"[[P{++sequence}]]";
            } while (normalized.Contains(marker, StringComparison.Ordinal));

            spans.Add(marker, span.Value);
            return marker;
        });

        string prose = Markers.Replace(masked, "");
        if (!English.IsMatch(prose) || Lines(normalized).All(CodeLine.IsMatch))
            throw new TranslationException("没有检测到可翻译的英文正文。");

        return new TranslationText(masked, spans);
    }

    internal string Restore(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            throw InvalidOutput("翻译服务返回了空内容。");

        string normalized = Normalize(output).Trim();
        string answerProse = Markers.Replace(normalized, "");
        string sourceProse = Markers.Replace(MaskedText, "");
        if (!answerProse.Any(char.IsLetter)
            || normalized.StartsWith("\x60\x60\x60", StringComparison.Ordinal)
            || (Regex.Matches(sourceProse, @"\b[A-Za-z]{2,}\b", RegexOptions.CultureInvariant).Count >= 2
                && string.Equals(Regex.Replace(normalized, @"\s+", " "),
                    Regex.Replace(MaskedText, @"\s+", " "), StringComparison.OrdinalIgnoreCase)))
        {
            throw InvalidOutput("翻译服务未返回有效译文，请重试。");
        }
        if (SingleWord.IsMatch(MaskedText) && NumberedEntry.IsMatch(normalized))
            throw InvalidOutput("译文出现了原文没有的序号，请重试。");

        if (ParagraphBreak.Split(normalized).Length != ParagraphBreak.Split(MaskedText).Length)
            throw InvalidOutput("译文的分段与原文不一致，请重试。");

        var missing = new HashSet<string>(_protected.Keys, StringComparer.Ordinal);
        string restored = Markers.Replace(normalized, marker =>
        {
            if (!missing.Remove(marker.Value))
                throw InvalidOutput("译文中的受保护内容发生变化，请重试。");

            return _protected[marker.Value];
        });

        if (missing.Count != 0)
            throw InvalidOutput("译文遗漏了受保护内容，请重试。");

        return restored;
    }

    private static TranslationException InvalidOutput(string message) => new(message, Recovery.Retry);

    private static string[] Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}

internal static class ReaderSelectionText
{
    private static readonly Regex DiscretionaryWrap = new(
        @"(?<=\p{L})\u00AD[ \t]*\n[ \t]*(?=\p{L})", RegexOptions.CultureInvariant);
    private static readonly Regex StructuredLine = new(
        @"^(?:[-*+•–]\s|\d+[.)]\s|\| |#{1,6}\s|\x60{3}|~{3}|\$\$|\\\[|>\s|(?:using|import|var|let|const|return)\b.*;\s*$|[{};]+$)",
        RegexOptions.CultureInvariant);
    private static readonly Regex SentenceEnd = new(
        @"[.!?。！？][\x22\x27”’\])]*$", RegexOptions.CultureInvariant);
    private static readonly Regex WordStart = new(
        @"^[\x22\x27“‘(]*[A-Za-z]", RegexOptions.CultureInvariant);
    private static readonly Regex EndsInWord = new(
        @"[A-Za-z][A-Za-z0-9\x22\x27”’),:;\]-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex SplitWord = new(
        @"(?:^|[^A-Za-z-])([A-Za-z]{2,})-$", RegexOptions.CultureInvariant);
    private static readonly Regex SplitSuffix = new(
        @"^(?:ing|ization|isation|ation|tion|sion|ity|ment|ness|able|ible|ically|ive|ence|ance|ally|tial|ly)\b",
        RegexOptions.CultureInvariant);

    // PDF copy often uses an ordinary hyphen for a discretionary break.
    // Join only known academic words or the existing unambiguous suffix cases.
    private static readonly System.Collections.Generic.HashSet<string> AcademicWords =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "computation", "computational", "convolution", "convolutional",
            "dimensional", "dimensionality", "distribution", "distributions",
            "effectiveness", "environment", "environments", "experiments",
            "improvement", "improvements", "optimization", "optimisation",
            "performance", "performances", "representation", "representations",
            "significantly", "segmentation", "specialized", "substantially",
            "transformer", "transformers", "classification", "generalization", "generalisation",
            "pretraining", "intermediate", "architecture", "architectures",
            "approximately", "considerable", "considerably", "empirical", "empirically",
            "implementation", "implementations", "regularization", "normalization"
        };

    private static bool IsDiscretionary(string left, string right)
    {
        var prefix = SplitWord.Match(left);
        if (!prefix.Success)
            return false;
        int length = 0;
        while (length < right.Length && char.IsAsciiLetter(right[length]))
            length++;
        return SplitSuffix.IsMatch(right)
            || (length > 0 && (length == right.Length || right[length] != '-')
                && AcademicWords.Contains(prefix.Groups[1].Value + right[..length]));
    }

    internal static string Normalize(string selected)
    {
        string lines = selected.Replace("\r\n", "\n").Replace('\r', '\n');
        return DiscretionaryWrap.Replace(lines, "")
            .Replace("\u00AD", "")
            .Replace("\uFB00", "ff")
            .Replace("\uFB01", "fi")
            .Replace("\uFB02", "fl")
            .Replace("\uFB03", "ffi")
            .Replace("\uFB04", "ffl");
    }

    internal static string JoinWrappedProse(string selected)
    {
        string[] lines = Normalize(selected).Split('\n');
        var result = new StringBuilder(lines[0]);
        bool fenced = StartsFence(lines[0]);
        for (int i = 1; i < lines.Length; i++)
        {
            string left = lines[i - 1].Trim();
            string right = lines[i].Trim();
            bool fence = StartsFence(right);
            bool join = !fenced && !fence && left.Length != 0 && right.Length != 0
                && !StructuredLine.IsMatch(left) && !StructuredLine.IsMatch(right)
                && !SentenceEnd.IsMatch(left) && EndsInWord.IsMatch(left) && WordStart.IsMatch(right);
            if (!join)
            {
                result.Append('\n').Append(lines[i]);
            }
            else
            {
                while (result.Length > 0 && result[^1] is ' ' or '\t')
                    result.Length--;

                if (left.EndsWith('-') && char.IsAsciiLetter(right[0]) && char.IsLower(right[0]))
                {
                    // Remove known typesetting breaks (learn-/ing, repre-/sentations).
                    // Otherwise retain it (few-/shot), but do not add a space within the word.
                    if (IsDiscretionary(left, right))
                        result.Length--;
                }
                else
                {
                    result.Append(' ');
                }
                result.Append(lines[i].TrimStart());
            }
            if (fence)
                fenced = !fenced;
        }
        return result.ToString();
    }

    private static bool StartsFence(string line) =>
        line.TrimStart().StartsWith("```", StringComparison.Ordinal)
        || line.TrimStart().StartsWith("~~~", StringComparison.Ordinal);
}

internal enum Recovery
{
    None,
    Retry,
    Settings
}

internal sealed class TranslationException(string message, Recovery recovery = Recovery.None) : Exception(message)
{
    internal Recovery Recovery { get; } = recovery;
}
