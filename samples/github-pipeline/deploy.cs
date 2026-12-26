#!/usr/bin/env dotnet
#:package ValenceWorks.Packboat.Client@0.*

using Packboat.Client;

// Puts one package into a new image, and deploys the application with it: dotnet run deploy.cs -- artifacts/Webshop.Api.2.4.0.nupkg
var package = args.Single();
var project = Setting("PACKBOAT_PROJECT");
var application = Setting("PACKBOAT_APPLICATION");
var service = Setting("PACKBOAT_SERVICE");
var environment = Setting("PACKBOAT_ENVIRONMENT");
var packboat = new PackboatClient(Setting("PACKBOAT_ADDRESS"), Setting("PACKBOAT_KEY"));

return await packboat.Projects.UploadPackageAsync(project, package)
    .Then(uploaded => packboat.Projects.BuildAsync(project, new() { [uploaded.Id] = uploaded.Version }))
    .Then(build =>
    {
        Console.WriteLine($"Built {build.Image}");
        // Packages that changed along with yours. Return a Failure here if you want a person to look at them first.
        foreach (var other in build.OtherChanges) Console.WriteLine($"  {other.Id}: {other.From ?? "new"} to {other.To ?? "gone"}");
        return packboat.Applications.UseImagesAsync(application, new() { [service] = build.Image });
    })
    .Then(version =>
    {
        Console.WriteLine($"Deploying version {version.Version} of {version.Title} to {environment}");
        return packboat.Applications.DeployAsync(version, environment);
    })
    .Match(
        deployment => { Console.WriteLine($"It runs{(deployment.Address is null ? "" : " at " + deployment.Address)}."); return 0; },
        error => { Console.Error.WriteLine($"{error.Code}: {error.Message}"); return 1; });

static string Setting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException($"Set {name}.");
