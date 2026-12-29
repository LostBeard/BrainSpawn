using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>TJ, 2026-12-27: in a window of 1010 x 651 the second chat ran into "Activity" below it. A display scale of 125 or 150 % leaves the page as much less room as the sizes here say.</summary>
public sealed class SidebarTests(Site site) : IClassFixture<Site>
{
    [Theory]
    [InlineData(2)]
    [InlineData(30)]
    public async Task Nothing_in_the_sidebar_lies_on_something_else(int chats)
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.Page.EvaluateAsync("""
            async count => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                for (let i = 0; i < count; i++) {
                    const file = await (await folder.getFileHandle(`c${i}.json`, { create: true })).createWritable();
                    await file.write(JSON.stringify({ id: `c${i}`, title: `Chat ${i} with a name that is too long`, updated: '2026-12-20T10:00:00Z', messages: [{ role: 'user', text: 'Hello' }] }));
                    await file.close();
                }
            }
            """, chats);
        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator(".chats a")).ToHaveCountAsync(chats);
        foreach (var (width, height, name) in new[] { (1280, 860, "100"), (1024, 688, "125"), (1010, 651, "old"), (853, 573, "150"), (1024, 540, "low"), (1024, 420, "lowest") })
        {
            await app.Page.SetViewportSizeAsync(width, height);
            var wrong = await app.Page.EvaluateAsync<string[]>("""
                async () => {
                    await new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
                    const bar = document.querySelector('.sidebar');
                    // What can be seen of an element: its box, cut by all that roll around it.
                    const seen = e => {
                        let { left, top, right, bottom } = e.getBoundingClientRect();
                        for (let p = e.parentElement; p; p = p.parentElement) if (p === bar || getComputedStyle(p).overflowY !== 'visible') {
                            const b = p.getBoundingClientRect();
                            [left, top, right, bottom] = [Math.max(left, b.left), Math.max(top, b.top), Math.min(right, b.right), Math.min(bottom, b.bottom)];
                        }
                        return { name: e.innerText.trim().slice(0, 30), left, top, right, bottom };
                    };
                    const rows = [...bar.querySelectorAll('.item, h2, .brand')].map(seen).filter(r => r.right - r.left > 1 && r.bottom - r.top > 1);
                    const wrong = [];
                    rows.forEach((a, i) => rows.slice(i + 1).forEach(b => { if (Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1) wrong.push(`${a.name} | ${b.name}`); }));
                    // Everything can be reached: it is in sight, or what it lies in rolls.
                    const last = [...bar.querySelectorAll('.item')].at(-1);
                    last.scrollIntoView({ block: 'nearest' });
                    if (last.getBoundingClientRect().bottom > innerHeight + 1) wrong.push('the last entry cannot be reached');
                    if (![...bar.querySelectorAll('.chats a')].some(a => { const s = seen(a); return s.bottom - s.top > 20; }) && bar.scrollHeight <= bar.clientHeight + 1) wrong.push('no chat can be seen');
                    bar.scrollTop = 0;
                    return wrong;
                }
                """);
            await app.ShotAsync($"sidebar-{chats}-{name}");
            Assert.True(wrong.Length == 0, $"{width} x {height}: {string.Join("; ", wrong)}");
        }
        app.AssertClean();
    }
}
