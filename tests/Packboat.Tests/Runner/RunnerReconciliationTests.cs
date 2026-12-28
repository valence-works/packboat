using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Runner;

public sealed class RunnerReconciliationTests : IAsyncLifetime
{
    private readonly string file = Path.Combine(Path.GetTempPath(), $"packboat-{Guid.NewGuid():N}.db");
    private readonly SimulatedRunner runner = new();
    private ServiceProvider services = null!;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_operation_that_didnt_reach_the_runner_is_sent_again()
    {
        var waiting = await SaveAsync(OperationStatus.Queued, age: TimeSpan.FromMinutes(1));
        // The queue is still busy with this one.
        var fresh = await SaveAsync(OperationStatus.Queued, age: TimeSpan.Zero);
        runner.Down = true;
        await LookAsync();
        Assert.Equal(OperationStatus.Queued, (await ReadAsync(waiting)).Status);

        runner.Down = false;
        await LookAsync();
        Assert.Equal([waiting], runner.Jobs);
        var sent = await ReadAsync(waiting);
        Assert.Equal((OperationStatus.Submitted, waiting.ToString("N")), (sent.Status, sent.ExternalExecutionId));
        Assert.Equal(OperationStatus.Queued, (await ReadAsync(fresh)).Status);
    }

    [Fact]
    public async Task A_runner_that_lost_an_operation_gets_it_again()
    {
        var lost = await SaveAsync(OperationStatus.Running, age: TimeSpan.FromMinutes(5));
        await LookAsync();
        await LookAsync();
        Assert.Equal([lost], runner.Jobs);
        Assert.Equal(OperationStatus.Running, (await ReadAsync(lost)).Status);
    }

    [Fact]
    public async Task One_broken_operation_doesnt_keep_the_others_waiting()
    {
        var (unreadable, waiting) = (await SaveAsync(OperationStatus.Queued, age: TimeSpan.FromMinutes(2), input: "{}"), await SaveAsync(OperationStatus.Queued, age: TimeSpan.FromMinutes(1)));
        var (odd, running) = (await SaveAsync(OperationStatus.Submitted, age: TimeSpan.FromMinutes(4)), await SaveAsync(OperationStatus.Submitted, age: TimeSpan.FromMinutes(3), execution: null));
        runner.Odd = odd;
        runner.Jobs.Add(running);
        await LookAsync();
        Assert.Equal([running, waiting], runner.Jobs);
        Assert.Equal((OperationStatus.Queued, OperationStatus.Submitted), ((await ReadAsync(unreadable)).Status, (await ReadAsync(waiting)).Status));
        Assert.Equal((OperationStatus.Submitted, OperationStatus.Running), ((await ReadAsync(odd)).Status, (await ReadAsync(running)).Status));
    }

    [Fact]
    public async Task An_operation_that_waited_for_hours_isnt_sent_any_more()
    {
        var old = await SaveAsync(OperationStatus.Queued, age: TimeSpan.FromHours(3));
        await LookAsync();
        Assert.Empty(runner.Jobs);
        var ended = await ReadAsync(old);
        Assert.Equal(OperationStatus.Failed, ended.Status);
        Assert.NotNull(ended.CompletedUtc);
        Assert.Contains("more than 2 hours", ended.Error);
        // The queue doesn't send it either.
        var late = await ReadAsync(await SaveAsync(OperationStatus.Queued, age: TimeSpan.FromHours(3)));
        await using var scope = services.CreateAsyncScope();
        await DispatchOperationHandler.Handle(new(late.OrganizationId, late.ProjectId, late.Id), scope.ServiceProvider.GetRequiredService<PortalDb>(), runner, new(null), Stop);
        Assert.Empty(runner.Jobs);
    }

    public async ValueTask InitializeAsync()
    {
        services = new ServiceCollection().AddDbContext<PortalDb, SqlitePortalDb>(options => options.UseSqlite($"Data Source={file};Foreign Keys=False;Pooling=False"))
            .AddSingleton<IRunnerClient>(runner).AddSingleton(new DispatchFailpoint(null)).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PortalDb>().Database.EnsureCreatedAsync(Stop);
    }

    public async ValueTask DisposeAsync()
    {
        await services.DisposeAsync();
        File.Delete(file);
    }

    private async Task LookAsync()
    {
        using var service = new RunnerReconciliation(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<RunnerReconciliation>.Instance);
        await service.ReconcileAsync(Stop);
    }

    private async Task<Guid> SaveAsync(OperationStatus status, TimeSpan age, string? input = null, string? execution = "gone")
    {
        var request = Requests.Build();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        db.Operations.Add(new()
        {
            OrganizationId = request.OrganizationId, ProjectId = request.ProjectId, Id = request.OperationId, PackageId = request.PackageId, Kind = request.Kind, Status = status, InputJson = input ?? PortalJson.Encode(request),
            ExternalExecutionId = status == OperationStatus.Queued ? null : execution ?? request.OperationId.ToString("N"), CreatedUtc = DateTime.UtcNow - age
        });
        await db.SaveChangesAsync(Stop);
        return request.OperationId;
    }

    private async Task<Operation> ReadAsync(Guid id)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PortalDb>().Operations.AsNoTracking().SingleAsync(row => row.Id == id, Stop);
    }

    private sealed class SimulatedRunner : IRunnerClient
    {
        public List<Guid> Jobs { get; } = [];
        public bool Down { get; set; }
        /// <summary>Its answer can't be read.</summary>
        public Guid Odd { get; set; }

        public Task<RunnerReply> CreateOrGetAsync(OperationInput input, CancellationToken ct)
        {
            if (Down) throw new HttpRequestException("Connection refused");
            Jobs.Add(input.OperationId);
            return Task.FromResult(new RunnerReply(input.OperationId.ToString("N"), "Accepted"));
        }

        public Task<RunnerReply> GetAsync(Operation operation, CancellationToken ct) => operation.Id == Odd ? throw new InvalidDataException("The runner returned no result.") : Jobs.Contains(operation.Id)
            ? Task.FromResult(new RunnerReply(operation.Id.ToString("N"), "Running")) : throw new HttpRequestException("Unknown", null, HttpStatusCode.NotFound);
    }
}
