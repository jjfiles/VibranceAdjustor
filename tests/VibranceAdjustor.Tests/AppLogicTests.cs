using System.ComponentModel;
using System.Diagnostics;
using VibranceAdjustor;
using Xunit;

namespace VibranceAdjustor.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateDirectory(
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "va-tests-" + Guid.NewGuid().ToString("N"))).FullName;

    public string Write(string name, string content)
    {
        string full = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}

public class SettingsPathTests
{
    private const string ValidJson = """
        {
          "Application": { "Name": "VALORANT" },
          "Vibrance": { "Max": 100, "Normal": 50 },
          "Secondary": { "Name": "obs64", "Folder": "I:/obs-studio/bin/64bit", "Enable": true },
          "Monitor": { "Number": 0 }
        }
        """;

    [Fact]
    public void SettingsPath_IsAbsoluteAndNextToTheExe()
    {
        string path = AppLogic.SettingsPath();
        Assert.True(System.IO.Path.IsPathRooted(path));
        Assert.Equal(AppContext.BaseDirectory.TrimEnd('\\', '/'), System.IO.Path.GetDirectoryName(path));
        Assert.Equal("userSettings.json", System.IO.Path.GetFileName(path));
    }

    // Regression for the 2026-12-07 crash: Stream Deck launched the exe with
    // working directory C:\WINDOWS\system32 and the relative read failed there.
    [Fact]
    public void SettingsPath_DoesNotDependOnWorkingDirectory()
    {
        using var exeDir = new TempDir();
        using var elsewhere = new TempDir();
        exeDir.Write("userSettings.json", ValidJson);

        string original = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = elsewhere.Path;
            Settings settings = AppLogic.LoadSettings(AppLogic.SettingsPath(exeDir.Path));
            Assert.Equal("VALORANT", settings.Application.Name);
            Assert.False(File.Exists(System.IO.Path.Combine(elsewhere.Path, "userSettings.json")));
        }
        finally
        {
            Environment.CurrentDirectory = original;
        }
    }

    [Fact]
    public void LoadSettings_ReadsAllSections()
    {
        using var dir = new TempDir();
        Settings s = AppLogic.LoadSettings(dir.Write("userSettings.json", ValidJson));
        Assert.Equal(100, s.Vibrance!.Max!.Value);
        Assert.Equal(50, s.Vibrance.Normal!.Value);
        Assert.Equal("obs64", s.Secondary.Name);
        Assert.True(s.Secondary.Enable);
        Assert.Equal(0, s.Monitor.Number);
    }

    [Fact]
    public void LoadSettings_AcceptsUtf8Bom()
    {
        using var dir = new TempDir();
        string path = System.IO.Path.Combine(dir.Path, "userSettings.json");
        File.WriteAllText(path, ValidJson, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal("VALORANT", AppLogic.LoadSettings(path).Application.Name);
    }

    [Fact]
    public void LoadSettings_MissingFile_NamesThePath()
    {
        using var dir = new TempDir();
        string path = System.IO.Path.Combine(dir.Path, "userSettings.json");
        var e = Assert.Throws<FileNotFoundException>(() => AppLogic.LoadSettings(path));
        Assert.Contains(path, e.Message);
    }

    [Theory]
    [InlineData("{ not json", "not valid JSON")]
    [InlineData("""{ "Vibrance": { "Max": 100, "Normal": 50 } }""", "Application.Name")]
    [InlineData("""{ "Application": { "Name": "" }, "Vibrance": { "Max": 1, "Normal": 1 } }""", "Application.Name")]
    [InlineData("""{ "Application": { "Name": "VALORANT" } }""", "Vibrance")]
    public void LoadSettings_BadContent_ThrowsReadableError(string json, string expected)
    {
        using var dir = new TempDir();
        var e = Assert.Throws<InvalidDataException>(() => AppLogic.LoadSettings(dir.Write("userSettings.json", json)));
        Assert.Contains(expected, e.Message);
    }

    [Theory]
    [InlineData("""{ "Application": { "Name": "VALORANT" }, "Vibrance": { "Normal": 50 } }""", "Vibrance.Max")]
    [InlineData("""{ "Application": { "Name": "VALORANT" }, "Vibrance": { "Max": 100 } }""", "Vibrance.Normal")]
    [InlineData("""{ "Application": { "Name": "VALORANT" }, "Vibrance": { "Max": 101, "Normal": 50 } }""", "0 to 100")]
    [InlineData("""{ "Application": { "Name": "VALORANT" }, "Vibrance": { "Max": 100, "Normal": -1 } }""", "0 to 100")]
    public void LoadSettings_MissingOrInvalidLevel_ThrowsReadableError(string json, string expected)
    {
        using var dir = new TempDir();
        var e = Assert.Throws<InvalidDataException>(() => AppLogic.LoadSettings(dir.Write("userSettings.json", json)));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void LoadSettings_AcceptsCommentsTrailingCommasAndAnyKeyCase()
    {
        using var dir = new TempDir();
        Settings s = AppLogic.LoadSettings(dir.Write("userSettings.json", """
            {
              // the README template carries comments like this
              "application": { "name": "VALORANT", },
              "VIBRANCE": { "max": 80, "normal": 40 }, /* block comment */
            }
            """));
        Assert.Equal("VALORANT", s.Application.Name);
        Assert.Equal(80, s.Vibrance!.Max!.Value);
    }

    [Theory]
    [InlineData("VALORANT.exe")]
    [InlineData("  VALORANT ")]
    [InlineData("VALORANT.EXE")]
    public void LoadSettings_ApplicationName_IsNormalizedToAProcessName(string name)
    {
        using var dir = new TempDir();
        Settings s = AppLogic.LoadSettings(dir.Write("userSettings.json",
            "{ \"Application\": { \"Name\": \"" + name + "\" }, \"Vibrance\": { \"Max\": 100, \"Normal\": 50 } }"));
        Assert.Equal("VALORANT", s.Application.Name);
    }

    [Fact]
    public void LoadSettings_MissingOptionalSections_GetDefaults()
    {
        using var dir = new TempDir();
        Settings s = AppLogic.LoadSettings(dir.Write("userSettings.json",
            """{ "Application": { "Name": "VALORANT" }, "Vibrance": { "Max": 100, "Normal": 50 } }"""));
        Assert.Equal(0, s.Monitor.Number);
        Assert.False(s.Secondary.Enable);
    }
}

public class LevelAndMonitorTests
{
    // Regression for the hardcoded 100: Max must drive the "application detected"
    // level. 80 differs from the old constant, so the old code would fail this.
    [Fact]
    public void TargetLevel_UsesMaxWhenRunningAndNormalOtherwise()
    {
        var s = new Settings { Vibrance = new Vibrance { Max = 80, Normal = 40 } };
        Assert.Equal(80, AppLogic.TargetLevel(s, applicationRunning: true));
        Assert.Equal(40, AppLogic.TargetLevel(s, applicationRunning: false));
    }

    [Theory]
    [InlineData(100, 0, 100, 100)]
    [InlineData(50, 0, 100, 50)]
    [InlineData(100, 0, 63, 63)]
    [InlineData(-5, 0, 100, 0)]
    [InlineData(10, 0, -1, 0)] // driver reports a broken range: never throw
    public void ClampLevel(int requested, int min, int max, int expected) =>
        Assert.Equal(expected, AppLogic.ClampLevel(requested, min, max));

    [Fact]
    public void MonitorIndex_InRange()
    {
        var s = new Settings { Monitor = new Monitor { Number = 1 } };
        Assert.Equal(1, AppLogic.MonitorIndex(s, 2));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(-1, 2)]
    public void MonitorIndex_OutOfRange_ExplainsValidRange(int number, int count)
    {
        var s = new Settings { Monitor = new Monitor { Number = number } };
        var e = Assert.Throws<InvalidDataException>(() => AppLogic.MonitorIndex(s, count));
        Assert.Contains("0 to 1", e.Message);
    }

    [Fact]
    public void MonitorIndex_NoDisplays() =>
        Assert.Throws<InvalidOperationException>(() => AppLogic.MonitorIndex(new Settings(), 0));
}

public class SecondaryTests
{
    private readonly List<string> _log = new();
    private readonly List<ProcessStartInfo> _started = new();

    private bool Run(Secondary s, bool running = false, Func<ProcessStartInfo, Process?>? start = null) =>
        AppLogic.TryStartSecondary(s, _ => running, start ?? (si => { _started.Add(si); return null; }), _log.Add);

    // Regression for the 2026-12-04 crash: OBS moved off the B: drive and
    // Process.Start threw an unhandled Win32Exception.
    [Fact]
    public void MissingFolder_IsLoggedAndSkipped_NotThrown()
    {
        var s = new Secondary { Name = "obs64", Folder = @"B:/obs-studio/bin/64bit", Enable = true };
        Assert.False(Run(s));
        Assert.Empty(_started);
        Assert.Contains(_log, l => l.Contains("not found") && l.Contains("obs64.exe"));
    }

    [Fact]
    public void StartThrowingWin32Exception_IsLoggedAndSkipped()
    {
        using var dir = new TempDir();
        dir.Write("obs64.exe", "");
        var s = new Secondary { Name = "obs64", Folder = dir.Path, Enable = true };
        Assert.False(Run(s, start: _ => throw new Win32Exception(2, "The system cannot find the file specified")));
        Assert.Contains(_log, l => l.StartsWith("Could not start"));
    }

    [Fact]
    public void ExistingProgram_IsStartedWithItsFolderAsWorkingDirectory()
    {
        using var dir = new TempDir();
        string exe = dir.Write("obs64.exe", "");
        var s = new Secondary { Name = "obs64", Folder = dir.Path, Enable = true };
        Assert.True(Run(s));
        var si = Assert.Single(_started);
        Assert.Equal(exe, si.FileName);
        Assert.Equal(dir.Path, si.WorkingDirectory);
    }

    [Fact]
    public void NameWithExeSuffix_IsNotDoubled()
    {
        using var dir = new TempDir();
        string exe = dir.Write("obs64.exe", "");
        var s = new Secondary { Name = "obs64.exe", Folder = dir.Path, Enable = true };
        Assert.Equal(exe, AppLogic.SecondaryExecutablePath(s));
        Assert.Equal("obs64", AppLogic.SecondaryProcessName(s));
        Assert.True(Run(s));
    }

    // Same launcher problem as the settings file, one field over: a relative
    // Folder must resolve next to the exe, not in C:\WINDOWS\system32.
    [Fact]
    public void RelativeFolder_ResolvesAgainstExeFolder_NotWorkingDirectory()
    {
        using var exeDir = new TempDir();
        using var elsewhere = new TempDir();
        string exe = exeDir.Write(System.IO.Path.Combine("obs", "obs64.exe"), "");
        var s = new Secondary { Name = "obs64", Folder = "obs", Enable = true };
        string original = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = elsewhere.Path;
            Assert.True(AppLogic.TryStartSecondary(s, _ => false, si => { _started.Add(si); return null; }, _log.Add, exeDir.Path));
            Assert.Equal(exe, Assert.Single(_started).FileName);
        }
        finally
        {
            Environment.CurrentDirectory = original;
        }
    }

    [Fact]
    public void AlreadyRunning_IsNotStartedAgain()
    {
        var s = new Secondary { Name = "obs64", Folder = "anything", Enable = true };
        Assert.False(Run(s, running: true));
        Assert.Empty(_started);
    }

    [Fact]
    public void Disabled_DoesNothing()
    {
        Assert.False(Run(new Secondary { Name = "obs64", Folder = "x", Enable = false }));
        Assert.Empty(_started);
        Assert.Empty(_log);
    }

    [Theory]
    [InlineData("", "I:/obs")]
    [InlineData("obs64", "")]
    public void EnabledButIncomplete_IsLoggedAndSkipped(string name, string folder)
    {
        Assert.False(Run(new Secondary { Name = name, Folder = folder, Enable = true }));
        Assert.Contains(_log, l => l.Contains("empty"));
    }

    [Fact]
    public void InvalidPathCharacters_AreLoggedNotThrown()
    {
        var s = new Secondary { Name = "obs64", Folder = "I:/bad\0folder", Enable = true };
        Assert.False(Run(s));
        Assert.NotEmpty(_log);
    }
}

public class LogTests
{
    [Fact]
    public void AppendLog_WritesTimestampedLines()
    {
        using var dir = new TempDir();
        string log = AppLogic.LogPath(dir.Path);
        AppLogic.AppendLog(log, "first", new DateTime(2026, 12, 7, 18, 32, 1));
        AppLogic.AppendLog(log, "second", new DateTime(2026, 12, 7, 18, 32, 2));
        Assert.Equal(new[] { "2026-12-07 18:32:01 first", "2026-12-07 18:32:02 second" }, File.ReadAllLines(log));
    }

    [Fact]
    public void AppendLog_RotatesWhenLarge()
    {
        using var dir = new TempDir();
        string log = AppLogic.LogPath(dir.Path);
        File.WriteAllText(log, new string('x', 1_000_001));
        AppLogic.AppendLog(log, "fresh");
        Assert.True(File.Exists(log + ".old"));
        Assert.Single(File.ReadAllLines(log));
    }

    [Fact]
    public void AppendLog_UnwritableLocation_DoesNotThrow()
    {
        using var dir = new TempDir();
        // A directory where the log file should be makes the write fail.
        string log = AppLogic.LogPath(dir.Path);
        Directory.CreateDirectory(log);
        AppLogic.AppendLog(log, "ignored");
    }
}
