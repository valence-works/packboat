using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Packboat.Cli;

/// <summary>
/// The accounts in Keycloak. Its administration can't be reached over the network, so this uses the tool inside its container.
/// Everything secret goes through standard input, because everyone on a server can read the arguments of a program.
/// </summary>
internal sealed class KeycloakAccounts(Compose compose)
{
    private const string Prepare = """
        set -euo pipefail
        export HOME=$(mktemp -d)
        trap 'rm -rf "$HOME"' EXIT
        admin() { /opt/keycloak/bin/kcadm.sh "$@"; }
        KC_CLI_CLIENT_SECRET=$KC_BOOTSTRAP_ADMIN_CLIENT_SECRET admin config credentials --server http://localhost:8080/identity --realm master --client "$KC_BOOTSTRAP_ADMIN_CLIENT_ID" 2>/dev/null || { echo "The packboat command can't sign in to Keycloak." >&2; exit 1; }

        """;

    private sealed record Row([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("type")] string? Type);

    public static string Email(string value) => MailAddress.TryCreate(value.Trim(), out var address) && address.Address == value.Trim() && value.Trim().Length <= 254
        ? address.Address.ToLowerInvariant() : throw new CommandException($"\"{value}\" is not an email address.");

    public async Task<string?> FindAsync(string email, CancellationToken ct) =>
        Rows(await RunAsync("admin get users -r packboat -q \"email=$1\" -q exact=true --fields id", ct, null, email)).SingleOrDefault()?.Id;

    /// <summary>Creates an account and returns its ID. The person chooses a password and adds an authenticator app at the first sign-in.</summary>
    public async Task<string> AddAsync(string email, string name, string password, CancellationToken ct)
    {
        var space = name.IndexOf(' ');
        var user = new
        {
            username = email, email, emailVerified = true, enabled = true,
            firstName = space < 0 ? name : name[..space], lastName = space < 0 ? "" : name[(space + 1)..].Trim(),
            requiredActions = new[] { "CONFIGURE_TOTP" },
            credentials = new[] { new { type = "password", value = password, temporary = true } }
        };
        return (await RunAsync("admin create users -r packboat -f - -i", ct, user)).Trim();
    }

    /// <summary>For someone who lost their password or phone.</summary>
    public async Task ResetAsync(string id, string password, CancellationToken ct)
    {
        // The account is off until the end. Otherwise a thief who is still signed in could choose the new password first.
        await RunAsync("""
            admin update "users/$1" -r packboat -s enabled=false
            admin update "users/$1/reset-password" -r packboat -f -
            """, ct, new { type = "password", value = password, temporary = true }, id);
        // Someone who knows the old password can be waiting at the question for the code. Without the authenticator app Keycloak would let them
        // through, to choose a password and add their own. Keycloak only forgets that half of a sign-in when it restarts.
        await compose.RunAsync(ct, null, "restart", "keycloak");
        await compose.StartAsync(ct, "keycloak");
        // Before the account is on again, so whatever goes wrong after this, nobody goes on with a session from before the reset.
        await compose.ChangeDatabaseAsync("end-sessions", id, ct);
        var codes = Rows(await RunAsync("admin get \"users/$1/credentials\" -r packboat", ct, null, id)).Where(row => row.Type == "otp").Select(row => row.Id);
        await RunAsync("""
            user=$1; shift
            for code in "$@"; do admin delete "users/$user/credentials/$code" -r packboat; done
            admin update "users/$user" -r packboat -s 'requiredActions=["UPDATE_PASSWORD","CONFIGURE_TOTP"]'
            admin delete "attack-detection/brute-force/users/$user" -r packboat
            admin create "users/$user/logout" -r packboat
            admin update "users/$user" -r packboat -s enabled=true
            """, ct, null, [id, .. codes]);
    }

    /// <summary>Keycloak only sends people back to an address it knows.</summary>
    public async Task MoveAsync(PublicAddress address, CancellationToken ct)
    {
        var client = Rows(await RunAsync("admin get clients -r packboat -q clientId=packboat --fields id", ct)).Single().Id;
        await RunAsync("""admin update "clients/$1" -r packboat -s "redirectUris=[\"$2/signin-oidc\"]" -s "attributes.\"post.logout.redirect.uris\"=$2/signout-callback-oidc" """,
            ct, null, client, address.Url);
    }

    private Task<string> RunAsync(string script, CancellationToken ct, object? input = null, params string[] arguments) => compose.RunAsync(ct,
        input is null ? null : JsonSerializer.Serialize(input), ["exec", "-T", "keycloak", "bash", "-c", Prepare + script, "packboat", .. arguments]);

    private static Row[] Rows(string json) => JsonSerializer.Deserialize<Row[]>(json)!;
}
