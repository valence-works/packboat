using Packboat.CloudAccess;
using System.CommandLine;
using System.Runtime.InteropServices;
using Packboat.Cli;

var https = new Option<HttpsFrom?>("--https") { Description = "caddy: Packboat gets its own certificate. proxy: something in front of this server supplies HTTPS, such as Tailscale Serve." };
var name = new Option<string?>("--name") { Description = "The name of the person" };
var email = new Argument<string>("email") { Description = "The email address of the person" };

var address = new Option<string?>("--address") { Description = "The name under which people open Packboat, such as packboat.example.com" };
var organization = new Option<string?>("--organization") { Description = "The name of your organization" };
var ownerEmail = new Option<string?>("--email") { Description = "Your email address, for signing in" };
var signIn = new Option<string?>("--sign-in") { Description = "keycloak: Packboat brings its own Keycloak. provider: your own OpenID Connect provider, such as Microsoft Entra. nobody: no website, only the API." };
var provider = new Option<string?>("--provider") { Description = "The address of your own provider" };
var clientId = new Option<string?>("--client-id") { Description = "The ID of Packboat at your own provider. Its secret comes from the environment variable PACKBOAT_CLIENT_SECRET." };
var verifiedClaim = new Option<string?>("--verified-email-claim") { Description = "The claim with which your own provider says that an email address was checked. Normally email_verified, or xms_edov for Entra." };
var userInfo = new Option<bool?>("--read-user-info") { Description = "For a provider of your own that leaves the email address or the groups out of the ID token. With false it stops again." };
var groupsClaim = new Option<string?>("--groups-claim") { Description = "The claim in which your own provider sends the groups of a person. Normally groups." };
var groupsScope = new Option<string?>("--groups-scope") { Description = "The scope to ask for, when your own provider only sends groups then" };
var install = new Command("install", "Install Packboat on this server. It asks for what you don't give as an option.") { address, https, organization, signIn, provider, clientId, verifiedClaim, userInfo, groupsClaim, groupsScope, name, ownerEmail };
var backupTo = new Option<string?>("--backup-to") { Description = $"Where backups go: {BackupPlace.Forms}, or none" };
var backupUser = new Option<string?>("--backup-user") { Description = "The access key ID, for an s3 address" };
signIn.AcceptOnlyFromAmong("keycloak", "provider", "nobody");
install.Add(backupTo);
install.Add(backupUser);
install.SetAction((input, ct) => InstallCommand.RunAsync(new(input.GetValue(address), input.GetValue(https), input.GetValue(organization),
    input.GetValue(signIn), new(input.GetValue(provider), input.GetValue(clientId), input.GetValue(verifiedClaim), input.GetValue(userInfo), input.GetValue(groupsClaim), input.GetValue(groupsScope)), input.GetValue(name), input.GetValue(ownerEmail), new(input.GetValue(backupTo), input.GetValue(backupUser))), ct));

var changeProvider = new Command("provider", "Give Packboat a new client secret for your own sign-in provider, or change its other settings") { provider, clientId, verifiedClaim, userInfo, groupsClaim, groupsScope };
changeProvider.SetAction((input, ct) => ProviderCommand.RunAsync(new(input.GetValue(provider), input.GetValue(clientId), input.GetValue(verifiedClaim), input.GetValue(userInfo), input.GetValue(groupsClaim), input.GetValue(groupsScope)), ct));

var status = new Command("status", "Show whether Packboat works");
status.SetAction(async (_, ct) => await StatusCommand.RunAsync(ct) ? 0 : 1);

var inOrganization = new Option<string?>("--organization") { Description = "The short name of the organization, such as acme. Only needed when this Packboat has more than one." };
var add = new Command("add", "Let someone sign in. An owner then invites them in Packboat.") { email, name };
add.SetAction((input, ct) => UserCommands.AddAsync(input.GetValue(email)!, input.GetValue(name), ct));
var reset = new Command("reset", "Give someone a new one-time password, and let them add a new authenticator app") { email };
reset.SetAction((input, ct) => UserCommands.ResetAsync(input.GetValue(email)!, ct));
var invite = new Command("invite", "Make a link with which someone becomes an owner of your organization") { email, inOrganization };
invite.SetAction((input, ct) => UserCommands.InviteAsync(input.GetValue(email)!, input.GetValue(inOrganization), ct));

var keyName = new Option<string?>("--name") { Description = "A name to recognize the key by, such as pipeline" };
var permission = new Option<string[]>("--permission") { Description = "What the key may do, such as applications:read. Give it more than once for more. Without it, the key may do everything.", DefaultValueFactory = _ => [] };
var days = new Option<int?>("--days") { Description = "How long the key works. Normally 365 days, or 90 for a key that can manage access or the installation, which is also its maximum." };
days.Validators.Add(result =>
{
    if (result.Tokens is [{ Value: var text }] && int.TryParse(text, out var count) && count is < 1 or > 3650) result.AddError("Choose 1 to 3650 days.");
});
var keyRole = new Option<string?>("--role") { Description = "Gives the key what this role allows now, such as pipeline. Use it instead of --permission." };
var keyProjects = new Option<string[]>("--project") { Description = "The only project that the key reaches, by its short name. Needs --permission or --role. Give it more than once for more.", DefaultValueFactory = _ => [] };
var keyEnvironments = new Option<string[]>("--environment") { Description = "The only environment that the key reaches, such as demo. Needs --permission or --role. Give it more than once for more.", DefaultValueFactory = _ => [] };
var createKey = new Command("create", "Make a key and show it once") { keyName, permission, keyRole, keyProjects, keyEnvironments, days, inOrganization };
createKey.SetAction((input, ct) => KeyCommands.CreateAsync(input.GetValue(keyName), input.GetValue(permission)!, input.GetValue(keyRole), input.GetValue(keyProjects)!, input.GetValue(keyEnvironments)!, input.GetValue(days), input.GetValue(inOrganization), ct));
var listKeys = new Command("list", "Show the keys, without their secret") { inOrganization };
listKeys.SetAction((input, ct) => KeyCommands.ListAsync(input.GetValue(inOrganization), ct));
var revoked = new Argument<string>("name") { Description = "The name of the key" };
var revokeKey = new Command("revoke", "Stop a key at once") { revoked, inOrganization };
revokeKey.SetAction((input, ct) => KeyCommands.RevokeAsync(input.GetValue(revoked)!, input.GetValue(inOrganization), ct));

var newName = new Argument<string>("name") { Description = "The new name, such as packboat.example.com" };
var move = new Command("address", "Move Packboat to another name") { newName, https };
move.SetAction((input, ct) => AddressCommand.RunAsync(input.GetValue(newName)!, input.GetValue(https), ct));

var to = new Option<string?>("--to") { Description = $"Send backups to another place from now on: {BackupPlace.Forms}" };
var user = new Option<string?>("--user") { Description = "The access key ID, for an s3 address" };
var notify = new Option<string?>("--notify") { Description = "A web address to call after every good backup, so a monitoring service can warn when they stop" };
var sheet = new Option<bool>("--sheet") { Description = "Show the recovery sheet again, and make no backup" };
var backup = new Command("backup", "Make a backup now. Packboat also does this every hour.") { to, user, notify, sheet };
backup.SetAction((input, ct) => BackupCommand.RunAsync(new(input.GetValue(to), input.GetValue(user), input.GetValue(notify)), input.GetValue(sheet), ct));

var from = new Option<string?>("--from") { Description = "Where the backups are, as it is on the recovery sheet" };
var id = new Option<string?>("--backup") { Description = "Another backup than the newest one, by its ID" };
var confirmed = new Option<bool>("--old-server-is-off") { Description = "Confirms that the old Packboat doesn't run any more" };
var restore = new Command("restore", "Bring Packboat back on an empty server, from a backup") { from, user, id, address, https, confirmed };
restore.SetAction((input, ct) => RestoreCommand.RunAsync(new(input.GetValue(from), input.GetValue(user), input.GetValue(id), input.GetValue(address),
    input.GetValue(https), input.GetValue(confirmed)), ct));

var login = new Option<string?>("--login") { Description = $"The login, as {AzureLogin.Form}. Without it, the command shows how to make one." };
var connect = new Command("connect", "Let Packboat work in a resource group in Azure, or renew its login") { login, inOrganization };
connect.SetAction((input, ct) => AzureCommand.ConnectAsync(input.GetValue(login), input.GetValue(inOrganization), ct));

var update = new Command("update", "Install the newest release. When it doesn't start, the current one comes back with its data.");
var goBack = new Option<bool>("--go-back") { Description = "Gives up an update that was interrupted, and brings back the release and the data from before it" };
var yes = new Option<bool>("--yes") { Description = "Goes back without asking" };
update.Add(goBack);
update.Add(yes);
update.SetAction((input, ct) => UpdateCommand.RunAsync(input.GetValue(goBack), input.GetValue(yes), ct));

var licenses = new Command("licenses", "Show the licenses of the software in this command");
licenses.SetAction(_ =>
{
    using var notices = typeof(CommandException).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.txt")
        ?? throw new CommandException("This is a development build. Only the published command has the licenses.");
    using var reader = new StreamReader(notices);
    Console.Write(reader.ReadToEnd());
});

var root = new RootCommand("Installs and maintains Packboat on one server. Applications are managed in Packboat itself.")
    { install, new Command("azure", "Manage the access to Azure") { connect }, status, new Command("user", "Manage who can sign in") { add, reset, invite }, changeProvider,
        new Command("key", "Manage the keys with which programs use the API") { createKey, listKeys, revokeKey }, move, backup, restore, update, licenses };
// A terminal that closes stops the command like Ctrl+C does. Stopping takes a moment, because what was off has to be on again.
using var closed = new CancellationTokenSource();
using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal =>
{
    signal.Cancel = true;
    // Writing to a terminal that is gone is an error, and that would stop what still has to be done.
    Shell.HasTerminal = false;
    Console.SetOut(TextWriter.Null);
    Console.SetError(TextWriter.Null);
    closed.Cancel();
});
try { return await root.Parse(args).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false, ProcessTerminationTimeout = TimeSpan.FromMinutes(10) }, closed.Token); }
// A full disk also ends in a message, not in a stack trace.
catch (Exception error) when (error is CommandException or AzureException or IOException or UnauthorizedAccessException)
{
    await Console.Error.WriteLineAsync(error.Message);
    return 1;
}
catch (OperationCanceledException)
{
    await Console.Error.WriteLineAsync("Stopped before it was done. Run the same command again.");
    return 130;
}
