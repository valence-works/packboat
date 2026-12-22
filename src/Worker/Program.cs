using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;

var builder = WebApplication.CreateBuilder(args);
builder.AddPortalInfrastructure(typeof(DispatchOperationHandler).Assembly);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<ContainerRegistryReleases>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .RedactLoggedHeaders(_ => true)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
if (builder.Configuration["Azure:BatchEndpoint"] is { Length: > 0 } batch)
{
    if (builder.Configuration.GetValue<bool>("Azure:WaitForPlanPoolRelease") &&
        builder.Configuration["Portal:Database"] != "SqlServer")
        throw new InvalidOperationException("Set Portal:Database to SqlServer for single-pool Azure Batch admission.");

    var endpoint = new Uri(batch.TrimEnd('/') + "/");
    if (endpoint.Scheme != Uri.UriSchemeHttps || !endpoint.IdnHost.EndsWith(".batch.azure.com", StringComparison.Ordinal) ||
        endpoint.UserInfo.Length > 0 || endpoint.AbsolutePath != "/" || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0)
        throw new InvalidOperationException("Set Azure:BatchEndpoint to the Azure Batch HTTPS account endpoint.");
    if (builder.Configuration["Azure:BlobServiceEndpoint"] is not { Length: > 0 })
        throw new InvalidOperationException("Set Azure:BlobServiceEndpoint for Batch jobs.");
    builder.Services.AddHttpClient<AzureBatchRunner>(client =>
    {
        client.BaseAddress = endpoint;
        client.Timeout = TimeSpan.FromSeconds(45);
    }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
    builder.Services.AddTransient<IRunnerClient>(sp => sp.GetRequiredService<AzureBatchRunner>());
}
else
{
    var runner = builder.Configuration["Runner:Endpoint"] ?? throw new InvalidOperationException("Set Runner:Endpoint.");
    var token = builder.Configuration["Runner:Token"] ?? throw new InvalidOperationException("Set Runner:Token.");
    if (builder.Environment.IsDevelopment() && Uri.TryCreate(runner, UriKind.Absolute, out var local) && local.Scheme == "http" && local.IsLoopback)
    {
        builder.Services.AddHttpClient<MonitoringRunnerClient>(client =>
        {
            client.BaseAddress = local;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            client.Timeout = TimeSpan.FromSeconds(75);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        builder.Services.AddHostedService<MonitoringExecutionService>();
        builder.Services.AddHttpClient(nameof(RolloutPermissionService), client =>
        {
            client.BaseAddress = local;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            client.Timeout = TimeSpan.FromSeconds(12);
        }).RedactLoggedHeaders(_ => true)
          .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        builder.Services.AddHostedService<RolloutPermissionService>();
    }
    builder.Services.AddHttpClient<RunnerClient>(client =>
    {
        client.BaseAddress = new Uri(runner);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.Timeout = TimeSpan.FromSeconds(12);
    });
    if (builder.Configuration["Cloud:PulumiBackend"] is { Length: > 0 })
        builder.Services.AddTransient<IRunnerClient, ManagedPublicationRunner>();
    else builder.Services.AddTransient<IRunnerClient>(sp => sp.GetRequiredService<RunnerClient>());
}
if (builder.Configuration["Azure:BatchEndpoint"] is { Length: > 0 } || builder.Configuration["Cloud:PulumiBackend"] is { Length: > 0 })
{
    builder.Services.AddHttpClient<AzurePublisher>().RedactLoggedHeaders(_ => true)
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
    builder.Services.AddHostedService<AzurePublicationService>();
}
builder.Services.AddSingleton(new DispatchFailpoint(builder.Environment.IsDevelopment()
    ? builder.Configuration["Testing:PauseDispatchFile"] : null));
builder.Services.AddHostedService<RunnerReconciliation>();
builder.Services.AddHostedService<StablePromotionService>();
if (builder.Configuration["Cloud:PulumiBackend"] is { Length: > 0 })
{
    builder.Services.AddSingleton<PulumiRegistryStacks>();
    builder.Services.AddHttpClient<AzureCloudProvider>(client => client.Timeout = TimeSpan.FromSeconds(30))
        .RedactLoggedHeaders(_ => true)
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
    builder.Services.AddSingleton<ICloudProvider>(sp => sp.GetRequiredService<AzureCloudProvider>());
    builder.Services.AddHostedService<CloudOperationService>();
}

var app = builder.Build();
app.MapGet("/health", (PortalDb db, CancellationToken ct) =>
    db.Database.CanConnectAsync(ct));
app.Run();
