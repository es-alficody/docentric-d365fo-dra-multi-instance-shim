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

        Each environment has its own DRA settings, sign-in and printers, and can run its own DRA version.
        Start one for customer A, and later another for customer B: each runs in its own DRA window,
        titled with its name.

        Usage
          DraEnv                                   Menu: see environments, start and stop them, add one.
          DraEnv list                              Show environments, their DRA version, and which are running.
          DraEnv add <name> --url <url> --tenant <tenant> [--dra <version>] [--shortcut]
                                                   Add an environment. Example:
                                                   DraEnv add contoso-uat --url https://contoso-uat.sandbox.operations.dynamics.com --tenant contoso.onmicrosoft.com
          DraEnv add <name> --copy-default         Add an environment from the DRA already set up on this machine.
          DraEnv start <name>                      Start DRA for an environment. The first time, sign in when asked.
          DraEnv stop <name> | --all [--force]     Stop DRA for one or all environments.
          DraEnv shortcut <name>                   Put a 'DRA - <name>' shortcut on the desktop that starts it.
          DraEnv remove <name>                     Delete an environment (its settings, sign-in and logs).

        DRA versions
          DraEnv versions                          Show the DRA versions DraEnv can run, and who uses them.
          DraEnv add-version [<installer.msi> | <folder>]
                                                   Keep a DRA version. Unpacks the installer (it installs nothing).
                                                   Without a path: keeps a copy of the installed DRA, for example
                                                   before you install a DRA update.
          DraEnv use <name> <version | installed>  Run an environment on that DRA version. 'installed' follows
                                                   the installed DRA and its updates (the default).
          DraEnv remove-version <version>          Delete a kept DRA version that no environment uses.

        Options
          --dra-dir <dir>   Installed DRA folder, if not the default.

        Environments and DRA versions are kept in {1}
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
                case "versions": return Versions(cli);
                case "add-version": return AddVersion(cli);
                case "use": return Use(cli);
                case "remove-version": return RemoveVersion(cli);
                case AgentHost.Command:
                    cli.AllowOnly("dra-dir");
                    DraEnvironment environment = Environment(cli);
                    return AgentHost.Run(environment, Dra.DirFor(environment, cli));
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
        cli.AllowOnly("dra-dir");
        IReadOnlyList<DraEnvironment> all = DraEnvironment.All();
        if (all.Count == 0)
        {
            Console.WriteLine("No environments yet. Add one with: DraEnv add <name> --url <Dynamics 365 URL> --tenant <tenant>");
            return 0;
        }

        string installed = DraVersions.InstalledVersion(cli)?.Version;
        Console.WriteLine($"  {"#",-3}{"Environment",-22}{"Status",-14}{"DRA",-26}{"Last print/log",-18}Dynamics 365");
        int number = 1;
        foreach (DraEnvironment environment in all)
        {
            string status = environment.IsRunning ? "running" : environment.SignedInBefore ? "stopped" : "not signed in";
            string dra = environment.DraVersion ?? (installed != null ? $"{installed} (installed)" : "installed (missing)");
            string last = environment.LastActivity?.ToString("yyyy-MM-dd HH:mm") ?? "-";
            Console.WriteLine($"  {number++,-3}{environment.Name,-22}{status,-14}{dra,-26}{last,-18}{environment.DynamicsUrl}");
        }

        return 0;
    }

    private static int Add(CommandLine cli)
    {
        cli.AllowOnly("url", "tenant", "copy-default", "dra", "shortcut", "dra-dir");
        string name = cli.Target ?? throw new UsageException("Give the environment a name, for example: DraEnv add contoso-uat --url ... --tenant ...");

        DraEnvironment environment = cli.Has("copy-default")
            ? DraEnvironment.Add(name, null, null, Dra.DefaultDataDir, cli.Get("dra"))
            : DraEnvironment.Add(name, cli.Get("url"), cli.Get("tenant"), null, cli.Get("dra"));

        Console.WriteLine($"Added '{environment.Name}' ({environment.DynamicsUrl}).");
        if (cli.Has("shortcut"))
        {
            Console.WriteLine($"Desktop shortcut: {AgentHost.CreateShortcut(environment, Dra.DirFor(environment, cli))}");
        }

        Console.WriteLine($"Start it with: DraEnv start {environment.Name}");
        return 0;
    }

    private static int Start(CommandLine cli)
    {
        cli.AllowOnly("dra-dir");
        DraEnvironment environment = Environment(cli);
        AgentHost.Start(environment, Dra.DirFor(environment, cli));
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
        DraEnvironment environment = Environment(cli);
        Console.WriteLine($"Created {AgentHost.CreateShortcut(environment, Dra.DirFor(environment, cli))}");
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

    public static int Versions(CommandLine cli)
    {
        cli.AllowOnly("dra-dir");
        IReadOnlyList<DraEnvironment> environments = DraEnvironment.All();
        var versions = DraVersions.Kept().ToList();
        if (DraVersions.InstalledVersion(cli) is { } installed)
        {
            versions.Add(installed);
        }

        if (versions.Count == 0)
        {
            Console.WriteLine("No DRA found. Install DRA, or add a version with: DraEnv add-version <installer.msi>");
            return 0;
        }

        Console.WriteLine($"  {"DRA",-26}{"Used by",-40}Folder");
        foreach (DraVersion version in versions)
        {
            IEnumerable<DraEnvironment> users = version.IsInstalled
                ? environments.Where(e => e.DraVersion == null)
                : environments.Where(e => string.Equals(e.DraVersion, version.Version, StringComparison.OrdinalIgnoreCase));
            string usedBy = string.Join(", ", users.Select(e => e.Name));
            Console.WriteLine($"  {(version.IsInstalled ? $"{version.Version} (installed)" : version.Version),-26}{(usedBy.Length > 0 ? usedBy : "-"),-40}{version.Dir}");
        }

        return 0;
    }

    private static int AddVersion(CommandLine cli)
    {
        cli.AllowOnly("dra-dir");
        string source = cli.Target != null ? CommandLine.NormalizePath(cli.Target) : null;
        if (source == null)
        {
            if (!Dra.IsInstalled(cli))
            {
                throw new UsageException("DRA is not installed here. Give a DRA installer: DraEnv add-version <installer.msi>");
            }

            source = Dra.InstalledDir(cli);
        }

        Console.WriteLine($"Adding the DRA in '{source}'...");
        (DraVersion version, bool added) = DraVersions.Add(source);
        Console.WriteLine(added
            ? $"Added DRA {version.Version}. Use it for an environment with: DraEnv use <name> {version.Version}"
            : $"DraEnv already has DRA {version.Version}.");
        return 0;
    }

    private static int Use(CommandLine cli)
    {
        cli.Allow(2);
        DraEnvironment environment = Environment(cli);
        string version = cli.Argument(1) ?? throw new UsageException($"Say which DRA version, for example: DraEnv use {environment.Name} installed. See: DraEnv versions");
        environment.UseDra(version);
        Console.WriteLine($"'{environment.Name}' now runs {DraName(environment)}" +
                          (environment.IsRunning ? $". Restart it to switch: DraEnv stop {environment.Name}, then DraEnv start {environment.Name}" : "."));
        return 0;
    }

    public static string DraName(DraEnvironment environment) =>
        environment.DraVersion is { } version ? $"DRA {version}" : "the installed DRA";

    private static int RemoveVersion(CommandLine cli)
    {
        cli.AllowOnly();
        string version = cli.Target ?? throw new UsageException("Say which DRA version, for example: DraEnv remove-version 7.0.8199.63");
        DraVersions.Remove(version);
        Console.WriteLine($"Removed DRA {version}.");
        return 0;
    }
}

/// <summary>What you get when you double-click DraEnv.exe: the environments, and keys to start, stop and add.</summary>
internal static class Menu
{
    public static int Run(CommandLine cli)
    {
        cli.AllowOnly("dra-dir");
        string installed = DraVersions.InstalledVersion(cli)?.Version;
        Console.WriteLine($"DRA environments - DraEnv {Program.Version}" + (installed != null ? $", installed DRA {installed}" : ""));

        while (true)
        {
            Console.WriteLine();
            Program.List(cli);
            Console.WriteLine();
            Console.Write("Number = start/stop it, A = add an environment, V = DRA versions, Q = quit: ");
            string answer = Console.ReadLine()?.Trim();
            if (answer == null || answer.Equals("q", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            try
            {
                if (answer.Equals("a", StringComparison.OrdinalIgnoreCase))
                {
                    AddInteractively(cli);
                }
                else if (answer.Equals("v", StringComparison.OrdinalIgnoreCase))
                {
                    VersionsInteractively(cli);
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
                        AgentHost.Start(environment, Dra.DirFor(environment, cli));
                    }
                }
                else if (answer.Length > 0)
                {
                    Console.WriteLine("Type the number of an environment, A, V or Q.");
                }
            }
            catch (UsageException e)
            {
                Console.WriteLine(e.Message);
            }
        }
    }

    private static void AddInteractively(CommandLine cli)
    {
        string name = Ask("Name (for example contoso-uat)");
        bool copy = DraEnvironment.All().Count == 0
            && File.Exists(Path.Combine(Dra.DefaultDataDir, Dra.ConfigFile))
            && YesNo("Copy the settings and sign-in of the DRA already set up on this machine?", defaultYes: false);

        string url = copy ? null : Ask("Dynamics 365 URL (for example https://contoso.operations.dynamics.com)");
        string tenant = copy ? null : Ask("Microsoft Entra tenant (for example contoso.onmicrosoft.com)");
        string dra = AskDraVersion(cli);

        DraEnvironment environment = DraEnvironment.Add(name, url, tenant, copy ? Dra.DefaultDataDir : null, dra);
        Console.WriteLine($"Added '{environment.Name}'.");
        if (YesNo($"Put a 'DRA - {environment.Name}' shortcut on the desktop?", defaultYes: true))
        {
            AgentHost.CreateShortcut(environment, Dra.DirFor(environment, cli));
        }

        if (YesNo("Start it now?", defaultYes: true))
        {
            AgentHost.Start(environment, Dra.DirFor(environment, cli));
        }
    }

    /// <returns>Null for the installed DRA. Only asks when DraEnv keeps other versions.</returns>
    private static string AskDraVersion(CommandLine cli)
    {
        IReadOnlyList<DraVersion> kept = DraVersions.Kept();
        if (kept.Count == 0)
        {
            return null;
        }

        string installed = DraVersions.InstalledVersion(cli)?.Version;
        string answer = Ask($"DRA version: {string.Join(", ", kept.Select(v => v.Version))}, or Enter for the installed DRA" +
                            (installed != null ? $" ({installed})" : ""));
        return string.IsNullOrEmpty(answer) ? null : answer;
    }

    private static void VersionsInteractively(CommandLine cli)
    {
        while (true)
        {
            Console.WriteLine();
            Program.Versions(cli);
            Console.WriteLine();
            Console.WriteLine("To add a DRA version, drag its installer (.msi) here and press Enter.");
            Console.Write("K = keep a copy of the installed DRA, U = choose the DRA for an environment, Enter = back: ");
            string answer = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(answer))
            {
                return;
            }

            try
            {
                if (answer.Equals("u", StringComparison.OrdinalIgnoreCase))
                {
                    IReadOnlyList<DraEnvironment> all = DraEnvironment.All();
                    Program.List(cli);
                    if (!int.TryParse(Ask("Environment number"), out int number) || number < 1 || number > all.Count)
                    {
                        continue;
                    }

                    DraEnvironment environment = all[number - 1];
                    environment.UseDra(AskDraVersion(cli) ?? DraVersions.Installed);
                    Console.WriteLine($"'{environment.Name}' now runs {Program.DraName(environment)}" +
                                      (environment.IsRunning ? ". Stop and start it to switch." : "."));
                    continue;
                }

                string source = answer.Equals("k", StringComparison.OrdinalIgnoreCase) ? Dra.InstalledDir(cli) : CommandLine.NormalizePath(answer);
                Console.WriteLine("Adding...");
                (DraVersion version, bool added) = DraVersions.Add(source);
                Console.WriteLine(added ? $"Added DRA {version.Version}." : $"DraEnv already has DRA {version.Version}.");
            }
            catch (Exception e) when (e is UsageException or InvalidOperationException or IOException)
            {
                Console.WriteLine(e.Message);
            }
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
