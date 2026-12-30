using Poc.Infrastructure;

namespace Poc.UnitTests.Architecture;

/// <summary>The start-up mode and the database location must agree before either store is touched.</summary>
public sealed class StartupOptionsTests
{
    private static string AbsolutePath => Path.Combine(Path.GetTempPath(), "poc.db");

    [Fact]
    public void Demo_mode_in_memory_is_the_default_and_is_valid()
    {
        var options = new PocOptions();
        Assert.Equal(StartupMode.Demo, options.StartupMode);
        Assert.Null(options.DatabasePath);
        options.Validate();
    }

    [Fact]
    public void Preserve_mode_with_an_absolute_path_is_valid() =>
        new PocOptions { StartupMode = StartupMode.Preserve, DatabasePath = AbsolutePath }.Validate();

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Preserve_mode_without_a_database_file_is_refused_by_name(string? path)
    {
        var error = Assert.Throws<InvalidOperationException>(new PocOptions { StartupMode = StartupMode.Preserve, DatabasePath = path }.Validate);
        Assert.Contains("Poc:DatabasePath is not configured", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("poc.db")]
    [InlineData(":memory:")]
    public void Preserve_mode_refuses_a_path_that_depends_on_the_working_directory_or_is_not_a_file(string path)
    {
        var error = Assert.Throws<InvalidOperationException>(new PocOptions { StartupMode = StartupMode.Preserve, DatabasePath = path }.Validate);
        Assert.Contains("Poc:DatabasePath must be an absolute path", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Demo_mode_with_a_database_file_is_refused_because_demo_would_wipe_it()
    {
        var error = Assert.Throws<InvalidOperationException>(new PocOptions { DatabasePath = AbsolutePath }.Validate);
        Assert.Contains("Poc:DatabasePath", error.Message, StringComparison.Ordinal);
        Assert.Contains("Poc:StartupMode", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_undefined_mode_is_refused_by_name()
    {
        var error = Assert.Throws<InvalidOperationException>(new PocOptions { StartupMode = (StartupMode)7 }.Validate);
        Assert.Contains("Poc:StartupMode", error.Message, StringComparison.Ordinal);
    }
}
