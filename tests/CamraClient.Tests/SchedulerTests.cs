namespace CamraClient.Tests;

public class SchedulerTests
{
    static long Ms(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();

    // a Wednesday, so "weekdays" tasks run
    static readonly DateTime Wed = new(2026, 12, 2);

    [Fact]
    public void Daily_task_is_due_after_its_time_once_per_day()
    {
        var t = new ScheduledTask { Prompt = "x", Kind = "daily", Time = "08:00", CreatedAt = Ms(Wed.AddDays(-1)) };
        Assert.Null(Scheduler.Due(t, Wed.AddHours(7.5)));
        Assert.Equal(Wed.AddHours(8), Scheduler.Due(t, Wed.AddHours(9)));
        t.LastRun = Ms(Wed.AddHours(8).AddMinutes(1));
        Assert.Null(Scheduler.Due(t, Wed.AddHours(23)));
        Assert.Equal(Wed.AddDays(1).AddHours(8), Scheduler.Due(t, Wed.AddDays(1).AddHours(8)));
    }

    [Fact]
    public void A_task_created_after_todays_slot_waits_for_tomorrow()
    {
        var t = new ScheduledTask { Prompt = "x", Kind = "daily", Time = "08:00", CreatedAt = Ms(Wed.AddHours(10)) };
        Assert.Null(Scheduler.Due(t, Wed.AddHours(11)));
        Assert.Equal(Wed.AddDays(1).AddHours(8), Scheduler.Next(t, Wed.AddHours(11)));
    }

    [Fact]
    public void Weekday_tasks_skip_the_weekend()
    {
        var sat = new DateTime(2026, 12, 5);
        var t = new ScheduledTask { Prompt = "x", Kind = "weekdays", Time = "09:00", CreatedAt = Ms(sat.AddDays(-7)) };
        Assert.Null(Scheduler.Due(t, sat.AddHours(10)));
        Assert.Null(Scheduler.Due(t, sat.AddDays(1).AddHours(10)));
        Assert.Equal(sat.AddDays(2).AddHours(9), Scheduler.Next(t, sat.AddHours(10)));
    }

    [Fact]
    public void Interval_tasks_count_from_the_last_run()
    {
        var t = new ScheduledTask { Prompt = "x", Kind = "interval", EveryHours = 2, CreatedAt = Ms(Wed.AddHours(8)) };
        Assert.Null(Scheduler.Due(t, Wed.AddHours(9)));
        Assert.NotNull(Scheduler.Due(t, Wed.AddHours(10)));
        t.LastRun = Ms(Wed.AddHours(10));
        Assert.Null(Scheduler.Due(t, Wed.AddHours(11)));
        Assert.Equal(Wed.AddHours(12), Scheduler.Next(t, Wed.AddHours(11)));
    }

    [Fact]
    public void Disabled_or_empty_tasks_never_run()
    {
        var off = new ScheduledTask { Prompt = "x", Enabled = false, CreatedAt = Ms(Wed.AddDays(-2)) };
        var empty = new ScheduledTask { Prompt = "  ", CreatedAt = Ms(Wed.AddDays(-2)) };
        Assert.Null(Scheduler.Due(off, Wed.AddHours(12)));
        Assert.Null(Scheduler.Due(empty, Wed.AddHours(12)));
        Assert.Null(Scheduler.Next(off, Wed.AddHours(12)));
    }
}
