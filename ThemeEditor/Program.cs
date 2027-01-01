using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace ThemeEditor;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        // What StartWithClassicDesktopLifetime does, with our own main loop (RunMainLoop).
        var builder = BuildAvaloniaApp().SetupWithClassicDesktopLifetime(args);
        var lifetime = (IClassicDesktopStyleApplicationLifetime)builder.Instance!.ApplicationLifetime!;

        using var running = new CancellationTokenSource();
        var exitCode = 0;
        lifetime.Exit += (_, e) =>
        {
            exitCode = e.ApplicationExitCode;
            running.Cancel();
        };

        ShowMainWindow(lifetime);
        RunMainLoop(Dispatcher.UIThread.MainLoop, running.Token);
        Environment.ExitCode = exitCode;
        return exitCode;
    }

    // Avalonia's own lifetime does this in a method of its own too, so the JIT doesn't keep
    // the main window alive in a local of Main until the app quits.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ShowMainWindow(IClassicDesktopStyleApplicationLifetime lifetime) =>
        lifetime.MainWindow?.Show();

    // Runs the main loop until the app quits. On the Mac, VoiceOver or another accessibility
    // client can press a control that is disabled (Save with no theme open, Create with no sample
    // picked); Avalonia's peers throw ElementNotEnabledException for that, Avalonia.Native ends
    // the run loop with it, and the app would quit (Avalonia 11.3, unchanged in 12). Pressing a
    // disabled control should do nothing, so ignore it and carry on.
    internal static void RunMainLoop(Action<CancellationToken> mainLoop, CancellationToken quit)
    {
        while (true)
        {
            try
            {
                mainLoop(quit);
                return;
            }
            catch (ElementNotEnabledException) when (!quit.IsCancellationRequested)
            {
                Trace.WriteLine("Ignored an accessibility action on a disabled control.");
            }
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
