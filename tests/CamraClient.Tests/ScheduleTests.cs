using System.Text.Json.Nodes;

namespace CamraClient.Tests;

public class ScheduleTests
{
    static readonly DateTime Wed = new(2026, 12, 2, 10, 0, 0);
    static readonly Session S = new() { Mode = "agent", Cwd = @"C:\proj", Model = "camra-gpt" };
    static JsonNode J(string s) => JsonNode.Parse(s)!;
    static long Ms(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();

    [Fact]
    public void A_task_described_by_the_model_never_gets_the_right_to_act_alone()
    {
        var (t, _) = Schedule.Read(J("""{"name":"Résumé","prompt":"Résume le dépôt","kind":"daily","time":"8:00","autoApprove":true}"""), S, Wed);
        Assert.False(t!.AutoApprove);
        Assert.Equal("08:00", t.Time);
        Assert.Equal(@"C:\proj", t.Cwd);
        Assert.Equal(Wed.Date.AddDays(1).AddHours(8), Scheduler.Next(t, Wed));
    }

    [Theory]
    [InlineData("""{"prompt":"","kind":"daily","time":"08:00"}""")]
    [InlineData("""{"prompt":"x","kind":"monthly","time":"08:00"}""")]
    [InlineData("""{"prompt":"x","kind":"daily","time":"25:00"}""")]
    [InlineData("""{"prompt":"x","kind":"daily"}""")]
    [InlineData("""{"prompt":"x","kind":"weekly","time":"08:00","days":["lundi"]}""")]
    [InlineData("""{"prompt":"x","kind":"interval","every_hours":0}""")]
    [InlineData("""{"prompt":"x","kind":"once","time":"08:00","date":"2026-12-02"}""")]
    public void A_wrong_description_is_refused(string args)
    {
        var (t, error) = Schedule.Read(J(args), S, Wed);
        Assert.Null(t);
        Assert.StartsWith("Erreur", error);
    }

    [Fact]
    public void Chosen_days()
    {
        var (t, _) = Schedule.Read(J("""{"prompt":"x","kind":"weekly","time":"09:30","days":["friday","monday"]}"""), S, Wed);
        Assert.Equal([1, 5], t!.Days);
        var friday = new DateTime(2026, 12, 4, 9, 30, 0);
        Assert.Equal(friday, Scheduler.Next(t, Wed));
        Assert.Null(Scheduler.Due(t, Wed.AddDays(1)));
        Assert.Equal(friday, Scheduler.Due(t, friday.AddMinutes(1)));
        t.LastRun = Ms(friday.AddMinutes(1));
        Assert.Equal(new DateTime(2026, 12, 7, 9, 30, 0), Scheduler.Next(t, friday.AddHours(1)));
    }

    [Fact]
    public void A_single_date_runs_once_even_if_the_app_was_closed_at_that_time()
    {
        var (t, _) = Schedule.Read(J("""{"prompt":"x","kind":"once","time":"14:00","date":"2026-12-02"}"""), S, Wed);
        var slot = Wed.Date.AddHours(14);
        Assert.Null(Scheduler.Due(t!, Wed));
        Assert.Equal(slot, Scheduler.Next(t!, Wed));
        Assert.Equal(slot, Scheduler.Due(t!, slot.AddDays(3)));
        t!.LastRun = Ms(slot.AddDays(3));
        Assert.Null(Scheduler.Due(t, slot.AddDays(4)));
        Assert.Null(Scheduler.Next(t, slot.AddDays(4)));
    }

    [Fact]
    public void Not_from_the_web_nor_from_a_task()
    {
        Assert.True(Schedule.Can(S, false));
        Assert.False(Schedule.Can(S, true));
        Assert.False(Schedule.Can(new Session { Mode = "agent", TaskId = "t" }, false));
        Assert.False(Schedule.Can(new Session { Mode = "agent", AutoApprove = true }, false));
        Assert.False(Schedule.Can(new Session { Mode = "chat" }, false));
    }
}
