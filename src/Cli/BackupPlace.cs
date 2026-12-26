using System.Text.RegularExpressions;

namespace Packboat.Cli;

/// <summary>Where backups go. That is never this server, because then a broken disk takes the backups along.</summary>
/// <param name="Address">How people write it, such as azure:account/container.</param>
internal sealed partial record BackupPlace(string Address, string User, string Secret)
{
    public const string Forms = "azure:account/container, s3:https://address/bucket or sftp:user@server:/folder";
    public const string SecretVariable = "PACKBOAT_BACKUP_SECRET";

    public bool IsSftp => Address.StartsWith("sftp:", StringComparison.Ordinal);
    private bool IsAzure => Address.StartsWith("azure:", StringComparison.Ordinal);

    /// <summary>Asks for what is needed to get in. With SFTP that is a key pair that Packboat makes itself.</summary>
    public static BackupPlace Ask(string address, string? user)
    {
        address = address.Trim().TrimEnd('/');
        if (Azure().Match(address) is { Success: true } azure)
            return new(address, azure.Groups["account"].Value, Questions.Secret(SecretVariable, "Access key of the storage account:"));
        if (S3().IsMatch(address))
            return new(address, Questions.Ask(user, "--user", "Access key ID:", Questions.Text), Questions.Secret(SecretVariable, "Secret access key:"));
        if (Sftp().IsMatch(address)) return new(address, "", "");
        throw new CommandException($"\"{address}\" is not a place for backups. Use {Forms}.");
    }

    public static BackupPlace? From(Settings settings) => settings.Find("PACKBOAT_BACKUP_TO") is { } address
        ? new(address, settings.Find("PACKBOAT_BACKUP_USER") ?? "", settings.Find("PACKBOAT_BACKUP_SECRET") ?? "") : null;

    public void Save(Settings settings)
    {
        settings["PACKBOAT_BACKUP_TO"] = Address;
        settings["PACKBOAT_BACKUP_USER"] = User;
        settings["PACKBOAT_BACKUP_SECRET"] = Secret;
        settings.Add("PACKBOAT_BACKUP_KEY", Secrets.Random);
    }

    /// <summary>What restic reads from its environment.</summary>
    public Dictionary<string, string> Environment(string recoveryKey)
    {
        var values = new Dictionary<string, string> { ["RESTIC_PASSWORD"] = recoveryKey, ["RESTIC_REPOSITORY"] = Address };
        if (IsAzure)
        {
            values["RESTIC_REPOSITORY"] = $"azure:{Azure().Match(Address).Groups["container"].Value}:/";
            (values["AZURE_ACCOUNT_NAME"], values["AZURE_ACCOUNT_KEY"]) = (User, Secret);
        }
        else if (!IsSftp) (values["AWS_ACCESS_KEY_ID"], values["AWS_SECRET_ACCESS_KEY"]) = (User, Secret);
        return values;
    }

    /// <summary>What a person needs to restore. Whoever has it can read everything in the backup.</summary>
    public string RecoverySheet(string recoveryKey) => $"""

        RECOVERY SHEET
        Without it, nobody can restore a backup. Keep it outside this server, such as in a password manager, and keep it secret.
          Backups go to:  {Address}

        """ + (IsSftp ? "" : IsAzure ? $"  Access key:     {Secret}\n" : $"  Access key ID:  {User}\n  Secret key:     {Secret}\n") + $"  Recovery key:   {recoveryKey}\n";

    [GeneratedRegex(@"\Aazure:(?<account>[a-z0-9]{3,24})/(?<container>[a-z0-9](?:[a-z0-9-]{1,61}[a-z0-9]))\z")] private static partial Regex Azure();
    // Plain HTTP only works on this server itself, for testing.
    [GeneratedRegex(@"\As3:(?:https://[A-Za-z0-9.-]+|http://127\.0\.0\.1)(?::\d+)?(?:/[A-Za-z0-9._-]+)+\z")] private static partial Regex S3();
    [GeneratedRegex(@"\Asftp:(?://)?[A-Za-z0-9][A-Za-z0-9._-]*@[A-Za-z0-9][A-Za-z0-9.-]*(?::\d+/)?:?/[A-Za-z0-9._/-]*\z")] private static partial Regex Sftp();
}
