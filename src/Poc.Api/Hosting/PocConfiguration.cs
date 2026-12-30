using Poc.Infrastructure;

namespace Poc.Api.Hosting;

/// <summary>Reads the <c>Poc</c> section the same way for the API and for the commands that run beside it.</summary>
public static class PocConfiguration
{
    /// <summary>Binds and validates. A mode it does not recognise, or settings that contradict each other, stop the process here.</summary>
    public static PocOptions Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new PocOptions();
        configuration.GetSection("Poc").Bind(options);
        // A relative schema path means "next to the application", not "relative to wherever the process was started": the working
        // directory differs under `dotnet run`, a service manager or a container, and the build copies the schema beside the binaries.
        if (!Path.IsPathRooted(options.SchemaPath)) options.SchemaPath = Path.Combine(AppContext.BaseDirectory, options.SchemaPath);
        // An empty value is how an environment variable says "not set".
        if (string.IsNullOrWhiteSpace(options.DatabasePath)) options.DatabasePath = null;
        options.Validate();
        return options;
    }
}
