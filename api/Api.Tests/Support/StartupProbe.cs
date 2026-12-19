using System.Reflection;
using System.Runtime.CompilerServices;

namespace Api.Tests.Support;

internal static class StartupProbe
{
    internal const string Switch = "--foundation-startup-probe";
    internal const string Marker = "Foundation startup probe invoked API entry point.";

    [ModuleInitializer]
    internal static void RunChildMode()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length < 2 || args[1] != Switch)
            return;

        // Invoke the real entry point without DeferredHost or native crash reporting.
        // Normal test invocations never enter this explicitly selected child mode.
        Console.WriteLine(Marker);
        try
        {
            typeof(Program).Assembly.EntryPoint!.Invoke(null, [args.Skip(2).ToArray()]);
            Environment.Exit(0);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            Console.Error.WriteLine(exception.InnerException);
            Environment.Exit(1);
        }
    }
}
