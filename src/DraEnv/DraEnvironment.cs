using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace Docentric.DraEnv;

/// <summary>
/// One Dynamics 365 environment with its own DRA: a folder that holds exactly what DRA keeps in its data
/// folder (settings, sign-in token cache, excluded printers, logs). The folder name is the environment name.
/// </summary>
internal sealed class DraEnvironment
{
    private static readonly Regex ValidName = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$");

    private DraEnvironment(string name, string dir)
    {
        Name = name;
        Dir = dir;
    }

    public string Name { get; }
    public string Dir { get; }

    /// <summary>%LOCALAPPDATA%\Docentric\DraEnv: per Windows user, because DRA's sign-in is encrypted for that user.</summary>
    public static string Root =>
        Environment.GetEnvironmentVariable("DRAENV_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Docentric", "DraEnv");

    public string DynamicsUrl => Setting("ida:AXResourceId");
    public string Tenant => Setting("ida:Tenant");
    public bool SignedInBefore => File.Exists(Path.Combine(Dir, Dra.TokenFile));

    private string DraVersionFile => Path.Combine(Dir, "dra-version.txt");

    /// <summary>The DRA version this environment runs, or null for the installed DRA (which follows its updates).</summary>
    public string DraVersion =>
        File.Exists(DraVersionFile) && File.ReadAllText(DraVersionFile).Trim() is { Length: > 0 } version ? version : null;

    /// <param name="version">A version DraEnv keeps, or "installed".</param>
    public void UseDra(string version)
    {
        if (string.Equals(version, DraVersions.Installed, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(DraVersionFile);
            return;
        }

        DraVersion kept = DraVersions.Find(version ?? "") ?? throw new UsageException(
            $"DraEnv does not have DRA {version}. Add it with: DraEnv add-version <installer.msi>. " +
            $"Versions: {string.Join(", ", DraVersions.Kept().Select(v => v.Version).Concat(new[] { DraVersions.Installed }))}");
        File.WriteAllText(DraVersionFile, kept.Version);
    }

    public DateTime? LastActivity
    {
        get
        {
            string log = Path.Combine(Dir, Dra.LogFile);
            return File.Exists(log) ? File.GetLastWriteTime(log) : null;
        }
    }

    public static IReadOnlyList<DraEnvironment> All() =>
        Directory.Exists(Root)
            ? Directory.GetDirectories(Root)
                .Where(d => File.Exists(Path.Combine(d, Dra.ConfigFile)))
                .Select(d => new DraEnvironment(Path.GetFileName(d), d))
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : new List<DraEnvironment>();

    public static DraEnvironment Get(string name)
    {
        DraEnvironment found = All().FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        if (found == null)
        {
            string known = string.Join(", ", All().Select(e => e.Name));
            throw new UsageException($"There is no environment '{name}'." + (known.Length > 0 ? $" Known: {known}." : " Add one with: DraEnv add"));
        }

        return found;
    }

    /// <summary>
    /// Creates the environment with DRA settings filled in, so the first start only asks you to sign in.
    /// Or, with <paramref name="copyFrom"/>, starts from another DRA data folder (its settings, sign-in and printers).
    /// </summary>
    public static DraEnvironment Add(string name, string dynamicsUrl, string tenant, string copyFrom, string draVersion = null)
    {
        if (!ValidName.IsMatch(name ?? ""))
        {
            throw new UsageException("Use a short name of letters, digits, '.', '-' or '_', for example: contoso-uat");
        }

        if (draVersion != null && !string.Equals(draVersion, DraVersions.Installed, StringComparison.OrdinalIgnoreCase) && DraVersions.Find(draVersion) == null)
        {
            throw new UsageException($"DraEnv does not have DRA {draVersion}. Add it first with: DraEnv add-version <installer.msi>");
        }

        string dir = Path.Combine(Root, name);
        if (All().Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new UsageException($"Environment '{name}' already exists.");
        }

        Directory.CreateDirectory(dir);
        var environment = new DraEnvironment(name, dir);
        if (copyFrom != null)
        {
            foreach (string file in new[] { Dra.ConfigFile, Dra.TokenFile, Dra.ExcludedPrintersFile })
            {
                string source = Path.Combine(copyFrom, file);
                if (File.Exists(source))
                {
                    File.Copy(source, Path.Combine(dir, file));
                }
            }

            if (!File.Exists(Path.Combine(dir, Dra.ConfigFile)))
            {
                Directory.Delete(dir, recursive: true);
                throw new UsageException($"No DRA settings found in '{copyFrom}'.");
            }

            // The copy must still be its own agent in Dynamics 365, and it must poll itself.
            environment.Update(config =>
            {
                SetAppSetting(config, "ida:ApplicationId", Guid.NewGuid().ToString("D"));
                SetAppSetting(config, "ida:RunAsWindowsService", "False");
            });
        }
        else
        {
            var uri = ParseDynamicsUrl(dynamicsUrl);
            if (string.IsNullOrWhiteSpace(tenant))
            {
                throw new UsageException("Give the Microsoft Entra tenant, for example: --tenant contoso.onmicrosoft.com");
            }

            var config = new XmlDocument();
            config.LoadXml("<?xml version=\"1.0\" encoding=\"utf-8\"?><configuration><appSettings /></configuration>");
            SetAppSetting(config, "ida:AADInstance", "https://login.microsoftonline.com/");
            SetAppSetting(config, "ida:Tenant", tenant.Trim());
            SetAppSetting(config, "ida:AXResourceId", uri.GetLeftPart(UriPartial.Authority));

            // DRA makes up a new ID on every read until settings are saved; fix one now so this stays one agent in Dynamics 365.
            SetAppSetting(config, "ida:ApplicationId", Guid.NewGuid().ToString("D"));
            SetAppSetting(config, "ida:RunAsWindowsService", "False");
            config.Save(Path.Combine(dir, Dra.ConfigFile));
        }

        if (draVersion != null)
        {
            environment.UseDra(draVersion);
        }

        return environment;
    }

    public void Remove()
    {
        if (IsRunning)
        {
            throw new UsageException($"'{Name}' is running. Stop it first: DraEnv stop {Name}");
        }

        Directory.Delete(Dir, recursive: true);
    }

    // ---- running state --------------------------------------------------------------------------------

    /// <summary>Held by the host process for as long as this environment's DRA runs.</summary>
    public string MutexName => @"Local\Docentric.DraEnv." + Name.ToLowerInvariant();

    private string PidFile => Path.Combine(Dir, "DraEnv.pid");

    public bool IsRunning
    {
        get
        {
            if (Mutex.TryOpenExisting(MutexName, out Mutex mutex))
            {
                mutex.Dispose();
                return true;
            }

            return false;
        }
    }

    public void WritePid() => File.WriteAllText(PidFile, Process.GetCurrentProcess().Id.ToString());

    public void DeletePid()
    {
        try
        {
            File.Delete(PidFile);
        }
        catch (IOException)
        {
        }
    }

    public Process FindProcess()
    {
        if (!IsRunning || !File.Exists(PidFile) || !int.TryParse(File.ReadAllText(PidFile).Trim(), out int pid))
        {
            return null;
        }

        try
        {
            Process process = Process.GetProcessById(pid);
            return string.Equals(process.ProcessName, "DraEnv", StringComparison.OrdinalIgnoreCase) ? process : null;
        }
        catch (ArgumentException)
        {
            return null; // exited
        }
    }

    // ---- settings ---------------------------------------------------------------------------------------

    private string Setting(string key)
    {
        try
        {
            var config = new XmlDocument { XmlResolver = null };
            config.Load(Path.Combine(Dir, Dra.ConfigFile));
            return (config.SelectSingleNode($"/configuration/appSettings/add[@key='{key}']") as XmlElement)?.GetAttribute("value");
        }
        catch (Exception e) when (e is IOException or XmlException)
        {
            return null;
        }
    }

    private void Update(Action<XmlDocument> change)
    {
        string path = Path.Combine(Dir, Dra.ConfigFile);
        var config = new XmlDocument { XmlResolver = null };
        config.Load(path);
        change(config);
        config.Save(path);
    }

    private static Uri ParseDynamicsUrl(string url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new UsageException("Give the Dynamics 365 URL, for example: --url https://contoso.operations.dynamics.com");
        }

        return uri;
    }

    private static void SetAppSetting(XmlDocument config, string key, string value)
    {
        var appSettings = (XmlElement)config.SelectSingleNode("/configuration/appSettings");
        var entry = (XmlElement)appSettings.SelectSingleNode($"add[@key='{key}']");
        if (entry == null)
        {
            entry = config.CreateElement("add");
            entry.SetAttribute("key", key);
            appSettings.AppendChild(entry);
        }

        entry.SetAttribute("value", value);
    }
}
