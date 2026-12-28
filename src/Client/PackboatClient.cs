namespace Packboat.Client;

/// <summary>Works with one Packboat, with the permissions of one key.</summary>
public sealed class PackboatClient
{
    private readonly Connection connection;

    /// <param name="address">Where Packboat is, such as https://packboat.example.com.</param>
    /// <param name="key">A key, from sudo packboat key create or from <see cref="KeyCalls.CreateAsync"/>.</param>
    public PackboatClient(string address, string key) : this(Prepare(new HttpClient(Handler()), new() { Address = address, Key = key })) { }

    /// <param name="http">
    /// Has the address of Packboat with a slash at the end, and sends the key with every request. Set AllowAutoRedirect of its handler to false:
    /// a request can hold secrets, and .NET would send those along to another address.
    /// </param>
    public PackboatClient(HttpClient http) : this(new Connection(http))
    {
        Check(http.BaseAddress?.OriginalString);
        // Without it, the last part of the address would be lost.
        if (!http.BaseAddress!.AbsolutePath.EndsWith('/')) throw new ArgumentException($"The address {http.BaseAddress} has to end with a slash.");
    }

    internal PackboatClient(Connection connection)
    {
        this.connection = connection;
        (Applications, Templates, Projects) = (new(connection), new(connection), new(connection));
        (Members, Invitations, Roles, Groups, Keys) = (new(connection), new(connection), new(connection), new(connection), new(connection));
        Installation = new(connection);
        (Environments, Registries, Feeds, BaseImages, AzureConnections, Infrastructure) = (new(connection), new(connection), new(connection), new(connection), new(connection), new(connection));
    }

    /// <summary>Applications: what they are made of, and where they run.</summary>
    public ApplicationCalls Applications { get; }

    /// <summary>Templates: application files to start an application with.</summary>
    public TemplateCalls Templates { get; }

    /// <summary>Projects, which turn packages into images.</summary>
    public ProjectCalls Projects { get; }

    /// <summary>The places where applications run.</summary>
    public EnvironmentCalls Environments { get; }

    /// <summary>Registries, which hold images.</summary>
    public RegistryCalls Registries { get; }

    /// <summary>NuGet feeds that projects get packages from.</summary>
    public FeedCalls Feeds { get; }

    /// <summary>Public images that projects can start from.</summary>
    public BaseImageCalls BaseImages { get; }

    /// <summary>What Packboat creates in Azure, from the plan to the end.</summary>
    public InfrastructureCalls Infrastructure { get; }

    /// <summary>Where in Azure this Packboat can work.</summary>
    public AzureConnectionCalls AzureConnections { get; }

    /// <summary>The people who work in the organization.</summary>
    public MemberCalls Members { get; }

    /// <summary>Links with which people become members.</summary>
    public InvitationCalls Invitations { get; }

    /// <summary>Roles, for people and keys.</summary>
    public RoleCalls Roles { get; }

    /// <summary>Groups at the provider that signs people in, and the roles that they give.</summary>
    public GroupCalls Groups { get; }

    /// <summary>Keys for programs.</summary>
    public KeyCalls Keys { get; }

    /// <summary>The whole Packboat, with all its organizations.</summary>
    public InstallationCalls Installation { get; }

    /// <summary>Shows which key this is and what it may do.</summary>
    public Task<Result<Me>> MeAsync(CancellationToken ct = default) => connection.GetAsync<Me>("me", ct);

    internal static HttpClient Prepare(HttpClient http, PackboatOptions options)
    {
        var address = Check(options.Address);
        if (string.IsNullOrWhiteSpace(options.Key)) throw new ArgumentException("Packboat needs a key. Make one with sudo packboat key create.");
        http.BaseAddress = new(address.AbsoluteUri.TrimEnd('/') + "/");
        // A build first gets its packages from their feed.
        http.Timeout = TimeSpan.FromMinutes(5);
        http.DefaultRequestHeaders.Authorization = new("Bearer", options.Key.Trim());
        http.DefaultRequestHeaders.UserAgent.Add(new("Packboat.Client", typeof(PackboatClient).Assembly.GetName().Version!.ToString(3)));
        return http;
    }

    /// <summary>Doesn't follow another address, because a request can hold secrets.</summary>
    // New connections notice when the server moved to another address.
    internal static SocketsHttpHandler Handler() => new() { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) };

    private static Uri Check(string? text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps && !(address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
            throw new ArgumentException($"“{text}” isn't the address of a Packboat. It starts with https://, because the key goes along with every request.");
        return address is { Query: "", Fragment: "" } ? address : throw new ArgumentException($"“{text}” isn't the address of a Packboat. Leave out everything from the ? or #.");
    }
}

/// <summary>Where Packboat is, and how to get in.</summary>
public sealed class PackboatOptions
{
    /// <summary>Such as https://packboat.example.com.</summary>
    public string Address { get; set; } = "";

    /// <summary>The key. Keep it out of your source code.</summary>
    public string Key { get; set; } = "";
}
