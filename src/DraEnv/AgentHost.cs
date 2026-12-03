using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Docentric.DraEnv;

/// <summary>
/// Runs Microsoft's own DRA Agent app (the window you know, which signs in, polls and prints) for one
/// environment, in its own process. The only difference from starting the Agent normally is the data folder.
/// </summary>
internal static class AgentHost
{
    public const string Command = "host";

    private static string SelfPath => typeof(AgentHost).Assembly.Location;

    /// <summary>The host process. Started by <see cref="Start"/> and by desktop shortcuts.</summary>
    public static int Run(DraEnvironment environment, string draDir)
    {
        FreeConsole(); // a windowed app from here on; no console window hanging around

        using var mutex = new Mutex(initiallyOwned: true, environment.MutexName, out bool createdNew);
        if (!createdNew)
        {
            BringToFront(environment); // a second click on the shortcut just shows the running one
            return 0;
        }

        environment.WritePid();
        try
        {
            var setup = new AppDomainSetup
            {
                ApplicationName = "DRA " + environment.Name,
                ApplicationBase = draDir,
                ConfigurationFile = Path.Combine(draDir, Dra.AgentExe + ".config"), // DRA's own binding redirects
            };
            AppDomain domain = AppDomain.CreateDomain("DRA " + environment.Name, null, setup);

            var agent = (AgentDomain)domain.CreateInstanceFromAndUnwrap(SelfPath, typeof(AgentDomain).FullName);
            agent.Prepare(environment.Dir, environment.Name);

            // Runs the Agent's own Main on this (STA) thread until its window closes.
            return domain.ExecuteAssembly(Path.Combine(draDir, Dra.AgentExe));
        }
        catch (Exception e)
        {
            Exception shown = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
            File.AppendAllText(Path.Combine(environment.Dir, "DraEnv.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {shown}{Environment.NewLine}");
            MessageBox.Show(shown.Message, $"DRA - {environment.Name}", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            environment.DeletePid();
        }
    }

    /// <summary>Starts the environment's DRA in the background and returns once its window is on the way.</summary>
    public static void Start(DraEnvironment environment, string draDir)
    {
        if (environment.IsRunning)
        {
            BringToFront(environment);
            Console.WriteLine($"'{environment.Name}' is already running.");
            return;
        }

        // Shell-started, so DRA does not inherit this console's output handles: a script that captures
        // 'DraEnv start' output would otherwise wait until DRA closes.
        var process = Process.Start(new ProcessStartInfo(SelfPath, HostArguments(environment, draDir))
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(SelfPath),
        });

        // The host takes the environment's mutex within a moment, or exits with an error it logged.
        for (int i = 0; i < 100 && !environment.IsRunning && !process.HasExited; i++)
        {
            Thread.Sleep(100);
        }

        if (!environment.IsRunning)
        {
            throw new InvalidOperationException($"DRA for '{environment.Name}' did not start. See {Path.Combine(environment.Dir, "DraEnv.log")}");
        }

        Console.WriteLine(environment.SignedInBefore
            ? $"Started DRA for '{environment.Name}'. Its window is titled '... - {environment.Name}'."
            : $"Started DRA for '{environment.Name}'. Sign in when Microsoft asks; then use Printers to pick the printers for this environment.");
    }

    /// <summary>
    /// Closes the environments' DRA windows, all at once, the same as clicking X: DRA finishes the document it is
    /// printing. With <paramref name="force"/>, ends whatever is still open after the wait (an open dialog, a hang).
    /// </summary>
    /// <returns>False when a DRA did not close (it may be printing, or asking something in its window).</returns>
    public static bool Stop(IReadOnlyList<DraEnvironment> environments, bool force)
    {
        var running = new List<(DraEnvironment Environment, Process Process)>();
        foreach (DraEnvironment environment in environments)
        {
            Process process = environment.FindProcess();
            if (process == null)
            {
                Console.WriteLine($"'{environment.Name}' is not running.");
                continue;
            }

            process.CloseMainWindow();
            running.Add((environment, process));
        }

        // A DRA that is idle closes within seconds; one that is printing gets time to finish the document.
        DateTime deadline = DateTime.UtcNow.AddSeconds(force ? 10 : 30);
        bool allStopped = true;
        foreach ((DraEnvironment environment, Process process) in running)
        {
            int wait = Math.Max(0, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
            if (process.WaitForExit(wait))
            {
                Console.WriteLine($"Stopped '{environment.Name}'.");
            }
            else if (force)
            {
                process.Kill();
                process.WaitForExit(5_000);
                environment.DeletePid();
                Console.WriteLine($"Ended '{environment.Name}'.");
            }
            else
            {
                allStopped = false;
                Console.WriteLine($"'{environment.Name}' is still open: it may be printing or asking something in its window. " +
                                  $"Answer it there, or end it with: DraEnv stop {environment.Name} --force");
            }
        }

        return allStopped;
    }

    public static string CreateShortcut(DraEnvironment environment, string draDir)
    {
        string path = ShortcutPath(environment);
        Type type = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(type);
        object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
        Type linkType = link.GetType();
        void Set(string property, object value) => linkType.InvokeMember(property, BindingFlags.SetProperty, null, link, new[] { value });

        Set("TargetPath", SelfPath);
        Set("Arguments", HostArguments(environment, draDir));
        Set("WorkingDirectory", Path.GetDirectoryName(SelfPath));
        Set("IconLocation", Path.Combine(draDir, Dra.AgentExe) + ",0");
        Set("Description", $"Document Routing Agent for {environment.Name}");
        Set("WindowStyle", 7); // minimized: no console flash before the DRA window
        linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        return path;
    }

    public static string ShortcutPath(DraEnvironment environment) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"DRA - {environment.Name}.lnk");

    private static string HostArguments(DraEnvironment environment, string draDir)
    {
        // An environment set to a DRA version finds it by itself, also after 'DraEnv use' changes it.
        var args = new[] { Command, environment.Name };
        return CommandLine.Join(environment.DraVersion != null || string.Equals(draDir, Dra.DefaultInstallDir, StringComparison.OrdinalIgnoreCase)
            ? args
            : args.Concat(new[] { "--dra-dir", draDir }));
    }

    private static void BringToFront(DraEnvironment environment)
    {
        IntPtr window = environment.FindProcess()?.MainWindowHandle ?? IntPtr.Zero;
        if (window != IntPtr.Zero)
        {
            ShowWindow(window, 9 /* SW_RESTORE */);
            SetForegroundWindow(window);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
}

/// <summary>Lives inside the Agent's AppDomain and prepares it before the Agent's Main runs.</summary>
internal sealed class AgentDomain : MarshalByRefObject
{
    public void Prepare(string dataDir, string name)
    {
        DraDataDirectory.Set(dataDir);

        // Every DRA window (main window, Settings, Printers, ...) gets the environment name in its title,
        // so it is always clear which customer a window belongs to.
        string suffix = " - " + name;
        new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(500);
                Application app = Application.Current;
                app?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    foreach (Window window in app.Windows)
                    {
                        // The main window's title is a binding that fills in after load; wait for it, or our
                        // value would replace the binding and leave only the suffix.
                        string title = window.Title;
                        if (!string.IsNullOrEmpty(title) && !title.EndsWith(suffix, StringComparison.Ordinal))
                        {
                            window.Title = title + suffix;
                        }
                    }
                }));
            }
        })
        { IsBackground = true, Name = "DraEnv window titles" }.Start();
    }

    public override object InitializeLifetimeService() => null; // lives as long as the Agent
}
