namespace SWFactory.CLI.Tests;

public class CommandLineOptionsTests
{
    [Fact]
    public void No_arguments_opens_an_empty_interactive_start_with_the_default_workspace()
    {
        var options = CommandLineOptions.ParseOptions([]);

        Assert.Equal("interactive", options.Command);
        Assert.Empty(options.Value);
        Assert.Null(options.Workspace);
        Assert.Null(options.Message);
    }

    [Fact]
    public void Workspace_only_opens_an_empty_interactive_start_in_the_supplied_workspace()
    {
        var options = CommandLineOptions.ParseOptions(["--workspace", @"C:\work space"]);

        Assert.Equal("interactive", options.Command);
        Assert.Empty(options.Value);
        Assert.Equal(@"C:\work space", options.Workspace);
    }

    [Fact]
    public void Parses_a_new_order_with_its_workspace_in_either_option_order()
    {
        var options = CommandLineOptions.ParseOptions(
            ["--workspace", @"C:\work space", "--new-workorder", "Build a widget"]);

        Assert.Equal("--new-workorder", options.Command);
        Assert.Equal("Build a widget", options.Value);
        Assert.Equal(@"C:\work space", options.Workspace);
        Assert.Null(options.Message);
    }

    [Theory]
    [InlineData("--show-workorder")]
    [InlineData("--continue-workorder")]
    public void Parses_existing_order_commands_without_a_workspace(string command)
    {
        var id = Guid.NewGuid().ToString();
        var options = CommandLineOptions.ParseOptions([command, id]);

        Assert.Equal(command, options.Command);
        Assert.Equal(id, options.Value);
        Assert.Null(options.Workspace);
    }

    [Fact]
    public void Parses_a_scripted_continuation_message()
    {
        var options = CommandLineOptions.ParseOptions(
            ["--continue-workorder", Guid.NewGuid().ToString(), "--message", "Use PostgreSQL"]);

        Assert.Equal("Use PostgreSQL", options.Message);
    }

    [Theory]
    [InlineData("--message", "orphan message")]
    [InlineData("--workspace", "workspace", "--message", "orphan message")]
    [InlineData("--workspace")]
    [InlineData("--new-workorder", "Change")]
    [InlineData("--new-workorder", "Change", "--workspace")]
    [InlineData("--new-workorder", " ", "--workspace", "workspace")]
    [InlineData("--new-workorder", "Change", "--workspace", "workspace", "--message", "extra")]
    [InlineData("--new-workorder", "Change", "--workspace", "workspace", "--new-workorder", "duplicate")]
    [InlineData("--show-workorder", "not-a-guid")]
    [InlineData("--show-workorder", "00000000-0000-0000-0000-000000000000")]
    [InlineData("--continue-workorder", "d447e678-05dd-4108-88ea-6ee637026d27", "--workspace", "elsewhere")]
    [InlineData("--show-workorder", "d447e678-05dd-4108-88ea-6ee637026d27", "--message", "extra")]
    [InlineData("--show-workorder", "d447e678-05dd-4108-88ea-6ee637026d27",
        "--continue-workorder", "d447e678-05dd-4108-88ea-6ee637026d27")]
    [InlineData("--unknown", "value")]
    [InlineData("--help", "--workspace", "workspace")]
    public void Rejects_invalid_or_ambiguous_options(params string[] args) =>
        Assert.Throws<ArgumentException>(() => CommandLineOptions.ParseOptions(args));
}
