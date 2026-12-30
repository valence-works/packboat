using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;
using Pulumi.Automation;
using Xunit;

namespace Packboat.Tests.Hosting;

public sealed class AzureEnvironmentNamesTests
{
    private static readonly Guid Id = Guid.Parse("0a1b2c3d-0000-0000-0000-000000000000");

    [Theory]
    [InlineData("Staging", "pb-staging-0a1b2c3d")]
    [InlineData("QA / Europe (west)", "pb-qa-europe-we-0a1b2c3d")]
    [InlineData("--Production  2026--", "pb-production-2-0a1b2c3d")]
    [InlineData("Acceptance-test", "pb-acceptance-t-0a1b2c3d")]
    [InlineData("twelve chars yes", "pb-twelve-chars-0a1b2c3d")]
    [InlineData("生产", "pb-env-0a1b2c3d")]
    public void The_vault_name_follows_Azures_rules(string environment, string expected)
    {
        var vault = AzureEnvironmentNames.For(environment, Id).Vault;
        Assert.Equal(expected, vault);
        Assert.Matches("^(?!.*--)[a-z][a-z0-9-]{1,22}[a-z0-9]$", vault);
    }

    [Fact]
    public void Environments_with_the_same_name_get_different_resources() =>
        Assert.NotEqual(AzureEnvironmentNames.For("Staging", Id), AzureEnvironmentNames.For("Staging", Guid.NewGuid()));

    [Theory]
    [InlineData("""{"oid":"11111111-1111-1111-1111-111111111111","idtyp":"app"}""", false)]
    [InlineData("""{"oid":"11111111-1111-1111-1111-111111111111","scp":"user_impersonation"}""", true)]
    public void The_access_token_tells_who_the_connection_is(string claims, bool user) =>
        Assert.Equal(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), user),
            AzurePrincipal.FromToken($"e30.{Convert.ToBase64String(Encoding.UTF8.GetBytes(claims)).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.signature"));
}

public sealed class AzureEnvironmentStateTests
{
    private const string Id = "/subscriptions/s/resourceGroups/g/providers/Microsoft.App/managedEnvironments/pb-staging";

    [Fact]
    public async Task It_waits_until_Azure_is_done()
    {
        var states = new Queue<string>(["InProgress", "Waiting", "Succeeded"]);
        Assert.True(await State(() => states.Dequeue()).SettleAsync(Id, new Credential(), TestContext.Current.CancellationToken));
        Assert.Empty(states);
        Assert.False(await State(() => null).SettleAsync(Id, new Credential(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task It_tells_what_to_do_with_a_failed_environment()
    {
        var error = await Assert.ThrowsAsync<CloudOperationException>(() =>
            State(() => "Failed").SettleAsync(Id, new Credential(), TestContext.Current.CancellationToken));
        Assert.Contains("pb-staging. Delete it in the Azure portal", error.Message);
        Assert.EndsWith("Azure says: No capacity.", error.Message);
    }

    private static AzureEnvironmentState State(Func<string?> next) => new(new(new RoutingHandler(request =>
    {
        Assert.Equal(Id, request.RequestUri!.AbsolutePath);
        return next() is { } state
            ? new(System.Net.HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(new { id = Id, properties = new { provisioningState = state, deploymentErrors = "No capacity." } }) }
            : new(System.Net.HttpStatusCode.NotFound);
    })), TimeSpan.Zero);

    private sealed class Credential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) => new("simulated", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct) => new(GetToken(context, ct));
    }
}

/// <summary>
/// Runs the real Pulumi engine and Azure Native provider against a simulated Azure.
/// Needs the <c>pulumi</c> command. Set PACKBOAT_REQUIRE_PULUMI to fail instead of skip when it is missing.
/// </summary>
public sealed class AzureEnvironmentStackTests : IAsyncLifetime
{
    private static readonly Guid Deployer = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Portal = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly AzureCloudScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "packboat-test", "westeurope", null, false, null, new(Guid.NewGuid(), Portal));
    private readonly CloudConnection connection = new(Guid.NewGuid(), Guid.NewGuid(), "Test", "azure", Scope);
    private readonly EnvironmentProvisionInput input = new("Staging", Guid.NewGuid());
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("packboat-azure-");
    private SimulatedAzure azure = null!;
    private PulumiStacks stacks = null!;

    public async ValueTask InitializeAsync()
    {
        if (!HasPulumi())
        {
            Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PACKBOAT_REQUIRE_PULUMI")), "The pulumi command is missing.");
            // A skipped test isn't disposed.
            directory.Delete();
            Assert.Skip("Install the pulumi command to run this test.");
        }
        azure = await SimulatedAzure.StartAsync(directory.FullName);
        stacks = new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Cloud:PulumiBackend"] = "file://" + directory.CreateSubdirectory("state").FullName, ["Cloud:PulumiPassphrase"] = "test"
        }).Build());
    }

    [Fact]
    public async Task An_approved_plan_creates_the_environment_once_and_leaves_container_apps_alone()
    {
        var ct = TestContext.Current.CancellationToken;
        var (plan, summary) = await stacks.PreviewAsync(Stack(), ct);
        Assert.Empty(azure.Writes);
        var names = AzureEnvironmentNames.For(input.Name, input.EnvironmentId);
        Assert.Contains(new("Container Apps environment", names.Environment), summary.NewResources!);
        Assert.Contains(new("Key Vault for secrets", names.Vault), summary.NewResources!);
        // The engine counts its own stack record too. Everything Azure gets must be described to the reviewer.
        Assert.Equal(summary.Changes["Create"] - 1, summary.NewResources!.Count);
        Assert.DoesNotContain("simulated-secret", plan);

        var operation = Guid.NewGuid();
        var result = AzureEnvironmentStack.Read(await stacks.ApplyAsync(Stack(), operation, plan, ct));
        Assert.Equal(names.EnvironmentId(Scope), result.EnvironmentId);
        Assert.Equal("calm-sea.westeurope.simulated.example", result.Domain);
        Assert.Equal(SimulatedAzure.AppsClient, result.AppsIdentityClientId);
        Assert.Equal(summary.NewResources!.Count, azure.Resources.Count);

        var environment = azure.Resources[result.EnvironmentId]["properties"]!;
        Assert.Equal("azure-monitor", (string?)environment["appLogsConfiguration"]!["destination"]);
        Assert.Equal(result.NetworkId + "/subnets/apps", (string?)environment["vnetConfiguration"]!["infrastructureSubnetId"]);
        Assert.True((bool?)azure.Resources.Single(row => row.Key.EndsWith("/vaults/" + names.Vault, StringComparison.Ordinal)).Value["properties"]!["enableRbacAuthorization"]);
        // All permissions stay inside this environment's vault: apps read, the connection and the hosted portal write.
        var assignments = azure.Resources.Where(row => row.Key.Contains("/roleAssignments/")).ToArray();
        Assert.All(assignments, row => Assert.Contains($"/vaults/{names.Vault}/providers/Microsoft.Authorization/", row.Key));
        var grants = assignments.Select(row => row.Value["properties"]!);
        Assert.Equal(new[] { (Deployer, "b86a8fe4-44ce-4948-aee5-eccb2c155cd7"), (Portal, "b86a8fe4-44ce-4948-aee5-eccb2c155cd7"),
            (SimulatedAzure.AppsPrincipal, "4633458b-17de-408a-b874-0445c86b69e6") }.Order(), grants.Select(grant => (Guid.Parse((string)grant["principalId"]!), ((string)grant["roleDefinitionId"]!).Split('/')[^1])).Order());

        // Neither the saved plan nor Pulumi's state may hold a credential.
        foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
            Assert.DoesNotContain("simulated-secret", await File.ReadAllTextAsync(file.FullName, ct));

        // An app from the rollout, running on a newer image than Pulumi has ever seen.
        azure.Writes.Clear();
        var app = result.EnvironmentId.Replace("managedEnvironments/" + names.Environment, "containerApps/web");
        azure.Resources[app] = new() { ["id"] = app, ["properties"] = new JsonObject { ["image"] = "web:2" } };
        // A worker that lost its connection after Pulumi finished repeats the same request.
        Assert.Equal(result, AzureEnvironmentStack.Read(await stacks.ApplyAsync(Stack(), operation, plan, ct)));
        var (_, again) = await stacks.PreviewAsync(Stack(), ct);
        Assert.Empty(again.NewResources!);
        Assert.Equal(["Same"], again.Changes.Keys);
        Assert.Empty(azure.Writes);
        Assert.Equal("web:2", (string?)azure.Resources[app]["properties"]!["image"]);
    }

    [Fact]
    public async Task A_database_server_is_added_later_without_touching_what_exists()
    {
        var ct = TestContext.Current.CancellationToken;
        await RunAsync(ct);
        var before = azure.Resources.Keys.ToArray();
        azure.Writes.Clear();
        var (plan, summary) = await stacks.PreviewAsync(Stack(postgres: true), ct);
        Assert.Equal(["DNS link", "Identity for database setup", "Permission", "PostgreSQL server", "Private DNS zone", "Subnet for databases"], summary.NewResources!.Select(row => row.Kind).Order(StringComparer.Ordinal));
        azure.Refuse = "/administrators/";
        await Assert.ThrowsAsync<CloudOperationException>(() => stacks.ApplyAsync(Stack(postgres: true), Guid.NewGuid(), plan, ct));
        azure.Refuse = null;
        (plan, _) = await stacks.PreviewAsync(Stack(postgres: true), ct);
        var result = AzureEnvironmentStack.Read(await stacks.ApplyAsync(Stack(postgres: true), Guid.NewGuid(), plan, ct), postgres: true);
        Assert.Empty(azure.Writes.Intersect(before, StringComparer.OrdinalIgnoreCase));

        var names = AzureEnvironmentNames.For(input.Name, input.EnvironmentId);
        Assert.Equal(new(names.Databases + ".postgres.simulated.example", Resource("/userAssignedIdentities/" + names.SetupIdentity)["id"]!.ToString(), SimulatedAzure.AppsClient, names.SetupIdentity), result.Databases);
        var server = Resource("/flexibleServers/", "/administrators/")["properties"]!;
        Assert.Null(server["administratorLoginPassword"]);
        Assert.Equal(result.NetworkId + "/subnets/databases", (string?)server["network"]!["delegatedSubnetResourceId"]);

        // Packboat allows passwords after this, and Azure adds storage when it runs out. Neither may block a later plan.
        server["authConfig"]!["passwordAuth"] = "Enabled";
        server["administratorLogin"] = "packboat_admin";
        server["storage"]!["storageSizeGB"] = 64;
        Assert.Equal(["Same"], (await stacks.PreviewAsync(Stack(postgres: true), ct)).Summary.Changes.Keys);
    }

    [Fact]
    public async Task A_refused_resource_gives_a_reason_and_the_next_attempt_continues()
    {
        var ct = TestContext.Current.CancellationToken;
        azure.Refuse = "/managedEnvironments/";
        var (plan, first) = await stacks.PreviewAsync(Stack(), ct);
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => stacks.ApplyAsync(Stack(), Guid.NewGuid(), plan, ct));
        Assert.StartsWith("Container Apps environment: ", error.Message);
        Assert.Contains("The simulated Azure refused this resource.", error.Message);
        var created = azure.Resources.Count;
        Assert.InRange(created, 1, first.NewResources!.Count - 1);

        azure.Refuse = null;
        azure.Writes.Clear();
        var second = await RunAsync(ct);
        Assert.Equal(first.NewResources.Count - created, second.NewResources!.Count);
        Assert.Equal(second.NewResources.Count, azure.Writes.Count);
        Assert.Equal(first.NewResources.Count, azure.Resources.Count);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, "/managedEnvironments/")]
    [InlineData(false, "/vaults/")]
    public async Task A_stopped_worker_leaves_a_run_that_can_continue(bool samePlan, string? unreadable)
    {
        var ct = TestContext.Current.CancellationToken;
        var (operation, plan, summary) = await InterruptAsync(ct);
        if (unreadable is not null)
        {
            azure.Unreadable = unreadable;
            Assert.Contains("doesn't let you read this", (await Assert.ThrowsAsync<CloudOperationException>(() => stacks.PreviewAsync(Stack(), ct))).Message);
            azure.Unreadable = null;
        }
        if (samePlan) await stacks.ApplyAsync(Stack(), operation, plan, ct);
        else await RunAsync(ct);
        Assert.Equal(summary.NewResources!.Count, azure.Resources.Count);
        Assert.Equal(azure.Writes.Distinct().Count(), azure.Writes.Count);
        var (_, again) = await stacks.PreviewAsync(Stack(), ct);
        Assert.Equal(["Same"], again.Changes.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_made_in_Azure_after_an_interruption_is_refused(bool samePlan)
    {
        var ct = TestContext.Current.CancellationToken;
        var (operation, plan, _) = await InterruptAsync(ct);
        Resource("/subnets/")["properties"]!["addressPrefix"] = "10.40.8.0/23";
        azure.Writes.Clear();
        var error = await Assert.ThrowsAsync<CloudOperationException>(() =>
            samePlan ? stacks.ApplyAsync(Stack(), operation, plan, ct) : stacks.PreviewAsync(Stack(), ct));
        Assert.Contains(samePlan ? "changed after the plan was made" : "would change existing infrastructure", error.Message);
        Assert.DoesNotContain(azure.Writes, id => id.Contains("/subnets/"));
    }

    [Fact]
    public async Task A_change_made_in_Azure_to_a_finished_environment_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await RunAsync(ct);
        Resource("/vaults/")["properties"]!["enableRbacAuthorization"] = false;
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => stacks.PreviewAsync(Stack(), ct));
        Assert.Contains("would change existing infrastructure", error.Message);
    }

    [Fact]
    public async Task A_worker_that_stopped_before_it_created_anything_does_not_block_the_next_attempt()
    {
        var ct = TestContext.Current.CancellationToken;
        var (plan, summary) = await stacks.PreviewAsync(Stack(), ct);
        // Pulumi takes this lock first and removes it when it is done.
        var locks = directory.CreateSubdirectory($"state/.pulumi/locks/organization/{Stack().Project}/{Stack().Name}");
        await File.WriteAllTextAsync(Path.Combine(locks.FullName, Guid.NewGuid() + ".json"),
            """{"pid":1,"username":"packboat","hostname":"stopped","timestamp":"2026-12-25T12:00:00Z"}""", ct);
        await stacks.ApplyAsync(Stack(), Guid.NewGuid(), plan, ct);
        Assert.Equal(summary.NewResources!.Count, azure.Resources.Count);
    }

    [Fact]
    public async Task An_environment_that_Azure_failed_to_create_can_be_deleted_and_created_again()
    {
        var ct = TestContext.Current.CancellationToken;
        azure.Creation = "Failed";
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(ct));
        Assert.Contains("ran out of capacity", error.Message);
        Assert.True(azure.Resources.Remove(azure.Resources.Keys.Single(id => id.Split('/')[^2] == "managedEnvironments"), out _));

        azure.Creation = "Succeeded";
        Assert.Equal(["Container Apps environment", "Log forwarding"], (await RunAsync(ct)).NewResources!.Select(row => row.Kind).Order());
    }

    [Fact]
    public async Task Resources_deleted_outside_Packboat_are_created_again()
    {
        var ct = TestContext.Current.CancellationToken;
        azure.Refuse = "/managedEnvironments/";
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(ct));
        azure.Refuse = null;
        azure.Resources.Clear();
        Assert.Equal((await RunAsync(ct)).NewResources!.Count, azure.Resources.Count);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task A_preview_that_loses_the_engine_runs_once_more(bool reached, int failures)
    {
        var program = new Unconnected(failures, reached);
        var preview = stacks.PreviewAsync(program.Stack, TestContext.Current.CancellationToken);
        if (failures == 1) Assert.Equal([new("Part", "one")], (await preview).Summary.NewResources!);
        else await Assert.ThrowsAnyAsync<Exception>(() => preview);
        Assert.Equal(2, program.Runs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_change_that_loses_the_engine_runs_once_more_unless_it_got_to_a_resource(bool reached)
    {
        var ct = TestContext.Current.CancellationToken;
        var (plan, _) = await stacks.PreviewAsync(new Unconnected(0).Stack, ct);
        var program = new Unconnected(1, reached);
        var apply = stacks.ApplyAsync(program.Stack, Guid.NewGuid(), plan, ct);
        if (reached) await Assert.ThrowsAnyAsync<Exception>(() => apply);
        else await apply;
        Assert.Equal(reached ? 1 : 2, program.Runs);
    }

    [Fact]
    public async Task An_engine_can_get_the_port_of_a_stopped_one()
    {
        // As if a stopped engine had used each port. Nothing answers on the port of this connection.
        using var broken = GrpcChannel.ForAddress("http://127.0.0.1:1");
        await Assert.ThrowsAnyAsync<Exception>(() => broken.ConnectAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        Assert.Equal(2, PulumiStacks.Connections.Length);
        foreach (var port in Enumerable.Range(1024, 65536 - 1024))
        {
            PulumiStacks.Connections[0]["127.0.0.1:" + port] = broken;
            PulumiStacks.Connections[1]["127.0.0.1:" + port] = new Lazy<GrpcChannel>(() => broken);
        }
        var program = new Unconnected(0);
        await stacks.PreviewAsync(program.Stack, TestContext.Current.CancellationToken);
        Assert.Equal(1, program.Runs);
    }

    [Fact]
    public async Task A_command_keeps_its_connections_when_another_one_starts()
    {
        var ct = TestContext.Current.CancellationToken;
        var (plan, _) = await stacks.PreviewAsync(new Unconnected(0).Stack, ct);
        var (runs, other) = (0, new Unconnected(0));
        var program = PulumiFn.Create(async () =>
        {
            runs++;
            // The whole other command runs before this one uses its engine.
            await stacks.PreviewAsync(other.Stack with { Name = "other" }, ct);
            // Without a limit this never ends when the registration fails.
            await new Part("one").Registered.WaitAsync(TimeSpan.FromMinutes(1), ct);
        });
        await stacks.ApplyAsync(new Unconnected(0).Stack with { Program = program }, Guid.NewGuid(), plan, ct);
        Assert.Equal((1, 1), (runs, other.Runs));
    }

    [Fact]
    public async Task A_change_that_the_engine_refuses_runs_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var (plan, _) = await stacks.PreviewAsync(new Unconnected(0).Stack, ct);
        var program = new Unconnected(0, part: "two");
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => stacks.ApplyAsync(program.Stack, Guid.NewGuid(), plan, ct));
        Assert.Contains("changed after the plan was made", error.Message);
        Assert.Equal(1, program.Runs);
    }

    /// <summary>A program with one resource. Its first runs fail like a broken connection to the engine, before or after that resource.</summary>
    private sealed class Unconnected(int failures, bool reached = false, string part = "one")
    {
        public int Runs { get; private set; }

        public PulumiStack Stack => new("connection", "test", "test", PulumiFn.Create(async () =>
        {
            var fails = ++Runs <= failures;
            var resource = !fails || reached ? new Part(part) : null;
            // Without a failure Pulumi waits for the resource itself. This wait would never end for a refused one.
            if (fails && reached) await resource!.Registered.WaitAsync(TimeSpan.FromMinutes(1));
            if (fails) throw new RpcException(new Status(StatusCode.Unavailable, "Error connecting to subchannel.", new SocketException()));
        }), new() { ["PULUMI_SKIP_UPDATE_CHECK"] = "true" }) { Resources = new Dictionary<string, PulumiResource> { [part] = new("Part", part, part) } };
    }

    private sealed class Part : Pulumi.ComponentResource
    {
        private readonly TaskCompletionSource registered = new();

        public Part(string name) : base("packboat:test:Part", name) => Urn.Apply(urn => { registered.SetResult(); return urn; });

        public Task Registered => registered.Task;
    }

    private JsonObject Resource(string id, string except = "/roleAssignments/") => azure.Resources.Single(row => row.Key.Contains(id) && !row.Key.Contains(except)).Value;

    /// <summary>Stops the worker while Azure creates the Container Apps environment. Azure finishes without it.</summary>
    private async Task<(Guid Operation, string Plan, CloudPreview Summary)> InterruptAsync(CancellationToken ct)
    {
        azure.Creation = "InProgress";
        var operation = Guid.NewGuid();
        var (plan, summary) = await stacks.PreviewAsync(Stack(), ct);
        using var worker = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = stacks.ApplyAsync(Stack(), operation, plan, worker.Token);
        Assert.Same(azure.CreationStarted, await Task.WhenAny(azure.CreationStarted, run));
        await worker.CancelAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => run);

        foreach (var row in azure.Resources.Values.Where(row => (string?)row["properties"]?["provisioningState"] == "InProgress"))
            row["properties"]!["provisioningState"] = "Succeeded";
        azure.Creation = "Succeeded";
        return (operation, plan, summary);
    }

    private async Task<CloudPreview> RunAsync(CancellationToken ct)
    {
        var (plan, summary) = await stacks.PreviewAsync(Stack(), ct);
        await stacks.ApplyAsync(Stack(), Guid.NewGuid(), plan, ct);
        return summary;
    }

    private PulumiStack Stack(bool postgres = false) => AzureEnvironmentStack.For(connection, input with { Postgres = postgres }, new(Deployer, IsUser: false), new()
    {
        ["ARM_SUBSCRIPTION_ID"] = Scope.SubscriptionId.ToString(), ["ARM_TENANT_ID"] = Scope.TenantId.ToString(),
        ["ARM_CLIENT_ID"] = Scope.ClientId.ToString(), ["ARM_CLIENT_SECRET"] = "simulated-secret",
        ["ARM_METADATA_HOSTNAME"] = azure.Host, ["ARM_ENVIRONMENT"] = "simulated", ["ARM_DISABLE_INSTANCE_DISCOVERY"] = "true",
        ["SSL_CERT_FILE"] = azure.CertificateFile, ["NO_PROXY"] = "localhost", ["PULUMI_SKIP_UPDATE_CHECK"] = "true"
    });

    private static bool HasPulumi()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("pulumi", "version") { RedirectStandardOutput = true })!;
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        if (azure is not null) await azure.DisposeAsync();
        directory.Delete(recursive: true);
    }
}
