using System.IO;
using PCL.Core.App;
using PCL.Core.App.Configuration;

internal static partial class Checks
{
    private static int LocalDataChecks(string scenario)
    {
        var app = Path.Combine(Root, "app");
        var data = Path.Combine(app, ".piglauncher");
        var old = Path.Combine(app, "PCL");
        Require(!Directory.Exists(old) && !File.Exists(Path.Combine(data, "config.v1.yml")) &&
                !File.Exists(Path.Combine(data, "config.v1.json")));
        Directory.CreateDirectory(Path.Combine(old, "Pictures", "相册"));
        Directory.CreateDirectory(Path.Combine(old, "Musics"));
        Directory.CreateDirectory(data);
        var yaml = scenario switch
        {
            "ce" => "LaunchInstanceSelect: 正式实例\nLaunchAdvanceRun: ignored\n",
            "broken" => "PigExpandedWindowDefaultApplied: true\nInvalid: [",
            "upgrade" or "existing" or "json" => """
                PigExpandedWindowDefaultApplied: true
                PigFolderChoiceMade: true
                PigInstanceListGrouping: 2
                LaunchInstanceSelect: 旧实例
                LaunchFolderSelect: '$库\游戏\'
                LaunchRamCustom: 28
                LaunchAdvanceRun: ignored
                LaunchAdvanceJvm: ignored
                UiCustomType: 1
                UiCustomNet: ignored
                UnknownSetting: ignored
                """,
            _ => throw new ArgumentException(scenario)
        };
        File.WriteAllText(Path.Combine(old, "config.v1.yml"), yaml);
        File.WriteAllText(Path.Combine(old, "Setup.ini"), "LaunchInstanceSelect:正式版");
        File.WriteAllText(Path.Combine(old, "Logo.png"), "old");
        File.WriteAllText(Path.Combine(old, "hints.txt"), "hint");
        File.WriteAllText(Path.Combine(old, "Custom.xaml"), "ignored");
        File.WriteAllText(Path.Combine(old, "Pictures", "相册", "1.png"), "image");
        File.WriteAllText(Path.Combine(old, "Musics", "song.mp3"), "audio");
        File.WriteAllText(Path.Combine(old, "Musics", "skip.bat"), "ignored");
        File.WriteAllText(Path.Combine(data, "Logo.png"), "new");
        if (scenario == "existing") File.WriteAllText(Path.Combine(data, "config.v1.yml"), "LaunchInstanceSelect: 新实例");
        if (scenario == "json") File.WriteAllText(Path.Combine(data, "config.v1.json"), """{"LaunchInstanceSelect":"新实例"}""");

        new ConfigService().StartAsync().GetAwaiter().GetResult();
        Run("local-data-" + scenario, () =>
        {
            Require(Paths.Data == data && ConfigService.LocalConfigPath == Path.Combine(data, "config.v1.yml"));
            Require(File.ReadAllText(Path.Combine(old, "config.v1.yml")) == yaml);
            Require(File.ReadAllText(Path.Combine(old, "Setup.ini")) == "LaunchInstanceSelect:正式版");
            Require(File.ReadAllText(Path.Combine(old, "Logo.png")) == "old" &&
                    File.ReadAllText(Path.Combine(data, "Logo.png")) == "new");
            Require(!States.Game.FolderChoiceMade && States.Game.SelectedFolder == "" &&
                    States.Game.SelectedInstance == "" && States.Game.Folders == "");
            Require(Config.Launch.PreLaunchCommand == "" && Config.Preference.Homepage.Type == 0);
            Require(!File.Exists(Path.Combine(data, "Setup.ini")) && !File.Exists(Path.Combine(data, "Custom.xaml")));
            if (scenario == "upgrade")
            {
                Require(ConfigService.HistoricalSelectedInstance == "旧实例" &&
                        ConfigService.HistoricalSelectedFolder == @"$库\游戏\");
                Require(Config.Preference.InstanceListGrouping == 2 && Config.Launch.CustomMemorySize == 28);
                Require(File.ReadAllText(Path.Combine(data, "hints.txt")) == "hint");
                Require(File.ReadAllText(Path.Combine(data, "Pictures", "相册", "1.png")) == "image");
                Require(File.ReadAllText(Path.Combine(data, "Musics", "song.mp3")) == "audio");
                Require(!File.Exists(Path.Combine(data, "Musics", "skip.bat")));
            }
            else
            {
                Require(ConfigService.HistoricalSelectedInstance == (scenario is "existing" or "json" ? "新实例" : ""));
                Require(!File.Exists(Path.Combine(data, "hints.txt")));
            }
        });
        // 等待提供方完成最后一次批量落盘，避免在替换临时配置的瞬间读取。
        Finish();
        if (scenario == "upgrade")
            Run("local-data-upgrade-persisted", () =>
            {
                var text = File.ReadAllText(ConfigService.LocalConfigPath);
                Require(!text.Contains("ignored") && text.Contains("旧实例") && text.Contains("LaunchRamCustom: 28"));
            });
        return Failures == 0 ? 0 : 1;
    }
}
