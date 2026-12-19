using System.Diagnostics;
using Api.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Api.Tests.Support;

internal static class ConfigurationValidation
{
    private const string BackendSecret = "sk_test_startup_not_a_credential";
    private const string WebhookSecret = "whsec_startup_not_a_credential";

    private static Dictionary<string, string?> Settings(string key, string value) => new()
    {
        ["Clerk:Issuer"] = FoundationFactory.Issuer,
        ["Clerk:AuthorizedParties:0"] = FoundationFactory.Origin,
        ["Clerk:BackendSecret"] = BackendSecret,
        ["Clerk:BackendApiUrl"] = "https://directory.alizep.test/v1/",
        ["Clerk:WebhookSecret"] = WebhookSecret,
        ["Cors:Origins:0"] = FoundationFactory.Origin,
        ["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Port=1;Database=unused;Username=unused",
        [key] = value
    };

    public static void AssertInvalidOptions(string key, string value)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(Settings(key, value)).Build());
        services.AddLogging();
        services.AddClerkAuthentication();
        using var provider = services.BuildServiceProvider();
        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<ClerkOptions>>().Value);
        Assert.Contains(key.Replace(":0", "", StringComparison.Ordinal), exception.Message);
        AssertSafe(exception.Message);
    }

    public static async Task AssertStartupRejected(string key, string value, string exceptionType, string diagnostic)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var name in start.Environment.Keys.ToArray())
            if (name.StartsWith("Clerk__", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Cors__", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(name);
        start.ArgumentList.Add(typeof(StartupProbe).Assembly.Location);
        start.ArgumentList.Add(StartupProbe.Switch);
        start.ArgumentList.Add("--applicationName=" + typeof(Program).Assembly.GetName().Name);
        start.ArgumentList.Add("--environment=Testing");
        start.ArgumentList.Add("--urls=http://127.0.0.1:0");
        foreach (var (name, setting) in Settings(key, value))
            start.ArgumentList.Add($"--{name}={setting}");
        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var output = await stdout + await stderr;
            Assert.Equal(1, process.ExitCode);
            Assert.Contains(StartupProbe.Marker, output);
            Assert.Contains(exceptionType + ": " + diagnostic, output);
            Assert.DoesNotContain("ObjectDisposedException", output);
            Assert.DoesNotContain("Now listening on", output);
            AssertSafe(output);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            }
        }
    }

    private static void AssertSafe(string text)
    {
        Assert.DoesNotContain(BackendSecret, text);
        Assert.DoesNotContain(WebhookSecret, text);
    }
}
