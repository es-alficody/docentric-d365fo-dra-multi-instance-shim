using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Docentric.DraEnv;

/// <summary>What DraEnv needs to know about Document Routing Agent installations.</summary>
internal static class Dra
{
    public const string AgentExe = "Microsoft.Dynamics.AX.Framework.DocumentRouting.Agent.exe";
    public const string ConfigFile = "Microsoft.Dynamics.AX.Framework.DocumentRouting.config";
    public const string LogFile = "Microsoft.Dynamics.AX.Framework.DocumentRouting.log";
    public const string TokenFile = "TokenCache2.dat";
    public const string ExcludedPrintersFile = "Microsoft.Dynamics.AX.Framework.DocumentRouting.ExcludedPrintersSet.xml";

    private const string FolderName = "Microsoft Dynamics 365 for Operations - Document Routing";

    /// <summary>Where DRA keeps its data when DraEnv is not involved: the "default" DRA on this machine.</summary>
    public static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", FolderName);

    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), FolderName);

    /// <summary>The installed DRA: --dra-dir, else the DRAENV_DRA_DIR variable, else where the DRA installer puts it.</summary>
    public static string InstalledDir(CommandLine cli) =>
        cli?.GetPath("dra-dir")
        ?? (Environment.GetEnvironmentVariable("DRAENV_DRA_DIR") is { Length: > 0 } dir ? CommandLine.NormalizePath(dir) : null)
        ?? DefaultInstallDir;

    public static bool IsInstalled(CommandLine cli) => File.Exists(Path.Combine(InstalledDir(cli), AgentExe));

    /// <summary>The DRA an environment runs: the version it was set to use, else the installed DRA.</summary>
    public static string DirFor(DraEnvironment environment, CommandLine cli)
    {
        if (environment.DraVersion is { } version)
        {
            return DraVersions.Find(version)?.Dir ?? throw new UsageException(
                $"'{environment.Name}' uses DRA {version}, which DraEnv does not have. Add it with: DraEnv add-version <installer.msi>, " +
                $"or use the installed DRA: DraEnv use {environment.Name} installed");
        }

        if (!IsInstalled(cli))
        {
            throw new UsageException(
                $"The Document Routing Agent was not found in '{InstalledDir(cli)}'. Install it (Dynamics 365: Organization " +
                "administration > Setup > Network printers > Download document routing agent installer), " +
                $"or give '{environment.Name}' a DRA version that DraEnv keeps: DraEnv use {environment.Name} <version>.");
        }

        return InstalledDir(cli);
    }

    /// <summary>The DRA build as DRA reports it to Dynamics 365 (its own assemblies all say 7.0.0.0).</summary>
    public static string VersionIn(string dir)
    {
        foreach (string file in new[] { "Microsoft.Dynamics.BusinessPlatform.SharedTypes.dll", AgentExe })
        {
            string path = Path.Combine(dir, file);
            if (File.Exists(path) && FileVersionInfo.GetVersionInfo(path).FileVersion is { Length: > 0 } version)
            {
                return version.Trim();
            }
        }

        return null;
    }
}

/// <summary>One DRA build that DraEnv can run.</summary>
internal sealed class DraVersion(string version, string dir, bool isInstalled)
{
    public string Version { get; } = version;
    public string Dir { get; } = dir;
    public bool IsInstalled { get; } = isInstalled;
}

/// <summary>
/// DRA versions kept by DraEnv, next to the environments, so that each customer can stay on the DRA that works
/// for them. The DRA installer replaces the installed version on update; these copies are not touched by it.
/// </summary>
internal static class DraVersions
{
    public const string Installed = "installed";

    public static string Root => Path.Combine(DraEnvironment.Root, "_dra");

    public static IReadOnlyList<DraVersion> Kept() =>
        Directory.Exists(Root)
            ? Directory.GetDirectories(Root)
                .Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal) && File.Exists(Path.Combine(d, Dra.AgentExe)))
                .Select(d => new DraVersion(Path.GetFileName(d), d, false))
                .OrderBy(v => ParseOrZero(v.Version))
                .ToList()
            : new List<DraVersion>();

    public static DraVersion Find(string version) =>
        Kept().FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));

    /// <summary>The installed DRA, if there is one.</summary>
    public static DraVersion InstalledVersion(CommandLine cli) =>
        Dra.IsInstalled(cli) ? new DraVersion(Dra.VersionIn(Dra.InstalledDir(cli)) ?? "unknown", Dra.InstalledDir(cli), true) : null;

    /// <summary>
    /// Keeps a DRA version: unpacked from a DRA installer (.msi, nothing is installed), or copied from a DRA folder.
    /// </summary>
    /// <returns>The kept version, and false when DraEnv already had it.</returns>
    public static (DraVersion Version, bool Added) Add(string source)
    {
        Directory.CreateDirectory(Root);
        string staging = Path.Combine(Root, ".add-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(staging);
        try
        {
            string draDir;
            if (File.Exists(source) && source.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
                Unpack(source, staging);
                draDir = Directory.GetFiles(staging, Dra.AgentExe, SearchOption.AllDirectories).Select(Path.GetDirectoryName).FirstOrDefault()
                    ?? throw new UsageException($"'{source}' does not contain the Document Routing Agent.");
            }
            else if (File.Exists(Path.Combine(source, Dra.AgentExe)))
            {
                draDir = Path.Combine(staging, "dra");
                CopyDirectory(source, draDir);
            }
            else
            {
                throw new UsageException($"'{source}' is neither a DRA installer (.msi) nor a DRA folder.");
            }

            string version = Dra.VersionIn(draDir) ?? throw new UsageException($"Could not read the DRA version in '{source}'.");
            if (Find(version) is { } existing)
            {
                return (existing, false);
            }

            string target = Path.Combine(Root, version);
            Directory.Move(draDir, target);
            return (new DraVersion(version, target, false), true);
        }
        finally
        {
            TryDelete(staging);
        }
    }

    public static void Remove(string version)
    {
        DraVersion kept = Find(version) ?? throw new UsageException($"DraEnv does not have DRA {version}. See: DraEnv versions");
        string[] users = DraEnvironment.All().Where(e => string.Equals(e.DraVersion, kept.Version, StringComparison.OrdinalIgnoreCase)).Select(e => e.Name).ToArray();
        if (users.Length > 0)
        {
            throw new UsageException($"DRA {kept.Version} is used by {string.Join(", ", users)}. Switch them first: DraEnv use <name> <version | installed>");
        }

        Directory.Delete(kept.Dir, recursive: true);
    }

    /// <summary>An administrative install: msiexec only unpacks the files. No admin rights, no registry, no service.</summary>
    private static void Unpack(string msi, string target)
    {
        // The DRA folder is deep; the short (8.3) form of the target keeps msiexec under MAX_PATH.
        string shortTarget = ShortPath(target);
        string log = Path.Combine(Root, "last-msiexec.log"); // outside the staging folder, which is deleted
        using Process process = Process.Start(new ProcessStartInfo("msiexec.exe",
            CommandLine.Join(new[] { "/a", msi, "/qn", "/l*", log, "TARGETDIR=" + shortTarget }))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Could not unpack '{msi}': msiexec exit code {process.ExitCode}. See {log}");
        }
    }

    private static string ShortPath(string path)
    {
        var buffer = new StringBuilder(1024);
        return GetShortPathName(path, buffer, buffer.Capacity) is > 0 and < 1024 ? buffer.ToString() : path;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (string dir in Directory.GetDirectories(source))
        {
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
        }
    }

    private static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static Version ParseOrZero(string version) => System.Version.TryParse(version, out Version v) ? v : new Version(0, 0);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferLength);
}

/// <summary>
/// Moves DRA to another data folder. DRA resolves every file it uses (settings, sign-in token cache,
/// excluded printers, logs) through one cached property, FileManager.AppDataDirectory. Setting it before
/// anything reads it moves the whole agent. Verified against DRA 7.0.8199.63.
/// </summary>
internal static class DraDataDirectory
{
    private const string FileManagerType =
        "Microsoft.Dynamics.AX.Framework.DocumentRouting.Runtime.FileManager, Microsoft.Dynamics.AX.Framework.DocumentRouting.Runtime";

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic;

    public static void Set(string path)
    {
        PropertyInfo property = Property(out object fileManager);
        MethodInfo setter = property.GetSetMethod(nonPublic: true) ?? throw Unsupported("FileManager.AppDataDirectory has no setter");
        setter.Invoke(fileManager, new object[] { path });

        if (!string.Equals((string)property.GetValue(fileManager), path, StringComparison.OrdinalIgnoreCase))
        {
            throw Unsupported("FileManager.AppDataDirectory ignored the new value");
        }
    }

    private static PropertyInfo Property(out object fileManager)
    {
        Type type = Type.GetType(FileManagerType, throwOnError: true);
        PropertyInfo instance = type.GetProperty("Instance", Any | BindingFlags.Static) ?? throw Unsupported("FileManager.Instance not found");
        fileManager = instance.GetValue(null) ?? throw Unsupported("FileManager.Instance returned null");
        return fileManager.GetType().GetProperty("AppDataDirectory", Any | BindingFlags.Instance)
            ?? throw Unsupported("FileManager.AppDataDirectory not found");
    }

    private static Exception Unsupported(string what) => new MissingMemberException(
        $"This DRA version is not supported by DraEnv: {what}. Please report it with your DRA version.");
}
