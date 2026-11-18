using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace GXBRIEL.VPN.Domain.Helpers;

/// <summary>
/// Intelligent resolver that maps server remarks, display names, and endpoints to Country Flag Emojis and ISO-3166 Codes.
/// Supports existing Unicode flags (decoding regional indicator pairs), ISO country codes, English & Russian country names, and major city locations worldwide.
/// </summary>
public static class CountryFlagResolver
{
    private static readonly Regex ExistingEmojiFlagRegex = new(@"\uD83C[\uDDE6-\uDDFF]\uD83C[\uDDE6-\uDDFF]", RegexOptions.Compiled);
    private static readonly Regex LeadingBracketCodeRegex = new(@"^[\[\(]?([A-Za-z]{2})[\]\)\s_\-:]", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> NameToIso = new(StringComparer.OrdinalIgnoreCase)
    {
        // United States
        { "united states", "US" }, { "usa", "US" }, { "america", "US" }, { "сша", "US" }, { "америка", "US" },
        { "new york", "US" }, { "los angeles", "US" }, { "chicago", "US" }, { "miami", "US" }, { "dallas", "US" },
        { "seattle", "US" }, { "silicon valley", "US" }, { "ashburn", "US" }, { "virginia", "US" }, { "california", "US" },
        { "atlanta", "US" }, { "houston", "US" }, { "phoenix", "US" }, { "denver", "US" }, { "boston", "US" },

        // Netherlands
        { "netherlands", "NL" }, { "holland", "NL" }, { "нидерланды", "NL" }, { "голландия", "NL" },
        { "amsterdam", "NL" }, { "амстердам", "NL" }, { "rotterdam", "NL" }, { "haag", "NL" },

        // Germany
        { "germany", "DE" }, { "deutschland", "DE" }, { "германия", "DE" }, { "дойчланд", "DE" },
        { "frankfurt", "DE" }, { "франкфурт", "DE" }, { "berlin", "DE" }, { "берлин", "DE" },
        { "falkenstein", "DE" }, { "nuremberg", "DE" }, { "munich", "DE" }, { "мюнхен", "DE" }, { "dusseldorf", "DE" },

        // United Kingdom
        { "united kingdom", "GB" }, { "great britain", "GB" }, { "uk", "GB" }, { "england", "GB" },
        { "великобритания", "GB" }, { "британия", "GB" }, { "англия", "GB" },
        { "london", "GB" }, { "лондон", "GB" }, { "manchester", "GB" }, { "edinburgh", "GB" },

        // France
        { "france", "FR" }, { "франция", "FR" }, { "paris", "FR" }, { "париж", "FR" }, { "marseille", "FR" }, { "gravelines", "FR" }, { "strasbourg", "FR" },

        // Finland
        { "finland", "FI" }, { "финляндия", "FI" }, { "helsinki", "FI" }, { "хельсинки", "FI" },

        // Sweden
        { "sweden", "SE" }, { "швеция", "SE" }, { "stockholm", "SE" }, { "стокгольм", "SE" },

        // Norway
        { "norway", "NO" }, { "норвегия", "NO" }, { "oslo", "NO" }, { "осло", "NO" },

        // Denmark
        { "denmark", "DK" }, { "дания", "DK" }, { "copenhagen", "DK" }, { "копенгаген", "DK" },

        // Poland
        { "poland", "PL" }, { "польша", "PL" }, { "warsaw", "PL" }, { "варшава", "PL" }, { "krakow", "PL" },

        // Czech Republic / Czechia
        { "czechia", "CZ" }, { "czech republic", "CZ" }, { "czech", "CZ" }, { "чехия", "CZ" }, { "prague", "CZ" }, { "прага", "CZ" },

        // Lithuania
        { "lithuania", "LT" }, { "литва", "LT" }, { "vilnius", "LT" }, { "вильнюс", "LT" }, { "siauliai", "LT" },

        // Latvia
        { "latvia", "LV" }, { "латвия", "LV" }, { "riga", "LV" }, { "рига", "LV" },

        // Estonia
        { "estonia", "EE" }, { "эстония", "EE" }, { "tallinn", "EE" }, { "таллин", "EE" }, { "таллинн", "EE" },

        // Switzerland
        { "switzerland", "CH" }, { "швейцария", "CH" }, { "zurich", "CH" }, { "цюрих", "CH" }, { "geneva", "CH" }, { "женева", "CH" },

        // Austria
        { "austria", "AT" }, { "австрия", "AT" }, { "vienna", "AT" }, { "вена", "AT" },

        // Italy
        { "italy", "IT" }, { "италия", "IT" }, { "milan", "IT" }, { "милан", "IT" }, { "rome", "IT" }, { "рим", "IT" },

        // Spain
        { "spain", "ES" }, { "испания", "ES" }, { "madrid", "ES" }, { "мадрид", "ES" }, { "barcelona", "ES" }, { "барселона", "ES" },

        // Portugal
        { "portugal", "PT" }, { "португалия", "PT" }, { "lisbon", "PT" }, { "лиссабон", "PT" },

        // Belgium
        { "belgium", "BE" }, { "бельгия", "BE" }, { "brussels", "BE" }, { "брюссель", "BE" },

        // Luxembourg
        { "luxembourg", "LU" }, { "люксембург", "LU" },

        // Ireland
        { "ireland", "IE" }, { "ирландия", "IE" }, { "dublin", "IE" }, { "дублин", "IE" },

        // Iceland
        { "iceland", "IS" }, { "исландия", "IS" }, { "reykjavik", "IS" }, { "рейкьявик", "IS" },

        // Greece
        { "greece", "GR" }, { "греция", "GR" }, { "athens", "GR" }, { "афины", "GR" },

        // Cyprus
        { "cyprus", "CY" }, { "кипр", "CY" }, { "nicosia", "CY" }, { "никосия", "CY" }, { "limassol", "CY" },

        // Romania
        { "romania", "RO" }, { "румыния", "RO" }, { "bucharest", "RO" }, { "бухарест", "RO" },

        // Bulgaria
        { "bulgaria", "BG" }, { "болгария", "BG" }, { "sofia", "BG" }, { "софия", "BG" },

        // Hungary
        { "hungary", "HU" }, { "венгрия", "HU" }, { "budapest", "HU" }, { "будапешт", "HU" },

        // Slovakia
        { "slovakia", "SK" }, { "словакия", "SK" }, { "bratislava", "SK" }, { "братислава", "SK" },

        // Slovenia
        { "slovenia", "SI" }, { "словения", "SI" }, { "ljubljana", "SI" }, { "любляна", "SI" },

        // Croatia
        { "croatia", "HR" }, { "хорватия", "HR" }, { "zagreb", "HR" }, { "загреб", "HR" },

        // Serbia
        { "serbia", "RS" }, { "сербия", "RS" }, { "belgrade", "RS" }, { "белград", "RS" },

        // Bosnia and Herzegovina
        { "bosnia", "BA" }, { "босния", "BA" }, { "sarajevo", "BA" }, { "сараево", "BA" },

        // Montenegro
        { "montenegro", "ME" }, { "черногория", "ME" }, { "podgorica", "ME" }, { "подгорица", "ME" },

        // North Macedonia
        { "north macedonia", "MK" }, { "macedonia", "MK" }, { "македония", "MK" }, { "skopje", "MK" },

        // Albania
        { "albania", "AL" }, { "албания", "AL" }, { "tirana", "AL" }, { "тирана", "AL" },

        // Malta
        { "malta", "MT" }, { "мальта", "MT" }, { "valletta", "MT" },

        // Belarus
        { "belarus", "BY" }, { "беларусь", "BY" }, { "белоруссия", "BY" }, { "minsk", "BY" }, { "минск", "BY" },

        // Ukraine
        { "ukraine", "UA" }, { "украина", "UA" }, { "kyiv", "UA" }, { "kiev", "UA" }, { "киев", "UA" }, { "odessa", "UA" }, { "lviv", "UA" },

        // Russia
        { "russia", "RU" }, { "russian federation", "RU" }, { "россия", "RU" }, { "рф", "RU" },
        { "moscow", "RU" }, { "москва", "RU" }, { "spb", "RU" }, { "saint petersburg", "RU" }, { "санкт-петербург", "RU" }, { "новосибирск", "RU" },

        // Turkey
        { "turkey", "TR" }, { "türkiye", "TR" }, { "турция", "TR" }, { "istanbul", "TR" }, { "стамбул", "TR" }, { "ankara", "TR" }, { "анкара", "TR" }, { "izmir", "TR" },

        // Kazakhstan
        { "kazakhstan", "KZ" }, { "казахстан", "KZ" }, { "almaty", "KZ" }, { "алматы", "KZ" }, { "astana", "KZ" }, { "астана", "KZ" },

        // Uzbekistan
        { "uzbekistan", "UZ" }, { "узбекистан", "UZ" }, { "tashkent", "UZ" }, { "ташкент", "UZ" }, { "samarkand", "UZ" },

        // Kyrgyzstan
        { "kyrgyzstan", "KG" }, { "киргизия", "KG" }, { "кыргызстан", "KG" }, { "bishkek", "KG" }, { "бишкек", "KG" },

        // Tajikistan
        { "tajikistan", "TJ" }, { "таджикистан", "TJ" }, { "dushanbe", "TJ" }, { "душанбе", "TJ" },

        // Turkmenistan
        { "turkmenistan", "TM" }, { "туркменистан", "TM" }, { "туркмения", "TM" }, { "ashgabat", "TM" }, { "ашхабад", "TM" },

        // Georgia
        { "georgia", "GE" }, { "грузия", "GE" }, { "tbilisi", "GE" }, { "тбилиси", "GE" }, { "batumi", "GE" },

        // Armenia
        { "armenia", "AM" }, { "армения", "AM" }, { "yerevan", "AM" }, { "ереван", "AM" },

        // Azerbaijan
        { "azerbaijan", "AZ" }, { "азербайджан", "AZ" }, { "baku", "AZ" }, { "баку", "AZ" },

        // Moldova
        { "moldova", "MD" }, { "молдова", "MD" }, { "молдавия", "MD" }, { "chisinau", "MD" }, { "кишинев", "MD" },

        // United Arab Emirates
        { "uae", "AE" }, { "emirates", "AE" }, { "оаэ", "AE" }, { "эмираты", "AE" }, { "dubai", "AE" }, { "дубай", "AE" }, { "abu dhabi", "AE" }, { "абу-даби", "AE" },

        // Israel
        { "israel", "IL" }, { "израиль", "IL" }, { "tel aviv", "IL" }, { "тель-авив", "IL" }, { "jerusalem", "IL" },

        // Iran
        { "iran", "IR" }, { "иран", "IR" }, { "tehran", "IR" }, { "тегеран", "IR" }, { "shiraz", "IR" }, { "isfahan", "IR" },

        // Saudi Arabia
        { "saudi arabia", "SA" }, { "saudi", "SA" }, { "саудовская аравия", "SA" }, { "riyadh", "SA" }, { "эр-рияд", "SA" }, { "jeddah", "SA" },

        // Qatar
        { "qatar", "QA" }, { "катар", "QA" }, { "doha", "QA" }, { "доха", "QA" },

        // Kuwait
        { "kuwait", "KW" }, { "кувейт", "KW" },

        // Oman
        { "oman", "OM" }, { "оман", "OM" }, { "muscat", "OM" },

        // Bahrain
        { "bahrain", "BH" }, { "бахрейн", "BH" }, { "manama", "BH" },

        // Japan
        { "japan", "JP" }, { "япония", "JP" }, { "tokyo", "JP" }, { "токио", "JP" }, { "osaka", "JP" }, { "осака", "JP" },

        // South Korea
        { "korea", "KR" }, { "south korea", "KR" }, { "корея", "KR" }, { "южная корея", "KR" }, { "seoul", "KR" }, { "сеул", "KR" },

        // Singapore
        { "singapore", "SG" }, { "сингапур", "SG" },

        // Hong Kong
        { "hong kong", "HK" }, { "hongkong", "HK" }, { "гонконг", "HK" },

        // Taiwan
        { "taiwan", "TW" }, { "тайвань", "TW" }, { "taipei", "TW" }, { "тайбэй", "TW" },

        // China
        { "china", "CN" }, { "китай", "CN" }, { "кнр", "CN" }, { "shanghai", "CN" }, { "шанхай", "CN" },
        { "beijing", "CN" }, { "пекин", "CN" }, { "shenzhen", "CN" }, { "шэньчжэнь", "CN" }, { "guangzhou", "CN" },

        // India
        { "india", "IN" }, { "индия", "IN" }, { "mumbai", "IN" }, { "муром", "IN" }, { "мумбаи", "IN" }, { "delhi", "IN" }, { "дели", "IN" }, { "bangalore", "IN" },

        // Indonesia
        { "indonesia", "ID" }, { "индонезия", "ID" }, { "jakarta", "ID" }, { "джакарта", "ID" },

        // Malaysia
        { "malaysia", "MY" }, { "малайзия", "MY" }, { "kuala lumpur", "MY" }, { "куала-лумпур", "MY" },

        // Thailand
        { "thailand", "TH" }, { "таиланд", "TH" }, { "bangkok", "TH" }, { "бангкок", "TH" },

        // Vietnam
        { "vietnam", "VN" }, { "вьетнам", "VN" }, { "hanoi", "VN" }, { "ханой", "VN" }, { "ho chi minh", "VN" }, { "сайгон", "VN" },

        // Philippines
        { "philippines", "PH" }, { "филиппины", "PH" }, { "manila", "PH" }, { "манила", "PH" },

        // Pakistan
        { "pakistan", "PK" }, { "пакистан", "PK" }, { "karachi", "PK" }, { "карачи", "PK" }, { "islamabad", "PK" }, { "исламабад", "PK" },

        // Bangladesh
        { "bangladesh", "BD" }, { "бангладеш", "BD" }, { "dhaka", "BD" }, { "дакка", "BD" },

        // Australia
        { "australia", "AU" }, { "австралия", "AU" }, { "sydney", "AU" }, { "сидней", "AU" }, { "melbourne", "AU" }, { "мельбурн", "AU" }, { "brisbane", "AU" }, { "perth", "AU" },

        // New Zealand
        { "new zealand", "NZ" }, { "новая зеландия", "NZ" }, { "auckland", "NZ" }, { "окленд", "NZ" }, { "wellington", "NZ" }, { "веллингтон", "NZ" },

        // Canada
        { "canada", "CA" }, { "канада", "CA" }, { "toronto", "CA" }, { "торонто", "CA" }, { "montreal", "CA" }, { "монреаль", "CA" }, { "vancouver", "CA" }, { "ванкувер", "CA" },

        // Mexico
        { "mexico", "MX" }, { "мексика", "MX" }, { "mexico city", "MX" }, { "мехико", "MX" },

        // Brazil
        { "brazil", "BR" }, { "бразилия", "BR" }, { "sao paulo", "BR" }, { "сан-паулу", "BR" }, { "rio de janeiro", "BR" },

        // Argentina
        { "argentina", "AR" }, { "аргентина", "AR" }, { "buenos aires", "AR" }, { "буэнос-айрес", "AR" },

        // Chile
        { "chile", "CL" }, { "чили", "CL" }, { "santiago", "CL" }, { "сантьяго", "CL" },

        // Colombia
        { "colombia", "CO" }, { "колумбия", "CO" }, { "bogota", "CO" }, { "богота", "CO" },

        // Peru
        { "peru", "PE" }, { "перу", "PE" }, { "lima", "PE" }, { "лима", "PE" },

        // Costa Rica
        { "costa rica", "CR" }, { "коста-рика", "CR" }, { "san jose", "CR" }, { "сан-хосе", "CR" },

        // Panama
        { "panama", "PA" }, { "панама", "PA" },

        // South Africa
        { "south africa", "ZA" }, { "юар", "ZA" }, { "южная африка", "ZA" }, { "johannesburg", "ZA" }, { "йоханнесбург", "ZA" }, { "cape town", "ZA" }, { "кейптаун", "ZA" },

        // Egypt
        { "egypt", "EG" }, { "египет", "EG" }, { "cairo", "EG" }, { "каир", "EG" },

        // Morocco
        { "morocco", "MA" }, { "марокко", "MA" }, { "casablanca", "MA" }, { "касабланка", "MA" },

        // Nigeria
        { "nigeria", "NG" }, { "нигерия", "NG" }, { "lagos", "NG" }, { "лагос", "NG" },

        // Kenya
        { "kenya", "KE" }, { "кения", "KE" }, { "nairobi", "KE" }, { "найроби", "KE" },

        // European Union & Worldwide
        { "european union", "EU" }, { "europe", "EU" }, { "евросоюз", "EU" }, { "европа", "EU" },
        { "united nations", "UN" }, { "global", "UN" }, { "worldwide", "UN" }, { "world", "UN" }, { "всемирный", "UN" },

        // Microstates & Offshore
        { "andorra", "AD" }, { "андорра", "AD" },
        { "monaco", "MC" }, { "монако", "MC" },
        { "liechtenstein", "LI" }, { "лихтенштейн", "LI" },
        { "san marino", "SM" }, { "сан-марино", "SM" },
        { "isle of man", "IM" }, { "остров мэн", "IM" },
        { "jersey", "JE" }, { "джерси", "JE" },
        { "seychelles", "SC" }, { "сейшелы", "SC" },
        { "bahamas", "BS" }, { "багамы", "BS" }
    };

    /// <summary>
    /// Converts a standard 2-letter uppercase ISO country code (e.g. "US", "NL", "UK") into its Unicode Emoji Flag ("🇺🇸", "🇳🇱", "🇬🇧").
    /// </summary>
    public static string FromIsoCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length != 2) return "🌐";
        code = NormalizeIso(code.ToUpperInvariant());
        if (code[0] < 'A' || code[0] > 'Z' || code[1] < 'A' || code[1] > 'Z') return "🌐";

        int first = 0x1F1E6 + (code[0] - 'A');
        int second = 0x1F1E6 + (code[1] - 'A');
        return char.ConvertFromUtf32(first) + char.ConvertFromUtf32(second);
    }

    public static string NormalizeIso(string code)
    {
        if (string.Equals(code, "UK", StringComparison.OrdinalIgnoreCase)) return "GB";
        return code.ToUpperInvariant();
    }

    /// <summary>
    /// Resolves the country flag emoji from remark name, address, or existing emoji.
    /// </summary>
    public static string ResolveFlag(string? remark, string? address = null)
    {
        var text = (remark ?? string.Empty).Trim();

        // 1. If remark already starts with or contains an actual emoji flag, use it
        var emojiMatch = ExistingEmojiFlagRegex.Match(text);
        if (emojiMatch.Success)
        {
            return emojiMatch.Value;
        }

        // 2. Exact 2-letter code
        if (text.Length == 2 && IsValidIsoCode(text))
        {
            return FromIsoCode(text);
        }

        // 3. Check for leading ISO 2-letter code prefix like "NL - ...", "[US]", "(DE)", "CZ "
        var leadingMatch = LeadingBracketCodeRegex.Match(text);
        if (leadingMatch.Success)
        {
            var code = leadingMatch.Groups[1].Value.ToUpperInvariant();
            if (IsValidIsoCode(code))
            {
                return FromIsoCode(code);
            }
        }

        // 4. Check combined text against country dictionary
        var fullTarget = (text + " " + (address ?? string.Empty)).ToLowerInvariant();

        foreach (var (key, iso) in NameToIso)
        {
            if (ContainsWordOrPhrase(fullTarget, key))
            {
                return FromIsoCode(iso);
            }
        }

        return "🌐";
    }

    /// <summary>
    /// Resolves the 2-letter uppercase ISO country code (e.g. "NL", "US", "DE", "CZ", "GB", "EU", "UZ")
    /// for deterministic visual badge rendering across Windows 10/11 and all DPI scales.
    /// Decodes Unicode Regional Indicator flag pairs directly into ASCII ISO codes.
    /// </summary>
    public static string ResolveCountryCode(string? remark, string? address = null)
    {
        var text = (remark ?? string.Empty).Trim();

        // 1. Decode existing Unicode Flag Emoji (e.g. 🇹🇷 -> TR, 🇨🇿 -> CZ, 🇪🇺 -> EU)
        if (TryExtractIsoFromEmoji(text, out var emojiIso) && IsValidIsoCode(emojiIso))
        {
            return NormalizeIso(emojiIso);
        }

        // 2. Exact 2-letter code
        if (text.Length == 2 && IsValidIsoCode(text))
        {
            return NormalizeIso(text);
        }

        // 3. Leading bracket/prefix code [US], (DE), "NL - "
        var leadingMatch = LeadingBracketCodeRegex.Match(text);
        if (leadingMatch.Success)
        {
            var code = leadingMatch.Groups[1].Value.ToUpperInvariant();
            if (IsValidIsoCode(code))
            {
                return NormalizeIso(code);
            }
        }

        // 4. City, Country name in English/Russian
        var fullTarget = (text + " " + (address ?? string.Empty)).ToLowerInvariant();
        foreach (var (key, iso) in NameToIso)
        {
            if (ContainsWordOrPhrase(fullTarget, key))
            {
                return NormalizeIso(iso);
            }
        }

        return "GX";
    }

    /// <summary>
    /// Converts a Unicode Regional Indicator flag pair (e.g. 🇺🇸) to its 2-letter ASCII ISO equivalent ("US").
    /// </summary>
    public static bool TryExtractIsoFromEmoji(string text, out string iso)
    {
        var match = ExistingEmojiFlagRegex.Match(text);
        if (match.Success && match.Value.Length >= 4)
        {
            try
            {
                int c1 = char.ConvertToUtf32(match.Value, 0);
                int c2 = char.ConvertToUtf32(match.Value, 2);
                if (c1 >= 0x1F1E6 && c1 <= 0x1F1FF && c2 >= 0x1F1E6 && c2 <= 0x1F1FF)
                {
                    char l1 = (char)('A' + (c1 - 0x1F1E6));
                    char l2 = (char)('A' + (c2 - 0x1F1E6));
                    iso = $"{l1}{l2}";
                    return true;
                }
            }
            catch
            {
                // Fallthrough on malformed surrogate pairs
            }
        }
        iso = string.Empty;
        return false;
    }

    /// <summary>
    /// Strips duplicate leading country codes or raw flags from display name if desired for clean typography.
    /// </summary>
    public static string CleanDisplayName(string remark)
    {
        if (string.IsNullOrWhiteSpace(remark)) return "Сервер";
        var cleaned = remark.Trim();

        // Strip leading existing flag emoji if present so it doesn't display twice
        var emojiMatch = ExistingEmojiFlagRegex.Match(cleaned);
        if (emojiMatch.Success && emojiMatch.Index == 0)
        {
            cleaned = cleaned.Substring(emojiMatch.Length).Trim();
        }

        return string.IsNullOrWhiteSpace(cleaned) ? remark : cleaned;
    }

    private static bool ContainsWordOrPhrase(string text, string phrase)
    {
        if (phrase.Length <= 3)
        {
            if (!text.Contains(phrase, StringComparison.OrdinalIgnoreCase)) return false;
            // For short codes (like USA, UAE, UK, US, NL, DE, EU, UN), use word boundary matching
            return Regex.IsMatch(text, $@"\b{Regex.Escape(phrase)}\b", RegexOptions.IgnoreCase);
        }
        return text.Contains(phrase, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsValidIsoCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length != 2) return false;
        var upper = code.ToUpperInvariant();
        return upper[0] >= 'A' && upper[0] <= 'Z' && upper[1] >= 'A' && upper[1] <= 'Z';
    }

    private static readonly Dictionary<string, string> IsoToRussianName = new(StringComparer.OrdinalIgnoreCase)
    {
        { "US", "США" },
        { "GB", "Великобритания" },
        { "DE", "Германия" },
        { "NL", "Нидерланды" },
        { "FR", "Франция" },
        { "FI", "Финляндия" },
        { "SE", "Швеция" },
        { "NO", "Норвегия" },
        { "DK", "Дания" },
        { "PL", "Польша" },
        { "CZ", "Чехия" },
        { "LT", "Литва" },
        { "LV", "Латвия" },
        { "EE", "Эстония" },
        { "CH", "Швейцария" },
        { "AT", "Австрия" },
        { "ES", "Испания" },
        { "IT", "Италия" },
        { "TR", "Турция" },
        { "UA", "Украина" },
        { "KZ", "Казахстан" },
        { "MD", "Молдова" },
        { "CA", "Канада" },
        { "SG", "Сингапур" },
        { "JP", "Япония" },
        { "KR", "Южная Корея" },
        { "HK", "Гонконг" },
        { "TW", "Тайвань" },
        { "AU", "Австралия" },
        { "AE", "ОАЭ" },
        { "IL", "Израиль" },
        { "RU", "Россия" },
        { "IN", "Индия" },
        { "BR", "Бразилия" },
        { "RO", "Румыния" },
        { "BG", "Болгария" },
        { "HU", "Венгрия" },
        { "SK", "Словакия" },
        { "RS", "Сербия" },
        { "GE", "Грузия" },
        { "AM", "Армения" },
        { "AZ", "Азербайджан" },
        { "UZ", "Узбекистан" },
        { "KG", "Кыргызстан" },
        { "EU", "Европа" },
        { "GX", "Другие" }
    };

    public static string GetCountryName(string? isoCode)
    {
        if (string.IsNullOrWhiteSpace(isoCode) || isoCode == "XX" || isoCode == "GX") return "Другие";
        var norm = NormalizeIso(isoCode);
        return IsoToRussianName.TryGetValue(norm, out var name) ? name : norm;
    }
}
