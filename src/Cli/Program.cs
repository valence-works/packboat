using System.CommandLine;
using Packboat.Cli;

var https = new Option<HttpsFrom?>("--https") { Description = "caddy: Packboat gets its own certificate. proxy: something in front of this server supplies HTTPS, such as Tailscale Serve." };
var name = new Option<string?>("--name") { Description = "The name of the person" };
var email = new Argument<string>("email") { Description = "The email address of the person" };

var address = new Option<string?>("--address") { Description = "The name under which people open Packboat, such as packboat.example.com" };
var organization = new Option<string?>("--organization") { Description = "The name of your organization" };
var ownerEmail = new Option<string?>("--email") { Description = "Your email address, for signing in" };
var install = new Command("install", "Install Packboat on this server. It asks for what you don't give as an option.") { address, https, organization, name, ownerEmail };
install.SetAction((input, ct) => InstallCommand.RunAsync(new(input.GetValue(address), input.GetValue(https), input.GetValue(organization),
    input.GetValue(name), input.GetValue(ownerEmail)), ct));

var status = new Command("status", "Show whether Packboat works");
status.SetAction(async (_, ct) => await StatusCommand.RunAsync(ct) ? 0 : 1);

var add = new Command("add", "Let someone sign in. An owner then invites them in Packboat.") { email, name };
add.SetAction((input, ct) => UserCommands.AddAsync(input.GetValue(email)!, input.GetValue(name), ct));
var reset = new Command("reset", "Give someone a new one-time password, and let them add a new authenticator app") { email };
reset.SetAction((input, ct) => UserCommands.ResetAsync(input.GetValue(email)!, ct));

var newName = new Argument<string>("name") { Description = "The new name, such as packboat.example.com" };
var move = new Command("address", "Move Packboat to another name") { newName, https };
move.SetAction((input, ct) => AddressCommand.RunAsync(input.GetValue(newName)!, input.GetValue(https), ct));

var licenses = new Command("licenses", "Show the licenses of the software in this command");
licenses.SetAction(_ =>
{
    using var notices = typeof(CommandException).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.txt")
        ?? throw new CommandException("This is a development build. Only the published command has the licenses.");
    using var reader = new StreamReader(notices);
    Console.Write(reader.ReadToEnd());
});

var root = new RootCommand("Installs and maintains Packboat on one server. Applications are managed in Packboat itself.")
    { install, status, new Command("user", "Manage who can sign in") { add, reset }, move, licenses };
try { return await root.Parse(args).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }); }
catch (CommandException error)
{
    await Console.Error.WriteLineAsync(error.Message);
    return 1;
}
catch (OperationCanceledException)
{
    await Console.Error.WriteLineAsync("Stopped. Run the same command again to finish it.");
    return 130;
}
