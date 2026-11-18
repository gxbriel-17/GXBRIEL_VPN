using GXBRIEL.VPN.Domain.Helpers;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class CountryFlagResolverTests
{
    [Theory]
    [InlineData("US", "🇺🇸")]
    [InlineData("USA - High Speed", "🇺🇸")]
    [InlineData("🇺🇸 United States 01", "🇺🇸")]
    [InlineData("[US] Fast Server", "🇺🇸")]
    [InlineData("US_NewYork_01", "🇺🇸")]
    [InlineData("DE Frankfurt #12", "🇩🇪")]
    [InlineData("Germany 01", "🇩🇪")]
    [InlineData("NL Netherlands-4758", "🇳🇱")]
    [InlineData("Amsterdam Cloud", "🇳🇱")]
    [InlineData("Нидерланды VIP", "🇳🇱")]
    [InlineData("UK-7435", "🇬🇧")]
    [InlineData("London Edge", "🇬🇧")]
    [InlineData("France Paris", "🇫🇷")]
    [InlineData("Finland Helsinki", "🇫🇮")]
    [InlineData("Sweden Stockholm", "🇸🇪")]
    [InlineData("Poland Warsaw", "🇵🇱")]
    [InlineData("Czechia-2432", "🇨🇿")]
    [InlineData("LT Lithuania-9700", "🇱🇹")]
    [InlineData("CL Chile-9120", "🇨🇱")]
    [InlineData("Emirates-2668", "🇦🇪")]
    [InlineData("Kazakhstan Almaty", "🇰🇿")]
    [InlineData("Ташкент VIP-01", "🇺🇿")]
    [InlineData("Uzbekistan Fast", "🇺🇿")]
    [InlineData("Belgium Brussels", "🇧🇪")]
    [InlineData("Luxembourg Server", "🇱🇺")]
    [InlineData("Denmark Copenhagen", "🇩🇰")]
    [InlineData("New Zealand Auckland", "🇳🇿")]
    [InlineData("South Africa Cape Town", "🇿🇦")]
    [InlineData("Mexico City Premium", "🇲🇽")]
    [InlineData("Iran Tehran VLESS", "🇮🇷")]
    [InlineData("China Shanghai Reality", "🇨🇳")]
    [InlineData("🇪🇺 Europe SuperFast", "🇪🇺")]
    [InlineData("Japan Tokyo 01", "🇯🇵")]
    [InlineData("Singapore 01", "🇸🇬")]
    [InlineData("Turkey Istanbul", "🇹🇷")]
    [InlineData("Switzerland Zurich", "🇨🇭")]
    [InlineData("Generic Node Without Country", "🌐")]
    public void ResolveFlag_AccuratelyIdentifies_CountryEmoji(string input, string expectedFlag)
    {
        var flag = CountryFlagResolver.ResolveFlag(input);
        Assert.Equal(expectedFlag, flag);
    }

    [Theory]
    [InlineData("🇹🇷 Turkey-10G", "TR")]
    [InlineData("🇨🇿 Czechia-2432", "CZ")]
    [InlineData("🇪🇺 EU Server", "EU")]
    [InlineData("🇺🇸 US-West", "US")]
    [InlineData("Ташкент 100M", "UZ")]
    [InlineData("Brussels Node", "BE")]
    [InlineData("Auckland Core", "NZ")]
    [InlineData("Unknown Node", "GX")]
    public void ResolveCountryCode_AccuratelyResolves_IsoCodes(string input, string expectedIso)
    {
        var code = CountryFlagResolver.ResolveCountryCode(input);
        Assert.Equal(expectedIso, code);
    }

    [Fact]
    public void FromIsoCode_GeneratesExactUnicodeRegionalIndicator()
    {
        Assert.Equal("🇺🇸", CountryFlagResolver.FromIsoCode("US"));
        Assert.Equal("🇩🇪", CountryFlagResolver.FromIsoCode("DE"));
        Assert.Equal("🇳🇱", CountryFlagResolver.FromIsoCode("NL"));
        Assert.Equal("🇷🇺", CountryFlagResolver.FromIsoCode("RU"));
        Assert.Equal("🇺🇿", CountryFlagResolver.FromIsoCode("UZ"));
        Assert.Equal("🇪🇺", CountryFlagResolver.FromIsoCode("EU"));
    }

    [Fact]
    public void TryExtractIsoFromEmoji_DecodesDirectly()
    {
        Assert.True(CountryFlagResolver.TryExtractIsoFromEmoji("🇹🇷 Istanbul", out var tr));
        Assert.Equal("TR", tr);

        Assert.True(CountryFlagResolver.TryExtractIsoFromEmoji("Server [🇬🇧]", out var gb));
        Assert.Equal("GB", gb);

        Assert.False(CountryFlagResolver.TryExtractIsoFromEmoji("Plain Text", out _));
    }

    [Theory]
    [InlineData("🇺🇸 USA-01", "USA-01")]
    [InlineData("Netherlands-4758", "Netherlands-4758")]
    [InlineData("🇩🇪 Frankfurt #1", "Frankfurt #1")]
    public void CleanDisplayName_StripsDuplicateEmoji(string input, string expectedClean)
    {
        var clean = CountryFlagResolver.CleanDisplayName(input);
        Assert.Equal(expectedClean, clean);
    }
}
