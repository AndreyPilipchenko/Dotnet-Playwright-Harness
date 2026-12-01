using Harness.Tools.Conventions;

namespace Harness.Tools.Tests.Conventions;

/// <summary>The element-locators "Never" list: XPath, styling-class chains, more than four steps.</summary>
public class SelectorsTests
{
    [Theory]
    [InlineData("//div[@id='x']", true)]
    [InlineData("/html/body/div", true)]
    [InlineData("(//button)[2]", true)]
    [InlineData("xpath=//a", true)]
    [InlineData(".btn.btn-primary", true)]
    [InlineData("div.card.active > span", true)]
    [InlineData("nav ul li a span", true)]
    [InlineData("a >> b >> c >> d >> e", true)]
    [InlineData("#email", false)]
    [InlineData("[data-test='username']", false)]
    [InlineData(".shopping_cart_badge", false)]
    [InlineData("nav a[href='/orders']", false)]
    [InlineData("div > ul > li > a", false)]
    [InlineData("[aria-label='a > b c d e']", false)]
    [InlineData("[href='a.b.c']", false)]
    [InlineData("li:has(.a .b .c .d .e)", false)]
    [InlineData("text=Save", false)]
    [InlineData("internal:role=button", false)]
    // Review finding: a non-CSS engine's body is one step, whatever its spaces and dots.
    [InlineData("text=Log in to your account", false)]
    [InlineData("text=Visit shop.example.com", false)]
    [InlineData("#list >> text=Add to cart now please", false)]
    [InlineData("css=.btn.btn-primary", true)]
    [InlineData("#list >> xpath=//li", true)]
    // A selector list is judged per alternative; an escape is one character; ".." is the parent locator.
    [InlineData(".error,.alert", false)]
    [InlineData("h1, h2, h3, h4, h5", false)]
    [InlineData(".error, .btn.btn-primary", true)]
    [InlineData("a b c d e, f", true)]
    [InlineData("[name='a\\'b'] div", false)]
    [InlineData("[name='a\\'b'] a b c d e", true)]
    [InlineData(".a\\.b", false)]
    [InlineData("..", false)]
    [InlineData("../..", false)]
    [InlineData("../div", true)]
    [InlineData("xpath=..", false)]
    [InlineData("XPATH=../..", false)]
    // A class name that comes from an interpolation hole (marked \u0001) is still a class.
    [InlineData("div.card.\u0001", true)]
    public void IsBrittle_MatchesTheNeverList(string selector, bool expected) =>
        Assert.Equal(expected, Selectors.IsBrittle(selector));
}
