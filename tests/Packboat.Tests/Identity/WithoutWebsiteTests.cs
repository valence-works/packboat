using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Identity;

public sealed class WithoutWebsiteTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Packboat_works_with_only_keys_and_nobody_who_signs_people_in()
    {
        await using var portal = new PortalHost { Website = false };
        var client = portal.CreateClient(new() { AllowAutoRedirect = false });
        // An empty Packboat gets its first organization and key from its own program.
        var early = await Assert.ThrowsAsync<InvalidOperationException>(() => CommandAsync(portal, "create-key", """{"name":"robot"}"""));
        Assert.Contains("no organization", early.Message);
        var misspelled = await Assert.ThrowsAsync<InvalidOperationException>(() => CommandAsync(portal, "create-organization", """{"organisation":"Acme"}"""));
        Assert.Contains("name", misspelled.Message);
        await CommandAsync(portal, "create-organization", """{"organization":"Acme"}""");
        var key = JsonDocument.Parse(await CommandAsync(portal, "create-key", """{"name":"robot"}""")).RootElement.GetProperty("secret").GetString();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Stop)).StatusCode);
        Assert.Contains("/api/v1", await client.GetStringAsync("/", Stop));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/applications", Stop)).StatusCode);
        foreach (var address in new[] { "/api/session", "/api/organizations", "/auth/login", "/signin-oidc", "/invite/return", "/index.html" })
            Assert.Equal((address, HttpStatusCode.NotFound), (address, (await client.GetAsync(address, Stop)).StatusCode));

        client.DefaultRequestHeaders.Authorization = new("Bearer", key);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/applications", Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/keys", new { name = "second", permissions = new[] { Permission.ApplicationsRead } }, Stop)).StatusCode);
    }

    [Fact]
    public async Task The_server_works_with_more_organizations_when_somebody_says_which_one()
    {
        await using var portal = new PortalHost { Website = false, More = new() { ["Portal:Version"] = "1.2.3" } };
        async Task<HttpClient> KeyAsync(string? organization)
        {
            var made = JsonDocument.Parse(await CommandAsync(portal, "create-key", """{"name":"robot"}""", organization)).RootElement;
            var http = portal.CreateClient();
            http.DefaultRequestHeaders.Authorization = new("Bearer", made.GetProperty("secret").GetString());
            return http;
        }
        await CommandAsync(portal, "create-organization", """{"organization":"Acme"}""");
        using var robot = await KeyAsync(null);
        var admin = new PackboatClient(robot);
        Assert.Equal(new("1.2.3", false, null), (await admin.Installation.GetAsync(Stop)).OrThrow());

        var contoso = (await admin.Installation.CreateOrganizationAsync(new("contoso", "Contoso Ltd"), Stop)).OrThrow();
        Assert.Equal(new("contoso", "Contoso Ltd"), contoso.Organization);
        Assert.Equal([new("acme", "Acme"), new("contoso", "Contoso Ltd")], (await admin.Installation.ListOrganizationsAsync(Stop)).OrThrow());
        foreach (var (name, title, code) in new[] { ("contoso", "Again", "name-taken"), ("ab", "Short", "invalid-name"), ("Upper", "Upper", "invalid-name"), ("fine", " ", "invalid-title") })
            Assert.Equal(code, (await admin.Installation.CreateOrganizationAsync(new(name, title), Stop)).Match(_ => "it worked", error => error.Code));

        // The first key owns the new organization, and can't touch the installation or another organization.
        using var http = portal.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", contoso.Key.Secret);
        var owner = new PackboatClient(http);
        var me = (await owner.MeAsync(Stop)).OrThrow();
        Assert.Equal(("contoso", "first-key"), (me.Organization.Name, me.Key.Name));
        Assert.Equal(BuiltInRole.All[BuiltInRole.Owner], me.Key.Permissions);
        Assert.Equal("missing-permission", (await owner.Installation.ListOrganizationsAsync(Stop)).Match(_ => "it worked", error => error.Code));
        (await owner.Keys.CreateAsync(new("pipeline", Role: BuiltInRole.Pipeline), Stop)).OrThrow();

        var unclear = await Assert.ThrowsAsync<InvalidOperationException>(() => KeyAsync(null));
        Assert.Contains("acme, contoso", unclear.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => KeyAsync("other"));
        using var _ = await KeyAsync("contoso");
        Assert.Equal(["acme robot", "contoso first-key", "contoso pipeline", "contoso robot"], await KeysAsync(null));
        Assert.Equal(["acme robot"], await KeysAsync("acme"));
        await CommandAsync(portal, "revoke-key", "\"robot\"", "contoso");
        Assert.Equal(["acme robot", "contoso first-key", "contoso pipeline"], await KeysAsync(null));

        async Task<string[]> KeysAsync(string? organization) => [.. JsonDocument.Parse(await CommandAsync(portal, "list-keys", "", organization)).RootElement.EnumerateArray()
            .Select(row => $"{row.GetProperty("organization").GetString()} {row.GetProperty("key").GetProperty("name").GetString()}")];
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_server_lets_an_owner_in_when_no_owner_can_sign_in_any_more(bool member)
    {
        using var provider = new SimulatedProvider(new() { ["email"] = "bo@example.com", ["email_verified"] = true });
        await using var portal = new PortalHost { Provider = provider };
        await CommandAsync(portal, "create-organization", """{"organization":"Acme"}""");
        if (member)
        {
            await using var scope = portal.Services.CreateAsyncScope();
            var id = await InstallationData.OrganizationAsync(scope.ServiceProvider.GetRequiredService<PortalDb>(), Stop);
            await portal.SaveAsync(new Membership { OrganizationId = id, Issuer = PortalHost.Issuer, Subject = "bo" }.Give([BuiltInRole.Builder]));
        }
        var secret = (await CommandAsync(portal, "invite-owner", "\"bo@example.com\"")).Trim();

        var browser = await provider.SignInAsync(portal);
        browser.DefaultRequestHeaders.Add("X-CSRF", (await browser.GetFromJsonAsync<JsonElement>("/api/session", Stop)).GetProperty("csrfToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsJsonAsync("/api/invitations/redeem", new { Token = secret }, Stop)).StatusCode);

        var organization = (await browser.GetFromJsonAsync<JsonElement>("/api/organizations", Stop)).EnumerateArray().Single();
        Assert.Equal(("Acme", "Owner"), (organization.GetProperty("name").GetString(), organization.GetProperty("role").GetString()));
    }

    [Fact]
    public async Task Only_a_link_from_the_server_changes_the_role_of_a_member_and_a_demotion_ends_it()
    {
        using var provider = new SimulatedProvider(new() { ["email"] = "bo@example.com", ["email_verified"] = true });
        await using var portal = new PortalHost { Provider = provider };
        await CommandAsync(portal, "create-organization", """{"organization":"Acme"}""");
        var used = (await CommandAsync(portal, "invite-owner", "\"bo@example.com\"")).Trim();
        var spare = (await CommandAsync(portal, "invite-owner", "\"bo@example.com\"")).Trim();
        var bo = await provider.SignInAsync(portal);
        bo.DefaultRequestHeaders.Add("X-CSRF", (await bo.GetFromJsonAsync<JsonElement>("/api/session", Stop)).GetProperty("csrfToken").GetString());
        async Task<HttpStatusCode> RedeemAsync(string secret) => (await bo.PostAsJsonAsync("/api/invitations/redeem", new { Token = secret }, Stop)).StatusCode;
        Assert.Equal(HttpStatusCode.OK, await RedeemAsync(used));

        Guid organization;
        await using (var scope = portal.Services.CreateAsyncScope()) organization = await InstallationData.OrganizationAsync(scope.ServiceProvider.GetRequiredService<PortalDb>(), Stop);
        await portal.SaveAsync(new Membership { OrganizationId = organization, Issuer = PortalHost.Issuer, Subject = "ann" }.Give([BuiltInRole.Owner]));
        var invited = await bo.PostAsJsonAsync($"/api/orgs/{organization}/invitations", new { Email = "bo@example.com", Role = "Owner" }, Stop);
        var ordinary = (await invited.Content.ReadFromJsonAsync<JsonElement>(Stop)).GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.Conflict, await RedeemAsync(ordinary));
        var access = $"/api/orgs/{organization}/access";
        var self = (await bo.GetFromJsonAsync<JsonElement>(access, Stop)).GetProperty("members").EnumerateArray().Single(row => row.GetProperty("role").GetString() == "Owner" && row.GetProperty("email").GetString() == "bo@example.com");
        var demoted = await bo.PutAsJsonAsync($"{access}/members/{self.GetProperty("id").GetGuid()}",
            new { Role = "Developer", CanBuild = true, CanPublish = false, Revision = self.GetProperty("revision").GetInt32() }, Stop);
        Assert.Equal(HttpStatusCode.OK, demoted.StatusCode);

        Assert.Equal(HttpStatusCode.Gone, await RedeemAsync(ordinary));
        Assert.NotEqual(HttpStatusCode.OK, await RedeemAsync(spare));
        Assert.Equal("Developer", (await bo.GetFromJsonAsync<JsonElement>("/api/organizations", Stop)).EnumerateArray().Single().GetProperty("role").GetString());
    }

    [Fact]
    public async Task An_owner_who_was_removed_doesnt_come_back_with_an_open_link_from_the_server()
    {
        using var provider = new SimulatedProvider(new() { ["email"] = "bo@example.com", ["email_verified"] = true });
        await using var portal = new PortalHost { Provider = provider };
        await CommandAsync(portal, "create-organization", """{"organization":"Acme"}""");
        Guid organization;
        await using (var scope = portal.Services.CreateAsyncScope()) organization = await InstallationData.OrganizationAsync(scope.ServiceProvider.GetRequiredService<PortalDb>(), Stop);
        // Bo had another address when joining, so the link doesn't look like one for this member.
        var bo = new Membership { OrganizationId = organization, Issuer = PortalHost.Issuer, Subject = "bo", Email = "bo@old.example" }.Give([BuiltInRole.Owner]);
        await portal.SaveAsync(bo, new Membership { OrganizationId = organization, Issuer = PortalHost.Issuer, Subject = "ann" }.Give([BuiltInRole.Owner]));
        var link = (await CommandAsync(portal, "invite-owner", "\"bo@example.com\"")).Trim();
        var browser = await provider.SignInAsync(portal);
        browser.DefaultRequestHeaders.Add("X-CSRF", (await browser.GetFromJsonAsync<JsonElement>("/api/session", Stop)).GetProperty("csrfToken").GetString());

        Assert.Equal(HttpStatusCode.OK, (await browser.DeleteAsync($"/api/orgs/{organization}/access/members/{bo.Id}?revision={bo.Revision}", Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await browser.PostAsJsonAsync("/api/invitations/redeem", new { Token = link }, Stop)).StatusCode);
    }

    [Fact]
    public async Task What_a_command_logs_stays_out_of_its_answer()
    {
        var folder = Directory.CreateTempSubdirectory("packboat-");
        try
        {
            var database = $"Data Source={Path.Combine(folder.FullName, "portal.db")};Pooling=False";
            await using (var db = new SqlitePortalDb(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite(database).Options)) await db.Database.MigrateAsync(Stop);
            var (code, answer, log) = await Packboat.Cli.Shell.RunAsync("dotnet", [typeof(InstallationCommands).Assembly.Location, "--installation", "is-deploying"], folder.FullName, null, new Dictionary<string, string>
            {
                ["ConnectionStrings__Portal"] = database, ["Portal__Database"] = "Sqlite", ["Portal__Artifacts"] = folder.FullName, ["Logging__LogLevel__Default"] = "Information"
            }, Stop);
            Assert.Equal((0, "no"), (code, answer.Trim()));
            Assert.Contains("SELECT", log);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_mistake_in_a_command_doesnt_start_another_portal()
    {
        var (code, _, log) = await Packboat.Cli.Shell.RunAsync("dotnet", [typeof(InstallationCommands).Assembly.Location, "--installation", "create-key", "--organization", "acme"], Path.GetTempPath(), null, null, Stop);
        Assert.Equal(1, code);
        Assert.Contains("--installation <command> [<organization>]", log);
    }

    internal static async Task<string> CommandAsync(PortalHost portal, string command, string input, string? organization = null)
    {
        await using var scope = portal.Services.CreateAsyncScope();
        using var said = new StringWriter();
        Assert.Equal(0, await InstallationCommands.ChangeAsync(scope.ServiceProvider.GetRequiredService<PortalDb>(), null, command, new StringReader(input), said, organization));
        return said.ToString();
    }

    [Fact]
    public async Task A_website_without_a_provider_doesnt_start_and_says_what_to_do()
    {
        await using var portal = new PortalHost { More = new() { ["Identity:Authority"] = "" } };
        var error = Assert.Throws<InvalidOperationException>(() => portal.CreateClient());
        Assert.Contains("Portal:Website", error.Message);
    }
}
