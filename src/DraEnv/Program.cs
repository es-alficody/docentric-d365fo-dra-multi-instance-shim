using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Docentric.DraEnv;

internal static class Program
{
    public static string Version => typeof(Program).Assembly.GetName().Version.ToString(3);

    private const string Help = """
        DraEnv {0} - one Document Routing Agent per Dynamics 365 environment, side by side.

        Each environment has its own DRA settings, sign-in and printers. Start one for customer A,
        and later another for customer B: each runs in its own DRA window, titled with its name.

        Usage
          DraEnv                                   Menu: see environments, start and stop them, add one.
          DraEnv list                              Show environments and which are running.
          DraEnv add <name> --url <url> --tenant <tenant> [--shortcut]
                                                   Add an environment. Example:
                                                   DraEnv add contoso-uat --url https://contoso-uat.sandbox.operations.dynamics.com --tenant contoso.onmicrosoft.com
          DraEnv add <name> --copy-default         Add an environment from the DRA already set up on this machine.
          DraEnv start <name>                      Start DRA for an environment. The first time, sign in when asked.
          DraEnv stop <name> | --all [--force]     Stop DRA for one or all environments.
          DraEnv shortcut <name>                   Put a 'DRA - <name>' shortcut on the desktop that starts it.
          DraEnv remove <name>                     Delete an environment (its settings, sign-in and logs).

        Options
          --dra-dir <dir>   DRA installation folder, if not the default.

        Environments are kept in {1}
        """;

    [STAThread] // DRA's Agent is a WPF app and runs on this thread
    private static int Main(string[] args)
    {
        CommandLine cli = null;
        try
        {
            cli = CommandLine.Parse(args);
            switch (cli.Command)
            {
                case null: return Menu.Run(cli);
                case "list": return List(cli);
                case "add": return Add(cli);
                case "start": return Start(cli);
                case "stop": return Stop(cli);
                case "shortcut": return Shortcut(cli);
                case "remove": return Remove(cli);
                case AgentHost.Command:
                    cli.AllowOnly("dra-dir");
                    return AgentHost.Run(Environment(cli), Dra.InstallDir(cli));
                case "help":
                    Console.WriteLine(Help, Version, DraEnvironment.Root);
                    return 0;
                default:
                    throw new UsageException($"Unknown command '{cli.Command}'. Run 'DraEnv help' for usage.");
            }
        }
        catch (UsageException e)
        {
            return Fail(cli, e.Message, 2);
        }
        catch (Exception e)
        {
            return Fail(cli, "Error: " + e.Message, 1);
        }
    }

    private static int Fail(CommandLine cli, string message, int exitCode)
    {
        if (cli?.Command == AgentHost.Command)
        {
            // No console here: started from a shortcut or by 'start'.
            System.Windows.MessageBox.Show(message, "DRA", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
        else
        {
            Console.Error.WriteLine(message);
        }

        return exitCode;
    }

    private static DraEnvironment Environment(CommandLine cli) =>
        DraEnvironment.Get(cli.Target ?? throw new UsageException($"Say which environment, for example: DraEnv {cli.Command} contoso"));

    public static int List(CommandLine cli)
    {
        cli?.AllowOnly();
        IReadOnlyList<DraEnvironment> all = DraEnvironment.All();
        if (all.Count == 0)
        {
            Console.WriteLine("No environments yet. Add one with: DraEnv add <name> --url <Dynamics 365 URL> --tenant <tenant>");
            return 0;
        }

        Console.WriteLine($"  {"#",-3}{"Environment",-22}{"Status",-14}{"Last print/log",-18}Dynamics 365");
        int number = 1;
        foreach (DraEnvironment environment in all)
        {
            string status = environment.IsRunning ? "running" : environment.SignedInBefore ? "stopped" : "not signed in";
            string last = environment.LastActivity?.ToString("yyyy-MM-dd HH:mm") ?? "-";
            Console.WriteLine($"  {number++,-3}{environment.Name,-22}{status,-14}{last,-18}{environment.DynamicsUrl}");
        }

        return 0;
    }

    private static int Add(CommandLine cli)
    {
        cli.AllowOnly("url", "tenant", "copy-default", "shortcut", "dra-dir");
        string name = cli.Target ?? throw new UsageException("Give the environment a name, for example: DraEnv add contoso-uat --url ... --tenant ...");

        DraEnvironment environment = cli.Has("copy-default")
            ? DraEnvironment.Add(name, null, null, Dra.DefaultDataDir)
            : DraEnvironment.Add(name, cli.Get("url"), cli.Get("tenant"), null);

        Console.WriteLine($"Added '{environment.Name}' ({environment.DynamicsUrl}).");
        if (cli.Has("shortcut"))
        {
            Console.WriteLine($"Desktop shortcut: {AgentHost.CreateShortcut(environment, Dra.InstallDir(cli))}");
        }

        Console.WriteLine($"Start it with: DraEnv start {environment.Name}");
        return 0;
    }

    private static int Start(CommandLine cli)
    {
        cli.AllowOnly("dra-dir");
        AgentHost.Start(Environment(cli), Dra.InstallDir(cli));
        return 0;
    }

    private static int Stop(CommandLine cli)
    {
        cli.AllowOnly("all", "force");
        List<DraEnvironment> targets = cli.Has("all")
            ? DraEnvironment.All().Where(e => e.IsRunning).ToList()
            : new List<DraEnvironment> { Environment(cli) };

        return AgentHost.Stop(targets, cli.Has("force")) ? 0 : 1;
    }

    private static int Shortcut(CommandLine cli)
    {
        cli.AllowOnly("dra-dir");
        Console.WriteLine($"Created {AgentHost.CreateShortcut(Environment(cli), Dra.InstallDir(cli))}");
        return 0;
    }

    private static int Remove(CommandLine cli)
    {
        cli.AllowOnly();
        DraEnvironment environment = Environment(cli);
        environment.Remove();
        string shortcut = AgentHost.ShortcutPath(environment);
        if (File.Exists(shortcut))
        {
            File.Delete(shortcut);
        }

        Console.WriteLine($"Removed '{environment.Name}'.");
        return 0;
    }
}

/// <summary>What you get when you double-click DraEnv.exe: the environments, and keys to start, stop and add.</summary>
internal static class Menu
{
    public static int Run(CommandLine cli)
    {
        cli.AllowOnly("dra-dir");
        string draDir = Dra.InstallDir(cli);
        Console.WriteLine($"DRA environments - DraEnv {Program.Version}, DRA {Dra.VersionIn(draDir)}");

        while (true)
        {
            Console.WriteLine();
            Program.List(null);
            Console.WriteLine();
            Console.Write("Number = start/stop it, A = add an environment, Q = quit: ");
            string answer = Console.ReadLine()?.Trim();
            if (answer == null || answer.Equals("q", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            try
            {
                if (answer.Equals("a", StringComparison.OrdinalIgnoreCase))
                {
                    AddInteractively(draDir);
                }
                else if (int.TryParse(answer, out int number) && number >= 1 && number <= DraEnvironment.All().Count)
                {
                    DraEnvironment environment = DraEnvironment.All()[number - 1];
                    if (environment.IsRunning)
                    {
                        AgentHost.Stop(new[] { environment }, force: false);
                    }
                    else
                    {
                        AgentHost.Start(environment, draDir);
                    }
                }
                else if (answer.Length > 0)
                {
                    Console.WriteLine("Type the number of an environment, A or Q.");
                }
            }
            catch (UsageException e)
            {
                Console.WriteLine(e.Message);
            }
        }
    }

    private static void AddInteractively(string draDir)
    {
        string name = Ask("Name (for example contoso-uat)");
        bool copy = DraEnvironment.All().Count == 0
            && File.Exists(Path.Combine(Dra.DefaultDataDir, Dra.ConfigFile))
            && YesNo("Copy the settings and sign-in of the DRA already set up on this machine?", defaultYes: false);

        DraEnvironment environment = copy
            ? DraEnvironment.Add(name, null, null, Dra.DefaultDataDir)
            : DraEnvironment.Add(
                name,
                Ask("Dynamics 365 URL (for example https://contoso.operations.dynamics.com)"),
                Ask("Microsoft Entra tenant (for example contoso.onmicrosoft.com)"),
                null);

        Console.WriteLine($"Added '{environment.Name}'.");
        if (YesNo($"Put a 'DRA - {environment.Name}' shortcut on the desktop?", defaultYes: true))
        {
            AgentHost.CreateShortcut(environment, draDir);
        }

        if (YesNo("Start it now?", defaultYes: true))
        {
            AgentHost.Start(environment, draDir);
        }
    }

    private static string Ask(string question)
    {
        Console.Write(question + ": ");
        return Console.ReadLine()?.Trim();
    }

    private static bool YesNo(string question, bool defaultYes)
    {
        Console.Write($"{question} {(defaultYes ? "[Y/n]" : "[y/N]")} ");
        string answer = Console.ReadLine()?.Trim();
        return string.IsNullOrEmpty(answer) ? defaultYes : answer.StartsWith("y", StringComparison.OrdinalIgnoreCase);
    }
}
