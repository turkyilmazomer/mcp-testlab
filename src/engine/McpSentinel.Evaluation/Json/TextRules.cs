using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace McpSentinel.Evaluation.Json;

/// <summary>
/// Upper and lower case in patterns, and texts that write Turkish letters without their marks. Two facts decide this:
/// for the invariant culture <c>İ</c> and <c>i</c>, and <c>I</c> and <c>ı</c>, are unrelated letters; and .NET fixes the
/// culture of a pattern when the <see cref="Regex"/> is made, also with the non-backtracking engine, not when it is used.
/// </summary>
internal static class TextRules
{
    /// <summary>A pattern under the options' culture. <c>(?i)</c> inside the pattern follows it too.</summary>
    public static Regex Pattern(string pattern, CompareOptions options)
    {
        var flags = RegexOptions.NonBacktracking | (options.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        // Folded text has no Turkish letters left, and Turkish casing would part I from i again.
        if (options.FoldTurkish || options.Culture == "invariant") return new Regex(options.FoldTurkish ? Fold(pattern) : pattern, flags | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = options.CultureInfo;
            return new Regex(pattern, flags, TimeSpan.FromSeconds(1));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    public static bool IsMatch(Regex pattern, string text, CompareOptions options) => pattern.IsMatch(options.FoldTurkish ? Fold(text) : text);

    /// <summary>ç ğ ı ö ş ü and their capitals (İ too) become c g i o s u; everything else stays, case included.</summary>
    public static string Fold(string text)
    {
        var composed = text.Normalize(NormalizationForm.FormC);   // "s" with a separate cedilla is the same letter
        var folded = new StringBuilder(composed.Length);
        foreach (var c in composed)
        {
            // The dot that lower-casing "İ" without a culture leaves behind.
            if (c == '\u0307') continue;
            folded.Append(c switch
            {
                'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u',
                'Ç' => 'C', 'Ğ' => 'G', 'İ' => 'I', 'Ö' => 'O', 'Ş' => 'S', 'Ü' => 'U',
                _ => c,
            });
        }

        return folded.ToString();
    }
}
