using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.Market;

namespace ProfitFox.Tests.Unit.Application.Services.Market;

/// <summary>
///     Change redesign-pair-page, review of group 6: the answers kept for the page of a pair leave the memory once they are
///     out of time, not only past the most the memory holds — the keys of the pages of the charts grow with every page.
/// </summary>
public sealed class AnswerMemoryTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 22, 14, 37, 0, TimeSpan.Zero);

    [Test]
    public async Task An_answer_out_of_time_leaves_the_memory_on_the_next_read_far_below_the_most()
    {
        var clock = new FakeTimeProvider(Now);
        var memory = new AnswerMemory(clock);
        await memory.Get("a", TimeSpan.FromSeconds(60), () => Task.FromResult(1), null, CancellationToken.None);
        await memory.Get("b", TimeSpan.FromSeconds(10), () => Task.FromResult(2), null, CancellationToken.None);

        clock.Advance(TimeSpan.FromSeconds(11));
        await memory.Get("c", TimeSpan.FromSeconds(60), () => Task.FromResult(3), null, CancellationToken.None);

        Assert.That(memory.Keys, Is.EquivalentTo(new[] { "a", "c" }), "b is out of time, a is not");
        Assert.That(memory.Most, Is.GreaterThan(100));
    }

    [Test]
    public async Task A_kept_answer_is_read_again_from_the_memory_and_one_out_of_time_from_its_read()
    {
        var clock = new FakeTimeProvider(Now);
        var memory = new AnswerMemory(clock);
        int reads = 0;
        Task<int> Read() => Task.FromResult(++reads);

        int first = await memory.Get("a", TimeSpan.FromSeconds(60), Read, null, CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(59));
        int kept = await memory.Get("a", TimeSpan.FromSeconds(60), Read, null, CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(2));
        int again = await memory.Get("a", TimeSpan.FromSeconds(60), Read, null, CancellationToken.None);

        Assert.That((first, kept, again), Is.EqualTo((1, 1, 2)));
    }

    // The most stays as a guard: past it the oldest answers go, even in time.
    [Test]
    public async Task Past_the_most_the_oldest_answers_leave_the_memory()
    {
        var clock = new FakeTimeProvider(Now);
        var memory = new AnswerMemory(clock, most: 3);
        foreach (string key in new[] { "a", "b", "c", "d" })
        {
            await memory.Get(key, TimeSpan.FromSeconds(60), () => Task.FromResult(key), null, CancellationToken.None);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.That(memory.Keys, Is.EquivalentTo(new[] { "b", "c", "d" }));
    }

    // Review of group 11: a read is started outside the lock of the memory — the part of a read before its first wait does
    // not hold the answers of other keys, on another thread. The other key is awaited while the first read is still held:
    // the test waits for signals, not for a time (closing review of group 11).
    [Test]
    public async Task A_read_that_blocks_before_its_first_wait_does_not_hold_another_key()
    {
        var memory = new AnswerMemory(TimeProvider.System);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task<int> slow = Task.Run(() => memory.Get("slow", TimeSpan.FromMinutes(1), () =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return Task.FromResult(1);
        }, null, CancellationToken.None));
        Assert.That(started.Wait(TimeSpan.FromSeconds(30)), Is.True);

        Task<int> other = Task.Run(() => memory.Get("other", TimeSpan.FromMinutes(1), () => Task.FromResult(2), null, CancellationToken.None));
        bool came = await Task.WhenAny(other, Task.Delay(TimeSpan.FromSeconds(20))) == other;
        release.Set();

        Assert.That(came, Is.True, "the other key waited for the lock of the first read");
        Assert.That(await other, Is.EqualTo(2));
        Assert.That(await slow, Is.EqualTo(1));
    }

    // Closing review of group 11: a read under way for more than 2 minutes is out of time — the next request starts a new
    // read and does not wait for the old one; the memory tells the oldest read under way and its age.
    [Test]
    public async Task A_read_under_way_for_more_than_2_minutes_is_left_and_read_again()
    {
        var clock = new FakeTimeProvider(Now);
        var memory = new AnswerMemory(clock);
        var never = new TaskCompletionSource<int>();

        Task<int> first = memory.Get("spot", TimeSpan.FromMinutes(1), () => never.Task, null, CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.That(memory.Oldest(), Is.EqualTo(("spot", TimeSpan.FromSeconds(30))));
        clock.Advance(TimeSpan.FromSeconds(91));
        int second = await memory.Get("spot", TimeSpan.FromMinutes(1), () => Task.FromResult(7), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(second, Is.EqualTo(7));
        Assert.That(first.IsCompleted, Is.False);
        Assert.That(memory.Oldest(), Is.Null, "the read left is not one under way any more");
    }
}
