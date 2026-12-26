namespace Packboat.Cli;

/// <summary>Stops the command with a message for the person who runs it.</summary>
internal sealed class CommandException(string message) : Exception(message);
