using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Packboat.Client;

// Programs in a single file and trimmed ones can't look at types while they run, so the compiler does it here.

/// <summary>What goes to Packboat and comes back.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Problem))]
[JsonSerializable(typeof(Me))]
[JsonSerializable(typeof(Key[]))]
[JsonSerializable(typeof(CreateKey))]
[JsonSerializable(typeof(CreatedKey))]
[JsonSerializable(typeof(Member[]))]
[JsonSerializable(typeof(SaveMember))]
[JsonSerializable(typeof(Invitation[]))]
[JsonSerializable(typeof(CreateInvitation))]
[JsonSerializable(typeof(CreatedInvitation))]
[JsonSerializable(typeof(Role[]))]
[JsonSerializable(typeof(SaveRole))]
[JsonSerializable(typeof(Group[]))]
[JsonSerializable(typeof(SaveGroup))]
[JsonSerializable(typeof(Installation))]
[JsonSerializable(typeof(Organization[]))]
[JsonSerializable(typeof(CreateOrganization))]
[JsonSerializable(typeof(CreatedOrganization))]
[JsonSerializable(typeof(DeploymentEnvironment[]))]
[JsonSerializable(typeof(AzureConnection[]))]
[JsonSerializable(typeof(SaveAzureConnection))]
[JsonSerializable(typeof(CreateEnvironment))]
[JsonSerializable(typeof(CreateRegistry))]
[JsonSerializable(typeof(Registry[]))]
[JsonSerializable(typeof(InfrastructureChange[]))]
[JsonSerializable(typeof(SaveRegistry))]
[JsonSerializable(typeof(SaveFeed))]
[JsonSerializable(typeof(Feed[]))]
[JsonSerializable(typeof(SaveBaseImage))]
[JsonSerializable(typeof(BaseImage[]))]
[JsonSerializable(typeof(SaveProject))]
[JsonSerializable(typeof(ProjectSettings))]
[JsonSerializable(typeof(SaveAutomaticBuilds))]
[JsonSerializable(typeof(AutomaticBuilds))]
[JsonSerializable(typeof(ProjectReleases))]
[JsonSerializable(typeof(MakeStable))]
[JsonSerializable(typeof(StableChange))]
[JsonSerializable(typeof(Maintainer[]))]
[JsonSerializable(typeof(Project[]))]
[JsonSerializable(typeof(ProjectPackage))]
[JsonSerializable(typeof(StartBuild))]
[JsonSerializable(typeof(Build[]))]
[JsonSerializable(typeof(Application[]))]
[JsonSerializable(typeof(ApplicationVersion[]))]
[JsonSerializable(typeof(ApplicationContent))]
[JsonSerializable(typeof(SaveApplication))]
[JsonSerializable(typeof(SavedApplication))]
[JsonSerializable(typeof(UseImages))]
[JsonSerializable(typeof(Template[]))]
[JsonSerializable(typeof(TemplateContent))]
[JsonSerializable(typeof(TemplateImage[]))]
[JsonSerializable(typeof(SaveTemplate))]
[JsonSerializable(typeof(SavedTemplate))]
[JsonSerializable(typeof(UseTemplate))]
[JsonSerializable(typeof(InviteFirstOwner))]
[JsonSerializable(typeof(EnvironmentSettings))]
[JsonSerializable(typeof(SaveEnvironmentSettings))]
[JsonSerializable(typeof(SavedSettings))]
[JsonSerializable(typeof(DeployApplication))]
[JsonSerializable(typeof(RollBackApplication))]
[JsonSerializable(typeof(RemoveApplication))]
[JsonSerializable(typeof(PlannedDeployment))]
[JsonSerializable(typeof(DeploymentChange[]))]
internal sealed partial class JsonTypes : JsonSerializerContext;

/// <summary>The application file. A part that is left out means the default. A setting with null is written, because every environment must fill it in.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FileOfApplication))]
internal sealed partial class FileTypes : JsonSerializerContext;

internal sealed record FileOfApplication(int Packboat, string Name, Dictionary<string, FileOfService> Services, string[]? Passwords, Dictionary<string, string>? Needs);

internal sealed record FileOfService(string Image, int? Port, string? Path, string? Health, string? Address, string? Folder, string? User, ICollection<string>? Command, string? Restart,
    IDictionary<string, string?>? Settings, JsonNode? Secrets, Dictionary<string, FileOfConnection>? Connections, FileOfDatabase? Database);

internal sealed record FileOfConnection(string To, string As, int? Port);

internal sealed record FileOfDatabase(string Server, string Name, string? Prefix, DatabaseSettings? Into, string? Connection);
