using System;
using System.Collections.Generic;
using System.Text;

namespace FurBrains
{
    /// <summary>
    /// Counts how many words a speech recogniser got wrong compared with what was really said: the standard "word
    /// error rate" (WER) measure. Used by <see cref="SpeechTestRunner"/>.
    /// </summary>
    /// <remarks>
    /// <b>Errors</b> = the fewest word substitutions, deletions and insertions that turn the reference into what was
    /// heard (the edit distance, counted in words instead of letters). WER = errors ÷ words in the reference, so
    /// 0.05 means 5 words wrong in every 100. It can exceed 1 if the recogniser adds lots of words.
    ///
    /// Both texts are <b>normalised</b> first so that only real mistakes count: lower case, punctuation removed
    /// (apostrophes kept: "I'm"), and a few spellings treated as the same word (American vs British spellings, which
    /// the models write the American way, and "wanna"/"want to" as the test sentences allow).
    ///
    /// <b>Digits become words</b>, since models write numbers either way ("2-2-9-4" or "two two nine four"):
    /// 1–2 digit numbers are read as a number ("10" → "ten", "21" → "twenty one"), longer ones digit by digit
    /// ("790" → "seven nine zero"), as that's how digit sequences are said in the test sets. Ordinals too: "7th" →
    /// "seventh". A rare "seven hundred and ninety" would still count as wrong.
    /// </remarks>
    public static class WordErrorRate
    {
        // Words that count as the same: each is replaced by the right-hand side before comparing.
        static readonly Dictionary<string, string> k_SameWord = new()
        {
            { "favorite", "favourite" }, { "favorites", "favourites" },
            { "color", "colour" }, { "colors", "colours" }, { "colored", "coloured" },
            { "gray", "grey" }, { "mom", "mum" }, { "okay", "ok" },
            { "wanna", "want to" }, { "gonna", "going to" }, { "gotta", "got to" },
        };

        static readonly string[] k_Ones =
        {
            "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
            "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
        };
        static readonly string[] k_Tens = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };

        // Ordinals that don't just add "th" to the last word.
        static readonly Dictionary<string, string> k_Ordinals = new()
        {
            { "one", "first" }, { "two", "second" }, { "three", "third" }, { "five", "fifth" }, { "eight", "eighth" },
            { "nine", "ninth" }, { "twelve", "twelfth" },
        };

        /// <summary>The text as a list of comparable words (see remarks).</summary>
        public static List<string> Normalise(string text)
        {
            var cleaned = new StringBuilder();
            foreach (var c in (text ?? "").ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c) || c == '\'')
                    cleaned.Append(c);
                else if (c == '’') // curly apostrophe
                    cleaned.Append('\'');
                else
                    cleaned.Append(' ');
            }

            var words = new List<string>();
            foreach (var raw in cleaned.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var word = raw.Trim('\'');
                if (word.Length == 0)
                    continue;
                if (char.IsDigit(word[0]) && NumberToWords(word, out var spoken))
                    words.AddRange(spoken);
                else if (k_SameWord.TryGetValue(word, out var same))
                    words.AddRange(same.Split(' '));
                else
                    words.Add(word);
            }
            return words;
        }

        /// <summary>
        /// "10" → ten, "21" → twenty one, "790" → seven nine zero, "7th" → seventh. False if it isn't a plain number
        /// (e.g. "3d"), which is then compared as it is.
        /// </summary>
        static bool NumberToWords(string word, out List<string> spoken)
        {
            spoken = new List<string>();
            var digits = word;
            var ordinal = false;
            if (word.Length > 2 && (word.EndsWith("st") || word.EndsWith("nd") || word.EndsWith("rd") || word.EndsWith("th")))
            {
                digits = word.Substring(0, word.Length - 2);
                ordinal = true;
            }
            foreach (var c in digits)
            {
                if (c < '0' || c > '9')
                    return false;
            }

            if (digits.Length > 2 && !ordinal)
            {
                foreach (var c in digits)
                    spoken.Add(k_Ones[c - '0']); // digit by digit
                return true;
            }
            if (digits.Length > 2)
                return false; // a long ordinal ("100th"): leave it

            var number = int.Parse(digits);
            if (number < 20)
                spoken.Add(k_Ones[number]);
            else
            {
                spoken.Add(k_Tens[number / 10]);
                if (number % 10 != 0)
                    spoken.Add(k_Ones[number % 10]);
            }

            if (ordinal)
            {
                var last = spoken[spoken.Count - 1];
                spoken[spoken.Count - 1] = k_Ordinals.TryGetValue(last, out var special) ? special
                    : last.EndsWith("y") ? last.Substring(0, last.Length - 1) + "ieth" // twenty → twentieth
                    : last + "th";
            }
            return true;
        }

        /// <summary>How many words of <paramref name="heard"/> are wrong compared with <paramref name="reference"/>.</summary>
        public static int CountErrors(List<string> reference, List<string> heard)
        {
            // Classic dynamic-programming edit distance with two rows: previous[j] = errors turning the first i-1
            // reference words into the first j heard words.
            var previous = new int[heard.Count + 1];
            var current = new int[heard.Count + 1];
            for (var j = 0; j <= heard.Count; j++)
                previous[j] = j; // j inserted words
            for (var i = 1; i <= reference.Count; i++)
            {
                current[0] = i; // i deleted words
                for (var j = 1; j <= heard.Count; j++)
                {
                    var substitute = previous[j - 1] + (reference[i - 1] == heard[j - 1] ? 0 : 1);
                    var delete = previous[j] + 1;
                    var insert = current[j - 1] + 1;
                    current[j] = Math.Min(substitute, Math.Min(delete, insert));
                }
                (previous, current) = (current, previous); // swap rows, like std::swap
            }
            return previous[heard.Count];
        }
    }
}
