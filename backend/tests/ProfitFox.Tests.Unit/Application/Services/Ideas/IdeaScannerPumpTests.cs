using Microsoft.Extensions.Logging;

using ProfitFox.Domain.ValueObjects.Market;

using static ProfitFox.Tests.Unit.Application.Services.Ideas.ScannerRig;

namespace ProfitFox.Tests.Unit.Application.Services.Ideas;

/// <summary>
///     Change add-pump-events, task 3.1: the scanner raises the events of the pump on the closed minutes of its book and writes
///     them on its passes (design.md, decisions 1, 5 and 8; spec pump-events «События при догоне», «Событие — не идея», «Новые
///     настройки и события»). The rule here has a window of an hour and no condition of the turnover, so an hour of minutes is
///     enough: BTCUSDT closes at 100 from 09:00 and at 140 on the minute closed at 11:00.
/// </summary>
public sealed class IdeaScannerPumpTests
{
    private static readonly DateTimeOffset Nine = Ten.AddHours(-1);
    private static readonly DateTimeOffset Eleven = Ten.AddHours(1);
    private static readonly PumpSettings Hour = PumpSettings.Default with { WindowHours = 1, TurnoverUsdt = 0 };

    [Test]
    public async Task The_event_is_written_after_the_pass_with_the_minute_that_met_the_rule()
    {
        var rig = new ScannerRig();
        rig.PumpSettings.Current = Hour;
        await rig.Start();
        await Pump(rig);
        Assert.That(rig.Pumps.Events, Is.Empty, "not before the pass");

        await rig.At(Eleven.AddSeconds(15));

        Assert.That(rig.Pumps.Events, Is.EqualTo(new[] { new PumpEvent("BTCUSDT", Eleven, 140, 0.4m, (59 * 100) + 140) }));
        Assert.That(rig.Log.Entries.Any(entry => entry.Message.Contains("BTCUSDT", StringComparison.Ordinal) && entry.Message.Contains("pump", StringComparison.OrdinalIgnoreCase)), Is.True, "the journal tells the event");
    }

    // Spec «Памп во время простоя».
    [Test]
    public async Task A_pump_while_the_scanner_was_down_gets_the_moment_of_its_minute_after_the_catch_up()
    {
        var rig = new ScannerRig();
        rig.PumpSettings.Current = Hour;
        DateTimeOffset fourteen = Ten.AddHours(4);
        rig.Time.SetUtcNow(Ten.AddHours(5).AddSeconds(5));
        await rig.Start();
        await rig.Minutes("BTCUSDT", fourteen.AddHours(-1), 79, close: 100);
        await rig.Minutes("BTCUSDT", fourteen.AddMinutes(19), 41, close: 140);

        await rig.At(Ten.AddHours(5).AddSeconds(20), quiet: false);

        Assert.That(rig.Pumps.Events.Select(pump => (pump.Symbol, pump.Moment)), Is.EqualTo(new[] { ("BTCUSDT", fourteen.AddMinutes(20)) }));
    }

    // Spec «Повтор минуты»: after a restart the scanner knows the event of the database.
    [Test]
    public async Task After_a_restart_the_minutes_told_again_give_no_second_event()
    {
        var rig = new ScannerRig();
        rig.PumpSettings.Current = Hour;
        var written = new PumpEvent("BTCUSDT", Eleven, 140, 0.4m, 6040);
        rig.Pumps.Events.Add(written);
        await rig.Start();
        await Pump(rig);
        await rig.Minutes("BTCUSDT", Eleven, 5, close: 150);

        await rig.At(Eleven.AddMinutes(5).AddSeconds(15));

        Assert.That(rig.Pumps.Events, Is.EqualTo(new[] { written }));
    }

    [Test]
    public async Task A_failed_write_of_the_events_stops_neither_the_ideas_nor_the_snapshot_and_the_next_pass_writes_the_event()
    {
        var rig = new ScannerRig();
        rig.PumpSettings.Current = Hour;
        await rig.Enable("close-up", "8h");
        await rig.Start();
        rig.Pumps.Failing = true;
        await Pump(rig);

        await rig.At(Eleven.AddSeconds(15));

        Assert.That(rig.Pumps.Events, Is.Empty);
        Assert.That(rig.Ideas.Ideas.Select(idea => idea.Symbol), Is.EqualTo(new[] { "BTCUSDT" }), "the idea of the candle closed at 140");
        Assert.That(rig.Market.Pairs, Is.Not.Empty, "the snapshot");
        Assert.That(rig.Log.Entries.Any(entry => entry.Level == LogLevel.Error && entry.Message.Contains("the pump events", StringComparison.Ordinal)), Is.True);

        rig.Pumps.Failing = false;
        await rig.At(Eleven.AddSeconds(16));

        Assert.That(rig.Pumps.Events.Select(pump => pump.Moment), Is.EqualTo(new[] { Eleven }));
    }

    // Spec «Порог опустили»: the settings saved on the way act on the minutes after the next read.
    [Test]
    public async Task Settings_saved_on_the_way_act_on_the_minute_after_the_next_read()
    {
        var rig = new ScannerRig();
        await rig.Start();
        await rig.Minutes("BTCUSDT", Nine, 119, close: 100);
        rig.PumpSettings.Current = Hour;
        await rig.Minutes("BTCUSDT", Ten.AddMinutes(59), 1, close: 140);
        await rig.At(Eleven.AddSeconds(15));
        Assert.That(rig.Pumps.Events, Is.Empty, "the minute closed at 11:00 came before the read: a window of 6 hours");

        await rig.Minutes("BTCUSDT", Eleven, 1, close: 140);
        await rig.At(Eleven.AddMinutes(1).AddSeconds(15));

        Assert.That(rig.Pumps.Events.Select(pump => pump.Moment), Is.EqualTo(new[] { Eleven.AddMinutes(1) }));
        Assert.That(rig.Log.Entries.Any(entry => entry.Message.Contains("settings of the pump", StringComparison.Ordinal)), Is.True, "the journal tells the change");
    }

    [Test]
    public async Task A_failed_read_of_the_settings_keeps_those_before()
    {
        var rig = new ScannerRig();
        rig.PumpSettings.Current = Hour;
        await rig.Start();
        rig.PumpSettings.Current = Hour with { Enabled = false };
        rig.PumpSettings.Failing = true;
        await Pump(rig);

        await rig.At(Eleven.AddSeconds(15));

        Assert.That(rig.Pumps.Events.Select(pump => pump.Moment), Is.EqualTo(new[] { Eleven }));
        Assert.That(rig.Log.Entries.Any(entry => entry.Level == LogLevel.Error && entry.Message.Contains("the pump settings", StringComparison.Ordinal)), Is.True);
    }

    // Spec «Идей не прибавилось».
    [Test]
    public async Task An_event_is_no_idea()
    {
        var rig = new ScannerRig();
        rig.PumpSettings.Current = Hour;
        await rig.Start();
        await Pump(rig);

        await rig.At(Eleven.AddSeconds(15));

        Assert.That(rig.Pumps.Events, Has.Count.EqualTo(1));
        Assert.That(rig.Ideas.Ideas, Is.Empty);
        Assert.That(rig.Scanner.Open, Is.Empty);
    }

    // BTCUSDT at 100 on the minutes closed from 09:01 to 10:59 and at 140 on the minute closed at 11:00.
    private static async Task Pump(ScannerRig rig)
    {
        await rig.Minutes("BTCUSDT", Nine, 119, close: 100);
        await rig.Minutes("BTCUSDT", Ten.AddMinutes(59), 1, close: 140);
    }
}
