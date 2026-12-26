namespace Packboat.Client;

/// <summary>Works with one Packboat, with the permissions of one key.</summary>
public sealed class PackboatClient
{
    private readonly Connection connection;

    /// <param name="address">Where Packboat is, such as https://packboat.example.com.</param>
    /// <param name="key">A key, from sudo packboat key create or from <see cref="KeyCalls.CreateAsync"/>.</param>
    public PackboatClient(string address, string key) : this(Prepare(new HttpClient(), new() { Address = address, Key = key })) { }

    /// <param name="http">Has the address of Packboat, and sends the key with every request.</param>
    public PackboatClient(HttpClient http) : this(new Connection(http)) { }

    internal PackboatClient(Connection connection)
    {
        this.connection = connection;
        (Applications, Projects, Environments, Keys) = (new(connection), new(connection), new(connection), new(connection));
    }

    /// <summary>Applications: what they are made of, and where they run.</summary>
    public ApplicationCalls Applications { get; }

    /// <summary>Projects, which turn packages into images.</summary>
    public ProjectCalls Projects { get; }

    /// <summary>The places where applications run.</summary>
    public EnvironmentCalls Environments { get; }

    /// <summary>Keys for programs.</summary>
    public KeyCalls Keys { get; }

    /// <summary>Shows which key this is and what it may do.</summary>
    public Task<Result<Me>> MeAsync(CancellationToken ct = default) => connection.GetAsync<Me>("me", ct);

    internal static HttpClient Prepare(HttpClient http, PackboatOptions options)
    {
        if (!Uri.TryCreate(options.Address, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps && !(address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
            throw new ArgumentException($"“{options.Address}” isn't the address of a Packboat. It starts with https://, because the key goes along with every request.");
        if (string.IsNullOrWhiteSpace(options.Key)) throw new ArgumentException("Packboat needs a key. Make one with sudo packboat key create.");
        http.BaseAddress = new(address.AbsoluteUri.TrimEnd('/') + "/");
        // A build first gets its packages from their feed.
        http.Timeout = TimeSpan.FromMinutes(5);
        http.DefaultRequestHeaders.Authorization = new("Bearer", options.Key.Trim());
        http.DefaultRequestHeaders.UserAgent.Add(new("Packboat.Client", typeof(PackboatClient).Assembly.GetName().Version!.ToString(3)));
        return http;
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
