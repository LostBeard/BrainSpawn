using System.Text.Json;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Formulas as models write them, in the real page: drawn by the browser, or shown as they were written.</summary>
public class FormulaTests(Site site) : IClassFixture<Site>
{
    const string Answer = """
        The roots of \( ax^2 + bx + c = 0 \) are

        \[
        x_{1,2} = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}
        \]

        1. With $$\sum_{n=1}^{\infty} \frac{1}{n^2} = \frac{\pi^2}{6}$$ and $\lim_{x \to 0} \frac{\sin x}{x} = 1$:

           \[ \int_0^1 x^2 \, dx = \left[ \frac{x^3}{3} \right]_0^1 = \frac{1}{3}. \]

        2. A matrix and cases:

        $$
        A = \begin{pmatrix} 1 & 0 \\ 0 & -1 \end{pmatrix}, \quad |x| = \begin{cases} x & \text{if } x \ge 0 \\ -x & \text{otherwise} \end{cases}
        $$

        \begin{align} stays as it is outside of a formula.

        \[
        \begin{aligned}
        2x + 3 &= 11 \\
        x &= \boxed{4}
        \end{aligned}
        \]

        | Set | Meaning |
        |---|---|
        | $\mathbb{R}^n$ | \(\{ x \mid |x| < 1 \}\) |

        It costs $5, not $10, and `\(x\)` is code. \(\unheardof{x}\) is not known, and \(a + is not finished.

        ```
        \[ x \]
        ```

        \[
        x = 1

        The end was forgotten, and **this** is text.
        """;

    [Theory, InlineData(false), InlineData(true)]
    public async Task Formulas_are_drawn_and_what_is_not_known_stays_as_it_was_written(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var page = app.Page;
        await SaveAsync(app, Answer);
        var prose = page.Locator(".message.assistant > .prose");
        var formulas = prose.Locator("math");
        await Assertions.Expect(formulas).ToHaveCountAsync(9);
        Assert.Equal("http://www.w3.org/1998/Math/MathML", await formulas.First.EvaluateAsync<string>("e => e.namespaceURI"));
        // drawn, and not only there: the root is higher than a letter, the fraction higher than a line
        var heights = await formulas.EvaluateAllAsync<double[]>("all => all.map(e => e.getBoundingClientRect().height)");
        Assert.True(heights[1] > heights[0] * 1.5, $"{heights[1]} and {heights[0]}");
        Assert.All(heights, h => Assert.True(h > 8, $"A formula is {h} high."));
        await Assertions.Expect(prose.Locator("math[display=block]")).ToHaveCountAsync(5);
        await Assertions.Expect(prose.Locator("mtable")).ToHaveCountAsync(3);
        await Assertions.Expect(prose.Locator("td math")).ToHaveCountAsync(2);
        await Assertions.Expect(prose.Locator(".boxed")).ToHaveTextAsync("4");
        var beside = await prose.Locator(".equations mtr").EvaluateAllAsync<double[]>("rows => rows.map(r => r.children[0].lastElementChild.getBoundingClientRect().right)"); // both sides meet at the equals sign
        Assert.Equal(beside[0], beside[1], 1.0);

        var text = await prose.InnerTextAsync();
        Assert.Contains("It costs $5, not $10, and \\(x\\) is code. \\(\\unheardof{x}\\) is not known", text);
        Assert.DoesNotContain("\\frac", text);
        Assert.DoesNotContain("\\sum", text);
        await Assertions.Expect(prose.Locator("pre")).ToContainTextAsync("\\[ x \\]");
        await Assertions.Expect(prose.Locator("p", new() { HasText = "x = 1" })).ToContainTextAsync("\\[");
        await Assertions.Expect(prose.Locator("strong")).ToHaveTextAsync("this");
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "The page is wider than the screen.");
        await app.ShotAsync(phone ? "formulas-phone" : "formulas-desktop");
        await page.Locator(".message.user").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync(phone ? "formulas-top-phone" : "formulas-top-desktop");
    }

    /// <summary>As Dory 2.0 and Qwen3 wrote them on 2026-12-28.</summary>
    [Fact]
    public async Task Each_line_stays_a_line_and_dollar_signs_with_spaces_are_formulas()
    {
        await using var app = await AppRig.OpenAsync(site);
        await SaveAsync(app, """
            apple
            banana
            cherry

            Let the cost of the pen be $ x $ dollars, so $ x + (x + 1) = 1.10 $ and $ \text{the pen} = \frac{0.10}{2} $. The line $ AB $ is long.

            It costs $ 5 and $ 10 there, $ 5 or $ ten here, $ 7 $ 8 in a table, and $ x$ is not closed.

            - one
              and its second line
            - two
            """);
        var prose = app.Page.Locator(".message.assistant > .prose");
        await Assertions.Expect(prose.Locator("math")).ToHaveCountAsync(4);
        var text = (await prose.InnerTextAsync()).ReplaceLineEndings("\n");
        Assert.StartsWith("apple\nbanana\ncherry\n", text);
        Assert.Contains("one\nand its second line\n", text);
        Assert.Contains("It costs $ 5 and $ 10 there, $ 5 or $ ten here, $ 7 $ 8 in a table, and $ x$ is not closed.", text);
        await app.ShotAsync("lines-and-spaced-formulas");
    }

    /// <summary>A model can be talked into writing anything.</summary>
    [Fact]
    public async Task A_formula_brings_no_html_into_the_page_and_cannot_stop_it()
    {
        await using var app = await AppRig.OpenAsync(site);
        var deep = string.Concat(Enumerable.Repeat("\\frac{", 3000));
        await SaveAsync(app, $$"""
            \(<img src=x onerror="window.bad = 1">\) \(\text{<img src=x onerror="window.bad = 1">}\) \(\operatorname{<b>x</b>}\) \(\begin{<b>}\end{<b>}\) \(\unheardof<img src=x onerror="window.bad = 1">\)

            \({{deep}}\)

            \({{new string('{', 5000)}}\)

            \[ <script>window.bad = 1</script> \]

            The end
            """);
        var prose = app.Page.Locator(".message.assistant > .prose");
        await Assertions.Expect(prose).ToContainTextAsync("The end");
        await Assertions.Expect(prose.Locator("img, b, script")).ToHaveCountAsync(0);
        Assert.False(await app.Page.EvaluateAsync<bool>("'bad' in window"));
    }

    static async Task SaveAsync(AppRig app, string answer)
    {
        var page = app.Page;
        await page.EvaluateAsync("""
            async text => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const file = await (await folder.getFileHandle('formulas.json', { create: true })).createWritable();
                await file.write(text);
                await file.close();
            }
            """, JsonSerializer.Serialize(new { id = "formulas", title = "Formulas", updated = "2026-12-20T10:00:00Z", messages = new[] { new { role = "user", text = "Show me formulas" }, new { role = "assistant", text = answer } } }));
        await app.ReloadAsync();
        await page.Locator(".topbar").WaitForAsync();
        if (await page.Locator(".topbar .only-small").IsVisibleAsync()) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".chats a", new() { HasText = "Formulas" }).ClickAsync();
    }
}
