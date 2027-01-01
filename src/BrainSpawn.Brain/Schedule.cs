namespace BrainSpawn.Brain;

/// <summary>When something is done by itself. All times are those of the clock on the wall.</summary>
/// <param name="From">The time. For <see cref="Kind.Once"/> and <see cref="Kind.Hours"/> with its day, for <see cref="Kind.Days"/> only the time of day counts.</param>
/// <param name="On">The days of the week. Null: every day.</param>
/// <param name="Every">In hours, for <see cref="Kind.Hours"/>.</param>
public sealed record Schedule(Schedule.Kind How, DateTime From, List<DayOfWeek>? On = null, int Every = 0)
{
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Kind>))]
    public enum Kind { Once, Days, Hours }

    public const int MostHours = 24 * 7;

    /// <summary>Why it cannot be used, for the user. Null: it can.</summary>
    public string? Problem() => How switch
    {
        Kind.Once => null,
        Kind.Days => On is { Count: 0 } ? "Choose at least one day." : On?.Exists(d => !Enum.IsDefined(d)) == true ? "There is no such day." : null,
        Kind.Hours => Every is >= 1 and <= MostHours ? null : $"Choose 1 to {MostHours} hours.",
        _ => "This kind of schedule isn't known here.",
    };

    /// <summary>The first time after this one. Null: there is none.</summary>
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone)
    {
        if (Problem() is not null) return null;
        switch (How)
        {
            case Kind.Once:
                return At(From, zone) is var once && once > after ? once : null;
            case Kind.Hours:
                // Hours that have passed, and not those on the clock: with summer time a day has 23 or 25 of them.
                var (first, step) = (At(From, zone), TimeSpan.FromHours(Every));
                return TimeZoneInfo.ConvertTime(first > after ? first : first + step * (Math.Floor((after - first) / step) + 1), zone);
            default:
                var today = TimeZoneInfo.ConvertTime(after, zone).Date;
                for (var d = 0; d <= 8; d++) // today's may be over, and a week later it is the same day
                    if (today.AddDays(d) is var day && On?.Contains(day.DayOfWeek) != false && At(day + From.TimeOfDay, zone) is var at && at > after) return at;
                return null;
        }
    }

    /// <summary>In spring an hour is left out: what was planned within it comes an hour later. In autumn one comes twice: then the first one counts.</summary>
    static DateTimeOffset At(DateTime wall, TimeZoneInfo zone)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) return TimeZoneInfo.ConvertTime(new DateTimeOffset(wall, zone.GetUtcOffset(wall.AddHours(-3))), zone);
        return new(wall, zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall));
    }
}

/// <summary>A question that is asked by itself at certain times. See Plans/scheduled-tasks.md.</summary>
/// <param name="Id">32 hexadecimal digits. Also the name of its file.</param>
/// <param name="Ask">What is asked.</param>
/// <param name="Assistant">The id of the one who answers. Null: the model alone does.</param>
/// <param name="Model">Its name. Null: the one of the assistant, or else the usual one.</param>
/// <param name="Allowed">The names of the tools that may be used although nobody is there to be asked. The others that ask first are refused.</param>
/// <param name="Since">When it was made, changed or switched on. What would have been due before that does not count.</param>
/// <param name="Last">When it ran the last time.</param>
public sealed record ScheduledTask(string Id, string Name, string Ask, Schedule When, bool On = true, string? Assistant = null, string? Model = null, List<string>? Allowed = null, DateTimeOffset Since = default, DateTimeOffset? Last = null)
{
    public const int LongestName = 60, LongestAsk = 20_000;

    /// <summary>When it is done so much later than planned, its result says so.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromMinutes(10);

    /// <summary>What another version or a curious user may have stored. Null when it is none.</summary>
    public static ScheduledTask? Checked(ScheduledTask? read) => read is { Name: not null, Ask: not null, When: not null } && Brain.Assistant.IsId(read.Id) && read.Problem() is null
        ? read with { Allowed = read.Allowed is { Count: > 0 } some ? [.. some.Where(t => t is not null)] : null } : null;

    /// <summary>What is wrong with it, for the user. Null: nothing.</summary>
    public string? Problem() =>
        string.IsNullOrWhiteSpace(Name) ? "Give it a name." : Name.Length > LongestName ? $"The name can have {LongestName} characters at most."
        : string.IsNullOrWhiteSpace(Ask) ? "Write what should be asked." : Ask.Length > LongestAsk ? $"The question can have {LongestAsk:N0} characters at most."
        : When.Problem();

    /// <summary>
    /// When it is to run next. This lies in the past when the computer was off or asleep then: it runs at once, and only once, however often it was missed. Null: never again, or it is switched off.
    /// </summary>
    /// <param name="now">The clock may have been turned back since the last time. Then the task does not wait until that time comes again.</param>
    public DateTimeOffset? Due(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!On) return null;
        var after = Last is { } last && last > Since ? last : Since;
        return When.Next(after > now ? now : after, zone);
    }
}
