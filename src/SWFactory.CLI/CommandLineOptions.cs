using SWFactory.Domain;

namespace SWFactory.CLI;

public sealed record CommandLineOptions(string Command, string Value, string? Workspace = null, string? Message = null)
{
    public const string Usage = $"""

        ** {ProductInfo.Name} v{ProductInfo.Version} **

        Usage:
          swfactory --workspace "directory"
          swfactory --new-workorder "description" --workspace "directory"
          swfactory --show-workorder "workOrderId"
          swfactory --continue-workorder "workOrderId" [--message "follow-up"]
          swfactory --help

        """;

    public static CommandLineOptions ParseOptions(string[] args)
    {
        if (args is ["--help"])
        {
            return new CommandLineOptions("--help", "");
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index += 2)
        {
            var option = args[index];
            if (option is not ("--new-workorder" or "--show-workorder" or "--continue-workorder" or
                "--workspace" or "--message"))
            {
                throw new ArgumentException($"Unknown option '{option}'.");
            }

            if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(args[index + 1]))
            {
                throw new ArgumentException($"Option '{option}' requires a value.");
            }

            if (!values.TryAdd(option, args[index + 1]))
            {
                throw new ArgumentException($"Option '{option}' may only be specified once.");
            }
        }

        var commands = values.Keys.Where(option =>
            option is "--new-workorder" or "--show-workorder" or "--continue-workorder").ToArray();
        if (commands.Length == 0 && !values.ContainsKey("--message"))
        {
            return new CommandLineOptions("interactive", "", values.GetValueOrDefault("--workspace")
                ?? throw new ArgumentException("Interactive start requires --workspace."));
        }

        if (commands.Length != 1)
        {
            throw new ArgumentException("Specify exactly one work-order command.");
        }

        var command = commands[0];
        var value = values[command];
        var workspace = values.GetValueOrDefault("--workspace");
        var message = values.GetValueOrDefault("--message");
        if (command == "--new-workorder" && workspace is null)
        {
            throw new ArgumentException("--new-workorder requires --workspace.");
        }

        if (command != "--new-workorder" && workspace is not null)
        {
            throw new ArgumentException("--workspace is only valid with --new-workorder; existing work orders own their workspace.");
        }

        if (command != "--continue-workorder" && message is not null)
        {
            throw new ArgumentException("--message is only valid with --continue-workorder.");
        }

        if (command != "--new-workorder" &&
            (!Guid.TryParse(value, out var workOrderId) || workOrderId == Guid.Empty))
        {
            throw new ArgumentException("The work-order ID must be a non-empty GUID.");
        }

        return new CommandLineOptions(command, value, workspace, message);
    }
}
