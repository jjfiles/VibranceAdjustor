using System.Diagnostics;
using NvAPIWrapper;
using NvAPIWrapper.Display;

namespace VibranceAdjustor;

internal class Program
{
    private static readonly string LogFile = AppLogic.LogPath();

    private static int Main()
    {
        try
        {
            Run();
            return 0;
        }
        catch (Exception e)
        {
            // Never die with an unhandled exception: the Stream Deck shows nothing,
            // so the log next to the exe is where a failed run explains itself.
            // ToString keeps inner exceptions (e.g. a missing nvapi64.dll surfaces as
            // a TypeInitializationException whose message alone says nothing).
            Log($"ERROR {e}");
            return 1;
        }
    }

    private static void Run()
    {
        Log($"Run started (working directory: {Environment.CurrentDirectory})");
        Settings settings = AppLogic.LoadSettings(AppLogic.SettingsPath());

        NVIDIA.Initialize();
        try
        {
            SetVibrance(settings);
        }
        finally
        {
            NVIDIA.Unload();
        }
    }

    private static void SetVibrance(Settings settings)
    {
        var displays = Display.GetDisplays();
        var vibrance = displays[AppLogic.MonitorIndex(settings, displays.Length)].DigitalVibranceControl;

        bool appRunning = IsRunning(settings.Application.Name);
        int requested = AppLogic.TargetLevel(settings, appRunning);
        int level = AppLogic.ClampLevel(requested, vibrance.MinimumLevel, vibrance.MaximumLevel);
        if (level != requested)
            Log($"Requested vibrance {requested} is outside the driver range {vibrance.MinimumLevel}-{vibrance.MaximumLevel}; using {level}");

        Log($"{settings.Application.Name} {(appRunning ? "detected" : "not detected")}");
        vibrance.CurrentLevel = level;
        Log($"Vibrance set to {level} (driver now reports {vibrance.CurrentLevel})");

        if (appRunning)
            AppLogic.TryStartSecondary(settings.Secondary, IsRunning, Process.Start, Log);
    }

    private static bool IsRunning(string processName) =>
        Process.GetProcessesByName(processName).Length > 0;

    private static void Log(string message)
    {
        // Log file first: a launcher may hand us a broken stdout, and a console
        // failure must neither lose the log line nor escape Main's catch.
        AppLogic.AppendLog(LogFile, message);
        try { Console.WriteLine(message); } catch (IOException) { }
    }
}
