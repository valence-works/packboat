namespace Nuplane.Portal.Persistence;

// Only declarative choices and a review reference cross the browser boundary.
public sealed record PresetSelection(string Preset, string[] Capabilities, Guid ReviewId = default, string? Approval = null);
