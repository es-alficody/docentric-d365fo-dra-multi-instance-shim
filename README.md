# DRA Environments

Run one Microsoft Dynamics 365 Document Routing Agent (DRA) per environment, side by side, on one PC.

You work for customer A in the morning and for customer B after lunch, and documents from both must print.
DRA can be set up for only one tenant at a time. **DraEnv** gives each environment its own DRA: its own
settings, its own Microsoft sign-in, and its own printers. Start A's, start B's five minutes later, and close
either one when you are done. Both run at once, each in its own DRA window:

```
Document Routing Agent (7.0.8199.63) - customer-a
Document Routing Agent (7.0.8199.63) - customer-b
```

There are no Windows services, no admin rights, and no copies of DRA. DraEnv is a single `DraEnv.exe`.

## Get started

1. Install DRA as usual (Dynamics 365: **Organization administration > Setup > Network printers >
   Download document routing agent installer**). You do not have to configure it.
2. Download `DraEnv.exe` from the releases and put it anywhere, for example in `C:\Tools`.
3. Double-click `DraEnv.exe`. It shows a menu:

   ```
   DRA environments - DraEnv 1.0.0, DRA 7.0.8199.63

     #  Environment           Status        Last print/log    Dynamics 365
     1  customer-a            running       2026-12-03 09:12  https://customer-a.operations.dynamics.com
     2  customer-b            stopped       2026-12-02 16:40  https://customer-b-uat.sandbox.operations.dynamics.com

   Number = start/stop it, A = add an environment, Q = quit:
   ```

4. Press **A** to add an environment. Give it a name, the Dynamics 365 URL, and the tenant (for example
   `contoso.onmicrosoft.com`). DraEnv can add a desktop shortcut **DRA - name** and start it at once.
5. The first time you start it, DRA asks you to sign in. Sign in with the account you use for that customer.
   Then click **Printers** in the DRA window and pick the printers this environment may use. DRA remembers both.

From then on, start an environment from its desktop shortcut, from the menu, or with `DraEnv start <name>`.
DRA signs in by itself and starts printing. If the environment is already running, its window comes to the front.

In Dynamics 365, each environment's DRA is a separate agent. Its printers show up in **Network printers** as
usual.

## Commands

The menu does the everyday work. Everything is also available as a command, for scripts and for typing:

| Command | What it does |
| --- | --- |
| `DraEnv` | The menu. |
| `DraEnv list` | Shows the environments and which ones are running. |
| `DraEnv add <name> --url <url> --tenant <tenant> [--shortcut]` | Adds an environment. |
| `DraEnv add <name> --copy-default` | Adds an environment from the DRA already set up on this PC: its settings, sign-in and printers. |
| `DraEnv start <name>` | Starts DRA for the environment. |
| `DraEnv stop <name>` | Closes its DRA window. DRA finishes the document it is printing first. |
| `DraEnv stop --all [--force]` | Closes all of them. `--force` ends a DRA that is still open after 10 seconds. |
| `DraEnv shortcut <name>` | Puts a **DRA - name** shortcut on the desktop. |
| `DraEnv remove <name>` | Deletes the environment: its settings, sign-in, printers and logs. |
| `DraEnv help` | Shows all of this. |

Example:

```powershell
DraEnv add contoso-uat --url https://contoso-uat.sandbox.operations.dynamics.com --tenant contoso.onmicrosoft.com --shortcut
DraEnv start contoso-uat
```

If DRA is not installed in the default folder, add `--dra-dir <folder>` or set the `DRAENV_DRA_DIR` variable.

## Where things are

Each environment is a folder in `%LOCALAPPDATA%\Docentric\DraEnv\<name>`. It holds exactly what DRA keeps in its
own data folder:

| File | Contents |
| --- | --- |
| `Microsoft.Dynamics.AX.Framework.DocumentRouting.config` | DRA settings for this environment. |
| `TokenCache2.dat` | The Microsoft sign-in. Encrypted for your Windows user. |
| `Microsoft.Dynamics.AX.Framework.DocumentRouting.ExcludedPrintersSet.xml` | Printers you turned off. |
| `Microsoft.Dynamics.AX.Framework.DocumentRouting.log`, `Logs\` | DRA logs. |
| `DraEnv.log` | Only if DraEnv could not start DRA. |

The environments belong to your Windows user, because the sign-in is encrypted for that user. The DRA that is
set up the normal way on the PC (in `C:\ProgramData`) is not changed, and you can keep using it.

## How it works

DRA's Agent app keeps everything it reads and writes in one data folder, which it looks up in one place
(`FileManager.AppDataDirectory`). To start an environment, DraEnv:

1. Starts a `DraEnv.exe host <name>` process for it. A named lock makes sure each environment runs once.
2. Loads Microsoft's own Agent app from the DRA installation folder into that process, with DRA's own
   configuration file.
3. Points DRA's data folder at the environment's folder, then runs the Agent as if you had started it.
4. Adds the environment name to the titles of DRA's windows, so you always know which customer a window is for.

Everything else is Microsoft's DRA, unchanged: the window, sign-in, Settings, Printers, and printing. When you
update DRA, DraEnv uses the new version the next time you start an environment.

DraEnv creates environments with **Run as Windows service** turned off, so the DRA window itself prints. Keep the
window open (minimized is fine) while you want that environment to print.

DraEnv checks that the DRA version it finds works this way and says so if it does not. It was built and tested
with DRA 7.0.8199.63.

## Build

```powershell
dotnet build src\DraEnv -c Release
```

The result is `dist\DraEnv.exe`, built for .NET Framework 4.8, x86, like DRA. It needs the .NET SDK 8 or later to
build, and only .NET Framework 4.8 to run.
