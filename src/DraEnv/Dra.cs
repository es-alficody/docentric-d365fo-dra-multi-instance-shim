using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace Docentric.DraEnv;

/// <summary>What DraEnv needs to know about the Document Routing Agent installation.</summary>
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

    /// <summary>The DRA installation: --dra-dir, else the DRAENV_DRA_DIR variable, else where the DRA installer puts it.</summary>
    public static string InstallDir(CommandLine cli)
    {
        string dir = cli?.GetPath("dra-dir")
            ?? NonEmpty(Environment.GetEnvironmentVariable("DRAENV_DRA_DIR"))
            ?? DefaultInstallDir;

        if (!File.Exists(Path.Combine(dir, AgentExe)))
        {
            throw new UsageException(
                $"The Document Routing Agent was not found in '{dir}'. Install it first (Dynamics 365: Organization " +
                "administration > Setup > Network printers > Download document routing agent installer), " +
                "or pass --dra-dir <folder>.");
        }

        return dir;
    }

    /// <summary>The DRA build, read the way DRA reports it to Dynamics 365 (its own assemblies all say 7.0.0.0).</summary>
    public static string VersionIn(string dir)
    {
        string path = Path.Combine(dir, "Microsoft.Dynamics.BusinessPlatform.SharedTypes.dll");
        return File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion : "unknown";
    }

    private static string NonEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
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
