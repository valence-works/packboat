using System.Collections.Concurrent;
using System.Threading.Channels;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// One permit per dispatch. No permission survives a timeout, retry or process restart.
internal sealed class RolloutPermissions
{
    private sealed record Pending(RolloutCheck Check, TaskCompletionSource<bool> Reply);
    private readonly ConcurrentDictionary<Guid, Pending> waiting = new();
    private readonly Channel<RolloutCheck> queue = Channel.CreateBounded<RolloutCheck>(128);

    internal async Task<bool> AllowedAsync(Guid org, Guid operation, RolloutApproval approval, CancellationToken ct)
    {
        var check = new RolloutCheck(Guid.NewGuid(), org, operation, approval);
        var pending = new Pending(check, new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!waiting.TryAdd(check.Request, pending)) return false;
        try
        {
            if (!queue.Writer.TryWrite(check)) return false;
            return await pending.Reply.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        catch (TimeoutException) { return false; }
        finally { waiting.TryRemove(check.Request, out _); }
    }

    internal async Task<IResult> NextAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            while (await queue.Reader.WaitToReadAsync(limit.Token))
                if (queue.Reader.TryRead(out var check) && waiting.ContainsKey(check.Request))
                    return Results.Ok(check);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return Results.NoContent();
    }

    internal IResult Answer(RolloutAnswer answer) =>
        waiting.TryGetValue(answer.Check.Request, out var item) && item.Check == answer.Check &&
        item.Reply.TrySetResult(answer.Allowed) ? Results.Ok() : Results.Conflict();
}
