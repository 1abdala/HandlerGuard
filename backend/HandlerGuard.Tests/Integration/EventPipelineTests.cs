using HandlerGuard.Api.Services;
using HandlerGuard.Core.Simulation;
using Microsoft.Extensions.Options;

namespace HandlerGuard.Tests.Integration;

/// <summary>The event pipeline's "everything raised so far has been handled" signal, without the HTTP layer.</summary>
public class EventPipelineTests
{
    private static SimulationHost NewHost() => new(Options.Create(new SimulationOptions()), TimeProvider.System);

    private static async Task<bool> Completes(Task t, TimeSpan within) => await Task.WhenAny(t, Task.Delay(within)) == t;

    [Fact]
    public async Task Nothing_is_pending_on_a_fresh_host()
    {
        var host = NewHost();
        Assert.True(await host.WaitUntilHandledAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_raised_event_holds_callers_back_until_it_has_been_drained_AND_handled()
    {
        var host = NewHost();
        host.Start(); // raises SimulationStarted: queued, not yet recorded by anyone

        var waiting = host.WaitUntilHandledAsync(TimeSpan.FromSeconds(20));
        Assert.False(await Completes(waiting, TimeSpan.FromMilliseconds(150)), "raised but not drained");

        var events = host.DrainEvents();
        Assert.NotEmpty(events);
        Assert.False(await Completes(waiting, TimeSpan.FromMilliseconds(150)), "drained but handlers still running");

        host.EndHandling(events.Count);
        Assert.True(await Completes(waiting, TimeSpan.FromSeconds(5)));
        Assert.True(await waiting);
    }

    [Fact]
    public async Task Waiting_gives_up_with_false_when_the_recording_loop_never_runs()
    {
        var host = NewHost();
        host.Start();
        Assert.False(await host.WaitUntilHandledAsync(TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task Events_raised_while_others_are_being_handled_keep_the_pipeline_busy()
    {
        var host = NewHost();
        host.Start();
        var first = host.DrainEvents(); // being handled
        host.Pause(); // a NEW event while the first batch is in flight

        var waiting = host.WaitUntilHandledAsync(TimeSpan.FromSeconds(20));
        host.EndHandling(first.Count);
        Assert.False(await Completes(waiting, TimeSpan.FromMilliseconds(150)), "the second batch is still unhandled");

        var second = host.DrainEvents();
        Assert.NotEmpty(second);
        host.EndHandling(second.Count);
        Assert.True(await waiting);
    }

    [Fact]
    public async Task Concurrent_producers_and_a_consumer_always_end_with_every_event_accounted_for()
    {
        var host = NewHost();
        using var stop = new CancellationTokenSource();
        var handled = 0;
        var consumer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var batch = host.DrainEvents();
                await Task.Yield();
                Interlocked.Add(ref handled, batch.Count);
                host.EndHandling(batch.Count);
            }
        });

        var producers = Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
        {
            // Commands race on one shared engine, so some are refused (Resume without Pause...). Those raise no event;
            // the accepted ones are what the pipeline has to account for.
            Action[] commands = [host.Start, host.Pause, host.Resume, host.Reset];
            for (var i = 0; i < 150; i++)
            {
                foreach (var command in commands)
                {
                    try
                    {
                        command();
                    }
                    catch (HandlerGuard.Core.Common.DomainException)
                    {
                    }
                }
            }
        }));
        await Task.WhenAll(producers);

        var drained = await host.WaitUntilHandledAsync(TimeSpan.FromSeconds(20));
        stop.Cancel();
        await consumer;

        Assert.True(drained, "the pipeline must go idle once every producer has finished");
        Assert.True(handled > 0);
        Assert.Empty(host.DrainEvents());
    }
}
