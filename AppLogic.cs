using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace VibranceAdjustor;

/// <summary>
/// Everything that does not touch the NVIDIA driver, kept here so it can be tested
/// without a GPU. Program.Main wires these to NvAPIWrapper.
/// </summary>
public static class AppLogic
{
    public const string SettingsFileName = "userSettings.json";
    public const string LogFileName = "VibranceAdjustor.log";
    private const long MaxLogBytes = 1_000_000;

    // Hand-edited file: allow // comments (the README template has them), trailing
    // commas, and any key casing.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Full path of userSettings.json next to the executable. Launchers such as a
    /// Stream Deck "Open" action start the program with an arbitrary working
    /// directory (often C:\WINDOWS\system32), so the path must never be relative.
    /// </summary>
    public static string SettingsPath(string? baseDirectory = null) =>
        Path.Combine(baseDirectory ?? AppContext.BaseDirectory, SettingsFileName);

    public static string LogPath(string? baseDirectory = null) =>
        Path.Combine(baseDirectory ?? AppContext.BaseDirectory, LogFileName);

    /// <summary>Reads and validates the settings file. Throws with a readable message on any problem.</summary>
    public static Settings LoadSettings(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Settings file not found: {path}", path);

        Settings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Settings file is not valid JSON: {path} ({e.Message})", e);
        }

        if (settings?.Application is null || string.IsNullOrWhiteSpace(settings.Application.Name))
            throw new InvalidDataException($"Settings file has no Application.Name: {path}");
        if (settings.Vibrance is null)
            throw new InvalidDataException($"Settings file has no Vibrance section: {path}");
        RequireLevel(settings.Vibrance.Max, "Vibrance.Max", path);
        RequireLevel(settings.Vibrance.Normal, "Vibrance.Normal", path);
        settings.Application.Name = ProcessName(settings.Application.Name);
        settings.Monitor ??= new Monitor();
        settings.Secondary ??= new Secondary();
        return settings;
    }

    private static void RequireLevel(int? value, string key, string path)
    {
        if (value is null)
            throw new InvalidDataException($"Settings file has no {key}: {path}");
        if (value is < 0 or > 100)
            throw new InvalidDataException($"{key} is {value}; it must be 0 to 100: {path}");
    }

    /// <summary>
    /// The level to set: Vibrance.Max while the application runs, Vibrance.Normal otherwise.
    /// Call only on settings returned by LoadSettings (both values validated).
    /// </summary>
    public static int TargetLevel(Settings settings, bool applicationRunning) =>
        applicationRunning ? settings.Vibrance!.Max!.Value : settings.Vibrance!.Normal!.Value;

    /// <summary>Process name as Process.GetProcessesByName wants it: trimmed, no ".exe".</summary>
    public static string ProcessName(string name)
    {
        name = name.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    /// <summary>Keeps a requested level inside what the driver reports it accepts.</summary>
    public static int ClampLevel(int requested, int minimum, int maximum) =>
        Math.Clamp(requested, minimum, Math.Max(minimum, maximum));

    /// <summary>Validates the configured monitor index against the displays found.</summary>
    public static int MonitorIndex(Settings settings, int displayCount)
    {
        if (displayCount <= 0)
            throw new InvalidOperationException("No NVIDIA displays were found.");
        int index = settings.Monitor.Number;
        if (index < 0 || index >= displayCount)
            throw new InvalidDataException(
                $"Monitor.Number is {index}, but only {displayCount} NVIDIA display(s) exist (valid: 0 to {displayCount - 1}).");
        return index;
    }

    /// <summary>
    /// Full path of the secondary program's executable. ".exe" is appended to Name
    /// when missing. A relative Folder is resolved against the exe's folder, never
    /// the working directory (same launcher problem as the settings file).
    /// </summary>
    public static string SecondaryExecutablePath(Secondary secondary, string? baseDirectory = null) =>
        Path.GetFullPath(
            Path.Combine(secondary.Folder.Trim(), ProcessName(secondary.Name) + ".exe"),
            baseDirectory ?? AppContext.BaseDirectory);

    /// <summary>Process name used for the "already running?" check (no ".exe").</summary>
    public static string SecondaryProcessName(Secondary secondary) => ProcessName(secondary.Name);

    /// <summary>
    /// Starts the secondary program if enabled, configured and not already running.
    /// Never throws: a missing or moved program is logged and skipped, because it
    /// must not stop the vibrance change.
    /// </summary>
    /// <returns>True only if a start was attempted and succeeded.</returns>
    public static bool TryStartSecondary(
        Secondary secondary,
        Func<string, bool> isRunning,
        Func<ProcessStartInfo, Process?> start,
        Action<string> log,
        string? baseDirectory = null)
    {
        if (!secondary.Enable)
            return false;
        if (string.IsNullOrWhiteSpace(secondary.Name) || string.IsNullOrWhiteSpace(secondary.Folder))
        {
            log("Secondary is enabled but Name or Folder is empty in userSettings.json; skipping.");
            return false;
        }

        string processName = SecondaryProcessName(secondary);
        if (isRunning(processName))
        {
            log($"{processName} already running");
            return false;
        }

        string exe;
        try
        {
            exe = SecondaryExecutablePath(secondary, baseDirectory);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            log($"Secondary path is invalid ({secondary.Folder}, {secondary.Name}): {e.Message}; skipping.");
            return false;
        }

        if (!File.Exists(exe))
        {
            log($"Secondary program not found at {exe}. Fix Secondary.Folder in userSettings.json; skipping.");
            return false;
        }

        try
        {
            log($"Starting {exe}");
            start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false });
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            log($"Could not start {exe}: {e.Message}; skipping.");
            return false;
        }
    }

    /// <summary>
    /// Appends a timestamped line to the log next to the exe. Launchers like the
    /// Stream Deck close or hide the console, so the log is the only record of a
    /// failed run. Logging must never crash the program.
    /// </summary>
    public static void AppendLog(string logPath, string message, DateTime? now = null)
    {
        try
        {
            var info = new FileInfo(logPath);
            if (info.Exists && info.Length > MaxLogBytes)
                File.Move(logPath, logPath + ".old", overwrite: true);
            File.AppendAllText(logPath, $"{(now ?? DateTime.Now):yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Read-only install folder or a locked file: console output still happens.
        }
    }
}
