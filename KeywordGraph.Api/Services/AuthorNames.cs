using System.Text;
using System.Text.RegularExpressions;

namespace KeywordGraph.Api.Services;

/// <summary>Нормалізація імен авторів: «Іваненко І.І.», «Іваненко Іван», «Ivan Ivanenko», «I. Ivanenko» → один ключ.</summary>
public static class AuthorNames
{
    private static readonly Dictionary<char, string> Tr = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "h", ['ґ'] = "g", ['д'] = "d", ['е'] = "e", ['є'] = "ie", ['ж'] = "zh",
        ['з'] = "z", ['и'] = "y", ['і'] = "i", ['ї'] = "i", ['й'] = "i", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n",
        ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ф'] = "f", ['х'] = "kh", ['ц'] = "ts",
        ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "shch", ['ю'] = "iu", ['я'] = "ia", ['ь'] = "", ['ъ'] = "", ['ы'] = "y", ['э'] = "e", ['ё'] = "io",
    };

    // закінчення, типові для прізвищ (щоб відрізнити «Коваленко Андрій» від «Андрій Коваленко»)
    private static readonly Regex SurnameEnd = new(@"(енко|ко|ук|юк|чук|ський|цький|зький|ська|цька|ов|ова|єв|єва|ін|іна|ець|чак|ик)$", RegexOptions.IgnoreCase);
    private static readonly Regex SurnameEndLat = new(@"(enko|ko|uk|iuk|yuk|chuk|skyi|skii|skiy|sky|tskyi|zkyi|ska|tska|ov|ova|iev|ieva|yev|eva|ev|in|ina|ets|chak|yk|ik)$", RegexOptions.IgnoreCase);
    private static readonly Regex Cyr = new(@"\p{IsCyrillic}");

    public static string Clean(string name)
    {
        var s = Regex.Replace(name ?? "", @"\s+", " ").Trim(' ', ';', ',');
        s = Regex.Replace(s, @"\.(?=\p{L})", ". ");              // «І.І.» → «І. І.»
        return s.Length > 300 ? s[..300] : s;
    }

    private static string Translit(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (Tr.TryGetValue(ch, out var t)) sb.Append(t);
            else if (ch is >= 'a' and <= 'z') sb.Append(ch);
        }
        // y, j → i; подвоєні літери зводимо до однієї («Kovalenko»/«Kovalenco» не зводяться, але y/i-варіанти так)
        var r = sb.ToString().Replace('y', 'i').Replace('j', 'i');
        return Regex.Replace(r, @"(.)\1+", "$1");
    }

    /// <summary>(прізвище, перша літера імені) у нормалізованому вигляді.</summary>
    public static (string Surname, string Initial) Parse(string name)
    {
        var toks = Clean(name).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                              .Select(t => t.Trim('.', ',', ';')).Where(t => t.Length > 0).ToList();
        var initials = toks.Where(t => t.Length == 1).ToList();
        var words = toks.Where(t => !(t.Length == 1)).ToList();
        if (words.Count == 0) return (Translit(string.Concat(toks)), "");
        if (words.Count == 1) return (Translit(words[0]), initials.Count > 0 ? Translit(initials[0])[..Math.Min(1, Translit(initials[0]).Length)] : "");

        // кілька повних слів: визначаємо, яке з них — прізвище
        int si;
        var caps = words.Select((w, i) => (w, i)).Where(x => x.w.Length > 1 && x.w == x.w.ToUpperInvariant() && x.w.Any(char.IsLetter)).ToList();
        if (caps.Count == 1) si = caps[0].i;                                   // «ПРОКОФ'ЄВ Ігор»
        else
        {
            // порядок слів невідомий: якщо перше слово схоже на прізвище (закінчення -енко, -ук, -ський, -ов …), а останнє ні — прізвище перше
            var rx = Cyr.IsMatch(words[0]) ? SurnameEnd : SurnameEndLat;
            var rxLast = Cyr.IsMatch(words[^1]) ? SurnameEnd : SurnameEndLat;
            bool firstLooks = rx.IsMatch(words[0]), lastLooks = rxLast.IsMatch(words[^1]);
            si = firstLooks && !lastLooks ? 0
               : !firstLooks && !lastLooks && Cyr.IsMatch(words[0]) && words.Count > 2 ? 0      // «Мельник Олена Іванівна»: у трьох словах кирилицею прізвище зазвичай перше
               : words.Count - 1;
        }
        var given = words.Where((_, i) => i != si).FirstOrDefault() ?? "";
        var gi = Translit(given);
        return (Translit(words[si]), gi.Length > 0 ? gi[..1] : "");
    }

    public static string Key(string name)
    {
        var (s, i) = Parse(name);
        var k = s + "|" + i;
        return k.Length > 200 ? k[..200] : k;
    }

    /// <summary>«Повнота» запису імені: кількість літер у словах довше однієї літери (щоб замінити «Іваненко І.» на «Іваненко Іван»).</summary>
    public static int Fullness(string name) =>
        Clean(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Trim('.').Length > 1).Sum(t => t.Trim('.').Length);

    /// <summary>Розділяє рядок «А; Б; В» (або через кому/«та»/«and») на імена.</summary>
    public static List<string> Split(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return new();
        var items = s.Contains(';') || s.Contains('|') || s.Contains('\n')
            ? Regex.Split(s, @"[;|\n]")
            : Regex.Split(s, @",\s*|\s+and\s+|\s+та\s+");
        var res = new List<string>();
        var seen = new HashSet<string>();
        foreach (var raw in items)
        {
            var n = Clean(raw);
            if (n.Length > 1 && seen.Add(Key(n))) res.Add(n);
        }
        return res;
    }
}
