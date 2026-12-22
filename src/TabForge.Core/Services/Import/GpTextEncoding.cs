using System.Collections.Frozen;
using System.Text;

namespace TabForge.Services.Import;

// Owns: choosing the text encoding of a Guitar Pro 3-5 file from the raw bytes of its strings.
// Does not own: reading the file (the score reader, reached through AlphaTabBoundary, decodes with the encoding chosen here).
// Tests: TabForge.Avalonia.Tests.GpTextEncodingTests, TabForge.Avalonia.Tests.GpLegacyEncodingRepairTests.
//
// Guitar Pro 3-5 strings are in the code page of the machine that wrote the file, and the file does not say which one.
// One encoding is chosen for the whole file: UTF-8 when the bytes are valid UTF-8, then an East Asian code page when the
// text decodes to common characters of that language, then Cyrillic, Greek or Hebrew when whole words are high bytes, then a
// Latin code page. Windows-1252 is the answer whenever the evidence for another one is weak.
internal static class GpTextEncoding
{
    private const int Western = 1252;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    static GpTextEncoding() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The encoding name for a file holding these strings; null when they are all ASCII (any reading gives the same text).</summary>
    public static string? Detect(IEnumerable<byte[]> strings)
    {
        var high = strings.Where(s => s.AsSpan().IndexOfAnyExceptInRange((byte)0, (byte)0x7F) >= 0).ToList();
        if (high.Count == 0) return null;
        if (high.Count(IsUtf8) * 2 > high.Count) return Encoding.UTF8.WebName;
        var codePage = EastAsian(high) ?? NonLatinAlphabet(high) ?? Latin(high);
        return Encoding.GetEncoding(codePage).WebName;
    }

    /// <summary>Valid UTF-8, allowing the last character to be cut off (a name cut to its field width).</summary>
    private static bool IsUtf8(byte[] bytes)
    {
        try
        {
            StrictUtf8.GetDecoder().GetCharCount(bytes, 0, bytes.Length, flush: false);
            return true;
        }
        catch (DecoderFallbackException) { return false; }
    }

    // ---- East Asian ----

    private const string CommonChinese =
        "薰敏彌京擊器司低半調矢理由明日打拍木轨軌段休息那灰軌跡演唱會歡首喜詞編見再無沒還讓從當與裡開關點樣氣現實體長頭問兩萬夠聽寫紅飛輪轨词编见无还让从当与里开关点样气现实体长头问两万够听写红飞轮旗蛋崔健错喜欢首指宅急便谱弹拨" +
        "的一是在不了有和人这中大为上个国我以要他时来用们生到作地于出就分对成会可主发年动同工也能下过子说种面方后多定行学法所民得经" +
        "這個國為來們時說過對學會發經種後麼愛" +
        "吉他贝貝斯鼓音节節奏前间間独獨唱歌曲乐樂电電弦声聲轨軌副尾合效果失真清分解扫掃拨撥风風花雪月梦夢心天情恋戀";
    private const string CommonKorean =
        "이다는에기타드럼베스리의하고지한가을를은도로서인아니자사대수어시나라그주일부정상해보여오우요게만적전장공화원선성" +
        "랙트코러솔로간후반절멜디신건랑너내마음";
    private const string CommonKanji = "音楽曲歌前奏間後伴主旋律弦低高人心愛夢空風花月雪恋君僕私彼女男子日本世界時今夜光闇青赤白黒大小一二三";

    private static int? EastAsian(List<byte[]> strings)
    {
        int? best = null;
        var bestShare = 0.0;
        foreach (var (codePage, minimum) in new[] { (932, 0.55), (51932, 0.55), (949, 0.4), (936, 0.35), (950, 0.35) })
        {
            var encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            int total = 0, common = 0, failed = 0;
            foreach (var bytes in strings)
            {
                var text = TryDecode(encoding, bytes, bytes.Length) ?? TryDecode(encoding, bytes, bytes.Length - 1);
                if (text is null) { failed++; continue; }
                foreach (var c in text)
                {
                    if (c < 0x80 || c is >= '　' and <= '〿' or >= '！' and <= '～') continue;
                    total++;
                    if (IsCommon(codePage, c)) common++;
                }
            }
            if (failed * 10 > strings.Count || common < 2 || (common == 2 && total > 2)) continue;   // "音轨 1" alone is two characters
            var share = (double)common / total;
            if (share >= minimum && share > bestShare) { best = codePage; bestShare = share; }
        }
        return best;
    }

    private static string? TryDecode(Encoding encoding, byte[] bytes, int count)
    {
        try { return encoding.GetString(bytes, 0, count); }
        catch (DecoderFallbackException) { return null; }
    }

    private static bool IsCommon(int codePage, char c) => codePage switch
    {
        932 or 51932 => c is >= 'ぁ' and <= 'ー' || CommonKanji.Contains(c),
        949 => CommonKorean.Contains(c),
        936 => CommonChinese.Contains(c) || c is >= '\u3041' and <= '\u30FC',   // GBK carries kana too
        _ => CommonChinese.Contains(c),
    };

    // ---- Cyrillic, Greek and Hebrew ----

    private static readonly FrozenDictionary<char, double> Russian = Frequencies("оеаинтсрвлкмдпуяыьгзбчйхжшюцщэфёіїєўґ",
        110, 84, 80, 74, 67, 63, 55, 47, 45, 44, 35, 32, 30, 28, 26, 20, 19, 17, 17, 16, 16, 14, 12, 10, 9, 7, 6, 5, 4, 3, 3, 2, 20, 5, 5, 3, 1);
    private static readonly FrozenDictionary<char, double> Greek = Frequencies("αοιετνσςρκυπμληίάέήόύώγδχθφβωξζψϊϋΐΰ",
        120, 98, 90, 80, 80, 65, 45, 50, 50, 42, 40, 40, 33, 27, 45, 20, 15, 12, 12, 18, 7, 7, 17, 18, 12, 12, 8, 7, 17, 4, 4, 1, 1, 1, 1, 1);

    private static readonly FrozenDictionary<char, double> Hebrew = Frequencies("יוהלארמבתשנעכדקםחפסגצזטןךףץ",
        110, 103, 90, 75, 63, 56, 46, 49, 50, 44, 22, 32, 23, 26, 22, 27, 25, 17, 15, 13, 11, 9, 12, 20, 6, 3, 2);

    private static FrozenDictionary<char, double> Frequencies(string letters, params double[] perMille) =>
        letters.Select((c, i) => (c, perMille[i])).ToFrozenDictionary(p => p.c, p => p.Item2);

    private static bool IsAlphabetByte(byte b) => b >= 0xC0 || b is 0xA2 or 0xA8 or 0xAA or 0xAF or 0xB2 or 0xB3 or 0xB4 or 0xB8 or 0xB9 or 0xBA or 0xBC or 0xBE or 0xBF;

    private static int? NonLatinAlphabet(List<byte[]> strings)
    {
        // Latin text has accents one or two at a time between ASCII letters; Cyrillic, Greek and Hebrew words are all high bytes.
        int letters = 0, inWords = 0;
        var distinct = new HashSet<byte>();
        foreach (var bytes in strings)
        {
            var run = 0;
            for (var i = 0; i <= bytes.Length; i++)
            {
                if (i < bytes.Length && IsAlphabetByte(bytes[i])) { run++; letters++; distinct.Add(bytes[i]); continue; }
                if (run >= 3) inWords += run;
                run = 0;
            }
        }
        if (inWords < 3 || distinct.Count < 3 || inWords * 2 < letters) return null;
        // The Greek and Hebrew bytes are also everyday Russian ones, so another alphabet must clearly beat Cyrillic.
        var (best, score) = (1251, Plausibility(strings, 1251, Russian));
        var needed = score * 1.35;
        foreach (var (codePage, frequencies) in new[] { (1253, Greek), (1255, Hebrew) })
        {
            var other = Plausibility(strings, codePage, frequencies);
            // One short word is not enough to tell them apart.
            if (inWords >= 6 && other > needed && other > score) (best, score) = (codePage, other);
        }
        return score < 20 ? null : best;
    }

    /// <summary>
    /// Mean letter frequency of the high bytes read in this code page, less penalties for what its writing does not do:
    /// a capital inside a word, a byte with no letter, a word-final letter form inside a word (or the plain form at its end).
    /// </summary>
    private static double Plausibility(List<byte[]> strings, int codePage, FrozenDictionary<char, double> frequencies)
    {
        var encoding = Encoding.GetEncoding(codePage);
        double sum = 0;
        var count = 0;
        foreach (var bytes in strings)
        {
            var text = encoding.GetString(bytes);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c < 0x80) continue;
                var previous = i > 0 ? text[i - 1] : ' ';
                var inside = i + 1 < text.Length && char.IsLetter(text[i + 1]);
                if (!char.IsLetter(c))
                {
                    // Unassigned bytes decode to a private-use or control character.
                    if (char.IsControl(c) || c is >= '' and <= '' or '?' or '�') { count++; sum -= 60; }
                    continue;
                }
                count++;
                sum += frequencies.GetValueOrDefault(char.ToLowerInvariant(c));
                if (char.IsUpper(c) && char.IsLower(previous)) sum -= 60;
                if (inside && c is 'ς' or 'ם' or 'ן' or 'ך' or 'ף' or 'ץ') sum -= 150;
                if (!inside && char.IsLetter(previous) && c is 'מ' or 'נ' or 'צ') sum -= 80;
            }
        }
        return count == 0 ? 0 : sum / count;
    }

    // ---- Latin ----

    private const string WesternLetters = "éèàáäöüñçåæßíóúêâôîûëïÉÈÀÁÄÖÜÑÇÅØÆÓÍÚÂÊÔ";
    private const string CentralLetters = "áéíóúýäöüçßôëâîÁÉÍÓÚÄÖÜÝłąśżęćńźčřěůžšťďňőűăşţľĺŕđŁŚŻŹĆČŘŠŽŐ";
    private const string TurkishLetters = "çöüâîûéÇÖÜğışİŞĞ";
    private const string BalticLetters = "äöüõéóÄÖÜÕāčēģīķļņšūžąęėįųĀČĒĢĪĶĻŅŠŪŽĄĘĖĮŲ";

    private static int Latin(List<byte[]> strings)
    {
        var best = Western;
        // Another code page must clearly beat Windows-1252.
        var bestScore = LatinScore(strings, Western) + 1.4;
        foreach (var codePage in new[] { 1250, 1254, 1257 })
        {
            if (!HasEvidence(strings, codePage)) continue;
            var score = LatinScore(strings, codePage);
            if (score > bestScore) { best = codePage; bestScore = score; }
        }
        return best;
    }

    /// <summary>A byte that Windows-1252 reads as a symbol or a rare letter inside a word, and this code page as an everyday one.</summary>
    private static bool HasEvidence(List<byte[]> strings, int codePage)
    {
        ReadOnlySpan<byte> telling = codePage switch
        {
            1250 => [0xB3, 0xB9, 0xBF, 0x8C, 0x9C, 0x9F, 0xF8, 0xEC, 0xF9, 0xE8],
            1254 => [0xF0, 0xFE, 0xFD, 0xDD, 0xDE, 0xD0],
            _ => [0xE2, 0xE7, 0xEE, 0xEB, 0xF0, 0xF2, 0xFB, 0xFE],
        };
        var seen = new HashSet<byte>();
        foreach (var bytes in strings)
            for (var i = 0; i < bytes.Length; i++)
                if (telling.Contains(bytes[i]) && !IsSpanishQuestion(bytes, i) && (IsAsciiLetterAt(bytes, i - 1) || IsAsciiLetterAt(bytes, i + 1)))
                    seen.Add(bytes[i]);
        // Baltic shares these bytes with French and Portuguese, so one of them says nothing.
        return seen.Count >= (codePage == 1257 ? 3 : 1);
    }

    /// <summary>An opening question mark (the byte of Polish "ż"): its closing one follows.</summary>
    private static bool IsSpanishQuestion(byte[] bytes, int i) => bytes[i] == 0xBF && bytes.AsSpan(i + 1).Contains((byte)'?');

    private static bool IsAsciiLetterAt(byte[] bytes, int i) => i >= 0 && i < bytes.Length && char.IsAsciiLetter((char)bytes[i]);

    private static double LatinScore(List<byte[]> strings, int codePage)
    {
        var letters = codePage switch { 1250 => CentralLetters, 1254 => TurkishLetters, 1257 => BalticLetters, _ => WesternLetters };
        var encoding = Encoding.GetEncoding(codePage);
        double score = 0;
        // Czech "ě ů" read as "ì ù": the languages that write "á" do not use those two.
        var acute = strings.Any(s => s.AsSpan().Contains((byte)0xE1));
        foreach (var bytes in strings)
        {
            var text = encoding.GetString(bytes);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c < 0x80) continue;
                var before = i > 0 && char.IsLetter(text[i - 1]);
                var after = i + 1 < text.Length && char.IsLetter(text[i + 1]);
                // Italian "è" stands alone; a lone letter of another alphabet is unlikely.
                if (c is '¿' or 'ż' && IsSpanishQuestion(bytes, i)) score += codePage == Western ? 1 : -1;
                else if (letters.Contains(c)) score += codePage != Western && !before && !after && c is 'č' or 'ć' ? -1 : 1;
                else if (c is 'ø' or 'ò' or 'ã' or 'œ') score += 0.5;
                else if (c is 'ì' or 'ù') score += acute ? -1 : after ? 0 : 1;
                else if (char.IsLetter(c)) score -= 0.5;
                else if (before && after && c is not ('’' or '‘' or '´' or '–' or '—' or '…' or '·' or ' ')) score -= 1;
            }
        }
        return score;
    }
}
