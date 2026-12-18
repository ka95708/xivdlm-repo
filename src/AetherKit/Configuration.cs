using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace AetherKit;

public class Configuration : IPluginConfiguration
{
    /// <summary>
    /// 資料結構不相容地改過時就加一。載入時版本比這個舊，直接換成全新設定 —
    /// 目前沒有要保留的舊資料，不值得為它寫轉換。
    /// </summary>
    public const int CurrentVersion = 11;

    public int Version { get; set; } = CurrentVersion;

    public TopBarConfig TopBar { get; set; } = new();

    public AutoLoginConfig AutoLogin { get; set; } = new();

    public ItemOwnershipConfig ItemOwnership { get; set; } = new();

    public PluginLogConfig PluginLog { get; set; } = new();

    public AutoFateConfig AutoFate { get; set; } = new();

    public BlueMageVaultFarmConfig BlueMageVaultFarm { get; set; } = new();

    public TsaiTouVounouLeveConfig TsaiTouVounouLeve { get; set; } = new();

    public IslandGatherConfig IslandGather { get; set; } = new();

    public RetainerWorkConfig RetainerWork { get; set; } = new();

    public CurrencyDisplayConfig CurrencyDisplay { get; set; } = new();

    public HideOthersConfig HideOthers { get; set; } = new();

    public CraftworksConfig Craftworks { get; set; } = new();

    public EurekaTrackerConfig EurekaTracker { get; set; } = new();

    public CoreConfig Core { get; set; } = new();

    public TweaksConfig Tweaks { get; set; } = new();

    /// <summary>
    /// 停用的模組（存模組的 Id）。記停用的而不是啟用的：之後新增的模組預設就是開著，
    /// 不用每加一個模組就改設定檔版本。
    /// </summary>
    public List<string> DisabledModules { get; set; } = new();

    /// <summary>預設關著的模組（IModule.OffByDefault）裡，使用者打開的（存模組的 Id）。</summary>
    public List<string> EnabledModules { get; set; } = new();

    /// <summary>管理視窗上次停在哪一頁（模組的 Id，或共用頁的代號），重開時回到那裡。</summary>
    public string LastSettingsPage { get; set; } = string.Empty;

    public Theme Theme { get; set; } = new();
}
