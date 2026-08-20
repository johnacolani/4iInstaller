using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FourIInstaller;

internal sealed record InstallerConfig(
    string appName,
    string publisher,
    string publisherUrl,
    string exeName,
    string installFolder,
    string productId,
    string fileAssociationExtension,
    string fileAssociationDescription,
    string releaseDirectory,
    string outputBaseName,
    string stableOutputName,
    bool desktopShortcutDefault);

internal sealed record InstallerMetadata(
    string AppName,
    string Publisher,
    string PublisherUrl,
    string ExeName,
    string InstallFolder,
    string ProductId,
    string FileAssociationExtension,
    string FileAssociationDescription,
    string Version,
    string BuildNumber,
    string PayloadSha256,
    long PayloadLength,
    bool DesktopShortcutDefault);

internal static class Program
{
    private const string Version = "0.1.0";
    private const string TrailerMagic = "4IINSTALLERv1!!!";
    private const int TrailerSize = 16 + sizeof(long) + sizeof(int);

    public static int Main(string[] args)
    {
        try
        {
            if (TryReadEmbeddedPackage(out var package))
                return RunInstaller(package.Metadata, package.PayloadOffset);

            if (args.Length == 0)
            {
                PrintHelp();
                return 0;
            }

            return args[0].ToLowerInvariant() switch
            {
                "init" => InitProject(),
                "doctor" => Doctor(),
                "build" => BuildInstaller(args.Skip(1).ToArray()),
                "version" or "--version" or "-v" => PrintVersion(),
                "help" or "--help" or "-h" => PrintHelpAndReturn(),
                _ => UnknownCommand(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            return 1;
        }
    }

    private static int PrintVersion()
    {
        Console.WriteLine($"4iInstaller {Version}");
        return 0;
    }

    private static int PrintHelpAndReturn()
    {
        PrintHelp();
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("4iInstaller - reusable Flutter Windows installer builder");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  4iinstaller init     Initialize installer config in current Flutter project");
        Console.WriteLine("  4iinstaller doctor   Check project and Windows build prerequisites");
        Console.WriteLine("  4iinstaller build    Build Flutter Windows and create setup EXE");
        Console.WriteLine("  4iinstaller version  Show CLI version");
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintHelp();
        return 1;
    }

    private static string FindProjectRoot()
    {
        var dir = new DirectoryInfo(Environment.CurrentDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "pubspec.yaml")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("No Flutter project found. Run 4iinstaller inside a Flutter project containing pubspec.yaml.");
    }

    private static int InitProject()
    {
        var root = FindProjectRoot();
        var configDir = Path.Combine(root, "installer");
        var configPath = Path.Combine(configDir, "4iInstaller.json");
        Directory.CreateDirectory(configDir);

        if (File.Exists(configPath))
            throw new InvalidOperationException("installer\\4iInstaller.json already exists.");

        var packageName = ReadPubspecName(Path.Combine(root, "pubspec.yaml"));
        var defaultExe = GuessWindowsExeName(root, packageName);

        Console.WriteLine("4iInstaller project setup");
        Console.WriteLine();

        var appName = Ask("Application name", Humanize(packageName));
        var publisher = Ask("Publisher", "4iDeas");
        var publisherUrl = Ask("Publisher website", "https://www.4ideasapp.com");
        var exeName = Ask("Windows executable name", defaultExe);
        var extension = Ask("File extension (optional, e.g. .abc)", "");
        var associationDescription = string.IsNullOrWhiteSpace(extension)
            ? ""
            : Ask("File association description", appName + " File");
        var installFolder = Ask("Program Files folder name", appName);
        var outputBase = Ask("Versioned setup base name", SanitizeFileName(appName) + "-Setup");
        var stableName = Ask("Stable setup filename", SanitizeFileName(appName) + "_Setup.exe");

        var config = new InstallerConfig(
            appName,
            publisher,
            publisherUrl,
            exeName,
            installFolder,
            Guid.NewGuid().ToString().ToUpperInvariant(),
            extension,
            associationDescription,
            "build\\windows\\x64\\runner\\Release",
            outputBase,
            stableName,
            true);

        File.WriteAllText(configPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        Console.WriteLine();
        Console.WriteLine($"Created: {configPath}");
        Console.WriteLine("Next: run 4iinstaller doctor, then 4iinstaller build");
        return 0;
    }

    private static int Doctor()
    {
        var root = FindProjectRoot();
        var failures = 0;

        failures += Check("pubspec.yaml", File.Exists(Path.Combine(root, "pubspec.yaml")), "Flutter project file found");
        failures += Check("Flutter", CommandExists("flutter"), "flutter command available on PATH");
        failures += Check("Windows project", Directory.Exists(Path.Combine(root, "windows")), "windows/ directory exists");
        failures += Check("Installer config", File.Exists(Path.Combine(root, "installer", "4iInstaller.json")), "installer\\4iInstaller.json exists");

        if (CommandExists("flutter"))
        {
            try
            {
                var output = CaptureProcess("flutter", new[] { "config", "--list" }, root);
                failures += Check("Windows desktop", output.Contains("enable-windows-desktop: true", StringComparison.OrdinalIgnoreCase), "Flutter Windows desktop support enabled");
            }
            catch
            {
                failures += Check("Windows desktop", false, "Could not verify Flutter Windows desktop support");
            }
        }

        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "4iInstaller doctor: ready" : $"4iInstaller doctor: {failures} problem(s) found");
        return failures == 0 ? 0 : 1;
    }

    private static int BuildInstaller(string[] args)
    {
        var root = FindProjectRoot();
        var configPath = Path.Combine(root, "installer", "4iInstaller.json");
        if (!File.Exists(configPath))
            throw new FileNotFoundException("installer\\4iInstaller.json is missing. Run 4iinstaller init first.");

        var config = JsonSerializer.Deserialize<InstallerConfig>(File.ReadAllText(configPath))
            ?? throw new InvalidDataException("Could not read installer\\4iInstaller.json.");

        var version = ReadPubspecVersion(Path.Combine(root, "pubspec.yaml"));
        var buildName = version.Name;
        var buildNumber = version.Number;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--build-name" && i + 1 < args.Length) buildName = args[++i];
            else if (args[i] == "--build-number" && i + 1 < args.Length) buildNumber = args[++i];
        }

        if (!CommandExists("flutter"))
            throw new InvalidOperationException("Flutter was not found on PATH.");

        Console.WriteLine($"Building {config.appName} {buildName}+{buildNumber}...");
        RunProcess("flutter", new[] { "build", "windows", "--release", $"--build-name={buildName}", $"--build-number={buildNumber}" }, root);

        var releaseDir = Path.Combine(root, config.releaseDirectory);
        var mainExe = Path.Combine(releaseDir, config.exeName);
        if (!File.Exists(mainExe))
            throw new FileNotFoundException($"Expected Windows executable not found: {mainExe}");

        var installerDir = Path.Combine(root, "installer");
        var outputDir = Path.Combine(installerDir, "Output");
        var workDir = Path.Combine(installerDir, ".4iinstaller-work");
        Directory.CreateDirectory(outputDir);
        if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
        Directory.CreateDirectory(workDir);

        try
        {
            var payloadPath = Path.Combine(workDir, "payload.zip");
            ZipFile.CreateFromDirectory(releaseDir, payloadPath, CompressionLevel.Optimal, false);
            var payloadBytes = File.ReadAllBytes(payloadPath);
            var payloadSha = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();

            var metadata = new InstallerMetadata(
                config.appName,
                config.publisher,
                config.publisherUrl,
                config.exeName,
                config.installFolder,
                config.productId,
                config.fileAssociationExtension,
                config.fileAssociationDescription,
                buildName,
                buildNumber,
                payloadSha,
                payloadBytes.LongLength,
                config.desktopShortcutDefault);

            var metadataBytes = JsonSerializer.SerializeToUtf8Bytes(metadata);
            var selfExe = Environment.ProcessPath ?? throw new InvalidOperationException("Could not locate 4iinstaller.exe.");
            var versioned = Path.Combine(outputDir, $"{config.outputBaseName}-{buildName}.exe");
            File.Copy(selfExe, versioned, true);
            using (var stream = File.Open(versioned, FileMode.Append, FileAccess.Write, FileShare.None))
            {
                stream.Write(payloadBytes);
                stream.Write(metadataBytes);
                using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
                writer.Write(payloadBytes.LongLength);
                writer.Write(metadataBytes.Length);
                writer.Write(Encoding.ASCII.GetBytes(TrailerMagic));
            }

            var stable = Path.Combine(outputDir, config.stableOutputName);
            File.Copy(versioned, stable, true);

            Console.WriteLine();
            Console.WriteLine("SUCCESS");
            Console.WriteLine("Created: " + versioned);
            Console.WriteLine("Stable:  " + stable);
            return 0;
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
        }
    }

    private static bool TryReadEmbeddedPackage(out (InstallerMetadata Metadata, long PayloadOffset) package)
    {
        package = default;
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        using var stream = File.Open(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < TrailerSize) return false;
        stream.Seek(-TrailerSize, SeekOrigin.End);
        using var reader = new BinaryReader(stream, Encoding.UTF8, true);
        var payloadLength = reader.ReadInt64();
        var metadataLength = reader.ReadInt32();
        var magic = Encoding.ASCII.GetString(reader.ReadBytes(16));
        if (magic != TrailerMagic) return false;
        var metadataOffset = stream.Length - TrailerSize - metadataLength;
        var payloadOffset = metadataOffset - payloadLength;
        if (payloadOffset < 0 || payloadLength <= 0 || metadataLength <= 0)
            throw new InvalidDataException("Installer package is damaged.");
        stream.Seek(metadataOffset, SeekOrigin.Begin);
        var metadata = JsonSerializer.Deserialize<InstallerMetadata>(reader.ReadBytes(metadataLength))
            ?? throw new InvalidDataException("Could not read installer metadata.");
        package = (metadata, payloadOffset);
        return true;
    }

    private static int RunInstaller(InstallerMetadata m, long payloadOffset)
    {
        if (!IsAdministrator())
        {
            var self = Environment.ProcessPath ?? throw new InvalidOperationException("Could not locate setup executable.");
            Process.Start(new ProcessStartInfo(self) { UseShellExecute = true, Verb = "runas" });
            return 0;
        }

        var installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), m.InstallFolder);
        StopRunningApp(m.ExeName);
        var staging = Path.Combine(Path.GetTempPath(), "4iInstaller-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var zip = Path.Combine(staging, "payload.zip");
            ExtractPayload(payloadOffset, m.PayloadLength, zip, m.PayloadSha256);
            var appDir = Path.Combine(staging, "app");
            ZipFile.ExtractToDirectory(zip, appDir, true);
            if (!File.Exists(Path.Combine(appDir, m.ExeName)))
                throw new InvalidDataException($"Package does not contain {m.ExeName}.");

            Directory.CreateDirectory(installDir);
            CopyDirectory(appDir, installDir);
            WriteUninstallScript(m, installDir);
            RegisterApplication(m, installDir);
            RegisterFileAssociation(m, installDir);
            CreateShortcuts(m, installDir);

            Console.WriteLine($"{m.AppName} {m.Version} installed successfully.");
            try { Process.Start(new ProcessStartInfo(Path.Combine(installDir, m.ExeName)) { UseShellExecute = true }); } catch { }
            return 0;
        }
        finally
        {
            try { Directory.Delete(staging, true); } catch { }
        }
    }

    private static void ExtractPayload(long offset, long length, string destination, string expectedSha)
    {
        using var source = File.Open(Environment.ProcessPath!, FileMode.Open, FileAccess.Read, FileShare.Read);
        source.Seek(offset, SeekOrigin.Begin);
        using var output = File.Create(destination);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        var remaining = length;
        while (remaining > 0)
        {
            var read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read <= 0) throw new EndOfStreamException("Installer payload ended unexpectedly.");
            output.Write(buffer, 0, read);
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }
        var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (!actual.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Installer payload failed SHA-256 verification.");
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static void RegisterApplication(InstallerMetadata m, string installDir)
    {
        var exe = Path.Combine(installDir, m.ExeName);
        var uninstall = Path.Combine(installDir, "uninstall.ps1");
        using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{{{m.ProductId}}}", true)
            ?? throw new InvalidOperationException("Could not register application with Windows.");
        key.SetValue("DisplayName", m.AppName);
        key.SetValue("DisplayVersion", m.Version);
        key.SetValue("Publisher", m.Publisher);
        key.SetValue("URLInfoAbout", m.PublisherUrl);
        key.SetValue("InstallLocation", installDir);
        key.SetValue("DisplayIcon", exe);
        key.SetValue("UninstallString", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{uninstall}\"");
        key.SetValue("QuietUninstallString", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{uninstall}\" -Quiet");
        key.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);
    }

    private static void RegisterFileAssociation(InstallerMetadata m, string installDir)
    {
        if (string.IsNullOrWhiteSpace(m.FileAssociationExtension)) return;
        var ext = m.FileAssociationExtension.StartsWith('.') ? m.FileAssociationExtension : "." + m.FileAssociationExtension;
        var progId = $"{m.Publisher}.{m.AppName}.File".Replace(" ", "");
        var exe = Path.Combine(installDir, m.ExeName);
        using (var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Classes\{ext}")) k?.SetValue("", progId);
        using (var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Classes\{progId}")) k?.SetValue("", m.FileAssociationDescription);
        using (var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Classes\{progId}\DefaultIcon")) k?.SetValue("", exe + ",0");
        using (var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Classes\{progId}\shell\open\command")) k?.SetValue("", $"\"{exe}\" \"%1\"");
    }

    private static void CreateShortcuts(InstallerMetadata m, string installDir)
    {
        var exe = Path.Combine(installDir, m.ExeName);
        CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), m.AppName + ".lnk"), exe, installDir);
        if (m.DesktopShortcutDefault)
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), m.AppName + ".lnk"), exe, installDir);
    }

    private static void CreateShortcut(string shortcut, string target, string workDir)
    {
        var ps = "$w=New-Object -ComObject WScript.Shell;" +
                 "$s=$w.CreateShortcut('" + EscapePs(shortcut) + "');" +
                 "$s.TargetPath='" + EscapePs(target) + "';" +
                 "$s.WorkingDirectory='" + EscapePs(workDir) + "';" +
                 "$s.IconLocation='" + EscapePs(target) + ",0';$s.Save()";
        RunProcess("powershell.exe", new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", ps }, workDir);
    }

    private static void WriteUninstallScript(InstallerMetadata m, string installDir)
    {
        var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), m.AppName + ".lnk");
        var start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), m.AppName + ".lnk");
        var ext = string.IsNullOrWhiteSpace(m.FileAssociationExtension) ? "" : (m.FileAssociationExtension.StartsWith('.') ? m.FileAssociationExtension : "." + m.FileAssociationExtension);
        var progId = $"{m.Publisher}.{m.AppName}.File".Replace(" ", "");
        var sb = new StringBuilder();
        sb.AppendLine("param([switch]$Quiet)");
        sb.AppendLine("$ErrorActionPreference='SilentlyContinue'");
        sb.AppendLine("if(-not $Quiet){Add-Type -AssemblyName System.Windows.Forms;$r=[System.Windows.Forms.MessageBox]::Show('Remove " + EscapePs(m.AppName) + " from this computer?','" + EscapePs(m.AppName) + " Uninstall','YesNo','Question');if($r -ne 'Yes'){exit 0}}");
        sb.AppendLine("Get-Process -Name '" + EscapePs(Path.GetFileNameWithoutExtension(m.ExeName)) + "' -ErrorAction SilentlyContinue | Stop-Process -Force");
        sb.AppendLine("Remove-Item -LiteralPath 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{" + EscapePs(m.ProductId) + "}' -Recurse -Force");
        if (!string.IsNullOrWhiteSpace(ext))
        {
            sb.AppendLine("Remove-Item -LiteralPath 'HKLM:\\SOFTWARE\\Classes\\" + EscapePs(ext) + "' -Recurse -Force");
            sb.AppendLine("Remove-Item -LiteralPath 'HKLM:\\SOFTWARE\\Classes\\" + EscapePs(progId) + "' -Recurse -Force");
        }
        sb.AppendLine("Remove-Item -LiteralPath '" + EscapePs(desktop) + "' -Force");
        sb.AppendLine("Remove-Item -LiteralPath '" + EscapePs(start) + "' -Force");
        sb.AppendLine("$dir='" + EscapePs(installDir) + "'");
        sb.AppendLine("Start-Process cmd.exe -WindowStyle Hidden -ArgumentList '/c',('timeout /t 2 /nobreak >nul & rmdir /s /q \"'+$dir+'\"')");
        File.WriteAllText(Path.Combine(installDir, "uninstall.ps1"), sb.ToString(), new UTF8Encoding(false));
    }

    private static bool IsAdministrator()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var principal = new System.Security.Principal.WindowsPrincipal(identity);
        return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    private static void StopRunningApp(string exeName)
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exeName)))
        {
            try { if (!p.CloseMainWindow() || !p.WaitForExit(2500)) p.Kill(true); } catch { }
            finally { p.Dispose(); }
        }
    }

    private static int Check(string name, bool ok, string detail)
    {
        Console.WriteLine($"[{(ok ? "OK" : "FAIL")}] {name}: {detail}");
        return ok ? 0 : 1;
    }

    private static bool CommandExists(string command)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("where.exe", command)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            p?.WaitForExit(5000);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }

    private static void RunProcess(string fileName, IEnumerable<string> args, string workingDirectory)
    {
        var psi = new ProcessStartInfo(fileName) { WorkingDirectory = workingDirectory, UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {fileName}.");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"{fileName} failed with exit code {process.ExitCode}.");
    }

    private static string CaptureProcess(string fileName, IEnumerable<string> args, string workingDirectory)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {fileName}.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    private static string Ask(string label, string defaultValue)
    {
        Console.Write($"{label} [{defaultValue}]: ");
        var value = Console.ReadLine();
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();
    }

    private static string ReadPubspecName(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            var t = line.Trim();
            if (t.StartsWith("name:")) return t[5..].Trim().Split('#')[0].Trim();
        }
        return "flutter_app";
    }

    private static (string Name, string Number) ReadPubspecVersion(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            var t = line.Trim();
            if (!t.StartsWith("version:")) continue;
            var raw = t[8..].Trim().Split('#')[0].Trim();
            var plus = raw.IndexOf('+');
            return plus >= 0 ? (raw[..plus], raw[(plus + 1)..]) : (raw, "0");
        }
        throw new InvalidDataException("Could not read version from pubspec.yaml.");
    }

    private static string GuessWindowsExeName(string root, string packageName)
    {
        var cmake = Path.Combine(root, "windows", "CMakeLists.txt");
        if (File.Exists(cmake))
        {
            foreach (var line in File.ReadLines(cmake))
            {
                var t = line.Trim();
                const string token = "set(BINARY_NAME \"";
                if (t.StartsWith(token) && t.EndsWith("\")"))
                    return t[token.Length..^2] + ".exe";
            }
        }
        return packageName + ".exe";
    }

    private static string Humanize(string value) => string.Join(" ", value.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(x => char.ToUpperInvariant(x[0]) + x[1..]));
    private static string SanitizeFileName(string value) => string.Concat(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsWhiteSpace(c) ? '-' : c));
    private static string EscapePs(string value) => value.Replace("'", "''");
}
