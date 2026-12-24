namespace Nuplane.Portal.Persistence;

// A website is a deployment decision. It contains neither an arbitrary upstream nor a portable setting.
public sealed record WebsiteDestination(Guid Application, Guid Revision, Guid Launch, string Name, string Service,
    string Digest, string Path);
public sealed record LocalWebsite(string Label, Guid Revision, WebsiteDestination Current, WebsiteDestination? Previous);
public sealed record WebsiteDirectory(int? Port, LocalWebsite[] Sites);
public sealed record WebsiteEdit(string Action, string Label, Guid? Revision, Guid Application, string Service);
public sealed record WebsitePlan(WebsiteEdit Edit, int Port, Guid Generation, LocalWebsite? Before, WebsiteDestination? Destination);
public sealed record WebsiteCommand(WebsiteEdit Edit, WebsitePlan? Approval = null);
public sealed record WebsiteResult(WebsitePlan? Plan = null, string? Error = null, WebsiteDirectory? Directory = null);
