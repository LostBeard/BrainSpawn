using BrainSpawn.Brain;

namespace BrainSpawn.Web.Brain;

/// <summary>What the user has made and is making, for all pages that show it.</summary>
public sealed class Library(IWorkshop workshop)
{
    bool _following;

    public event Action? Changed;

    /// <summary>In work, waiting, or failed.</summary>
    public List<Making> Making { get; private set; } = [];

    /// <summary>The newest first. Null: not known yet.</summary>
    public List<Creation>? Made { get; private set; }

    /// <summary>Why they could not be read.</summary>
    public string? Problem { get; private set; }

    public bool NeedsPage => workshop.NeedsPage;

    /// <summary>What was typed on the Create page and not made yet. It is there again when the user comes back to that page.</summary>
    public string Text { get; set; } = "";
    public string? Voice { get; set; }

    public async Task LookAsync()
    {
        try { ((Making, Made), Problem) = (await workshop.LookAsync(), null); }
        catch (Exception ex) { Problem = ex.Message; }
        Changed?.Invoke();
        if (Busy) _ = FollowAsync();
    }

    bool Busy => Making.Exists(m => m.State.Error is null);

    /// <summary>It is made without this page's doing, so it asks until everything is done.</summary>
    async Task FollowAsync()
    {
        if (_following) return;
        _following = true;
        while (Busy)
        {
            await Task.Delay(500);
            await LookAsync();
        }
        _following = false;
    }

    public async Task StartAsync(Creation wish)
    {
        await workshop.StartAsync(wish);
        await LookAsync();
    }

    public async Task StopAsync(string id)
    {
        await workshop.StopAsync(id);
        await LookAsync();
    }

    public async Task DeleteAsync(Creation made)
    {
        await workshop.DeleteAsync(made.Id);
        await LookAsync();
    }

    public Task<string> AddressAsync(Creation made) => workshop.AddressAsync(made);
}
