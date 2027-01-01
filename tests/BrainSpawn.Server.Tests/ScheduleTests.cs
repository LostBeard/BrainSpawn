using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

public sealed class ScheduleTests
{
    static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"); // summer time from 2027-03-28 2:00 to 2027-10-31 3:00
    static DateTimeOffset T(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    static DateTime Wall(string text) => DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    static Schedule Daily(string at, params DayOfWeek[] on) => new(Schedule.Kind.Days, Wall("2027-01-01 " + at), on.Length > 0 ? [.. on] : null);
    static ScheduledTask Task(Schedule when, string since, string? last = null) => new(new('a', 32), "News", "What is new?", when, Since: T(since), Last: last is null ? null : T(last));

    [Theory]
    [InlineData("2027-01-04T06:59+01:00", "2027-01-04T07:00+01:00")]
    [InlineData("2027-01-04T07:00+01:00", "2027-01-05T07:00+01:00")] // not the same one again
    [InlineData("2027-01-04T23:30-05:00", "2027-01-05T07:00+01:00")] // it is 5:30 in Berlin then
    [InlineData("2027-03-27T12:00+01:00", "2027-03-28T07:00+02:00")] // after a night of 23 hours
    [InlineData("2027-10-30T12:00+02:00", "2027-10-31T07:00+01:00")]
    public void Every_day_at_a_time(string after, string next) => Assert.Equal(T(next), Daily("07:00").Next(T(after), Berlin));

    [Fact]
    public void On_chosen_days()
    {
        var some = Daily("18:00", DayOfWeek.Monday, DayOfWeek.Thursday);
        Assert.Equal(T("2027-01-04T18:00+01:00"), some.Next(T("2027-01-01T12:00+01:00"), Berlin)); // from Friday to Monday
        Assert.Equal(T("2027-01-07T18:00+01:00"), some.Next(T("2027-01-04T18:00+01:00"), Berlin));
        Assert.Equal(T("2027-01-08T18:00+01:00"), Daily("18:00", DayOfWeek.Friday).Next(T("2027-01-01T18:00+01:00"), Berlin)); // a week later
    }

    [Fact]
    public void A_time_that_summer_time_leaves_out_or_brings_twice_comes_once()
    {
        var night = Daily("02:30");
        Assert.Equal(T("2027-03-28T03:30+02:00"), night.Next(T("2027-03-27T12:00+01:00"), Berlin));
        Assert.Equal(T("2027-03-29T02:30+02:00"), night.Next(T("2027-03-28T03:30+02:00"), Berlin));
        Assert.Equal(T("2027-10-31T02:30+02:00"), night.Next(T("2027-10-30T12:00+02:00"), Berlin));
        Assert.Equal(T("2027-11-01T02:30+01:00"), night.Next(T("2027-10-31T02:30+02:00"), Berlin));
    }

    [Fact]
    public void Once_and_every_few_hours()
    {
        var once = new Schedule(Schedule.Kind.Once, Wall("2027-01-04 09:15"));
        Assert.Equal(T("2027-01-04T09:15+01:00"), once.Next(T("2027-01-01T00:00+01:00"), Berlin));
        Assert.Null(once.Next(T("2027-01-04T09:15+01:00"), Berlin));
        var often = new Schedule(Schedule.Kind.Hours, Wall("2027-03-27 20:00"), Every: 6);
        Assert.Equal(T("2027-03-27T20:00+01:00"), often.Next(T("2027-03-01T00:00+01:00"), Berlin));
        Assert.Equal(T("2027-03-28T03:00+02:00"), often.Next(T("2027-03-27T20:00+01:00"), Berlin)); // six hours, and not what the clock says
        Assert.Equal(T("2027-03-28T09:00+02:00"), often.Next(T("2027-03-28T04:00+02:00"), Berlin));
    }

    [Fact]
    public void What_was_missed_is_done_once_and_what_was_switched_off_not_at_all()
    {
        var now = T("2027-01-10T12:00+01:00");
        var missed = Task(Daily("07:00"), "2027-01-01T12:00+01:00", "2027-01-05T07:01+01:00");
        Assert.Equal(T("2027-01-06T07:00+01:00"), missed.Due(now, Berlin)); // the computer was off for days: it is due now
        Assert.Equal(T("2027-01-11T07:00+01:00"), (missed with { Last = now }).Due(now, Berlin)); // and after that as always
        Assert.Equal(T("2027-01-11T07:00+01:00"), (missed with { Since = now }).Due(now, Berlin)); // it was switched on a moment ago
        Assert.Null((missed with { On = false }).Due(now, Berlin));
        Assert.Equal(T("2027-01-11T07:00+01:00"), (missed with { Last = T("2027-06-01T07:00+02:00") }).Due(now, Berlin)); // the clock was wrong then
    }

    [Fact]
    public void What_cannot_be_used_is_said()
    {
        var good = Task(Daily("07:00"), "2027-01-01T12:00+01:00");
        Assert.Null(good.Problem());
        Assert.NotNull(ScheduledTask.Checked(good));
        Assert.Equal("Give it a name.", (good with { Name = " " }).Problem());
        Assert.Equal("Write what should be asked.", (good with { Ask = "" }).Problem());
        Assert.Equal("Choose at least one day.", (good with { When = good.When with { On = [] } }).Problem());
        Assert.Contains("hours", new Schedule(Schedule.Kind.Hours, default).Problem());
        Assert.Null(ScheduledTask.Checked(good with { Id = "../a" }));
        Assert.Null(ScheduledTask.Checked(good with { When = null! }));
        Assert.Null(ScheduledTask.Checked(good with { When = new((Schedule.Kind)9, default) }));
    }
}
