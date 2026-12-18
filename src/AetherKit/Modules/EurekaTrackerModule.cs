using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherKit.Game;
using AetherKit.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace AetherKit.Modules;

/// <summary>
/// 優雷卡NM追蹤：讀 Eureka Tracker 網站的回報，NM 出現、冷卻快結束、新島重置時通知。
/// 只讀網站的資料，不在網站上回報。
/// </summary>
public sealed class EurekaTrackerModule : IModule
{
    private static readonly Vector4 Red = new(1f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 Green = new(0.5f, 0.9f, 0.5f, 1f);

    private readonly Plugin plugin;

    private readonly EurekaTrackerWindow window;
    private ushort lastTerritory;

    public EurekaTrackerModule(Plugin plugin)
    {
        this.plugin = plugin;
        Tracker = new EurekaTracker(plugin);
        window = new EurekaTrackerWindow(Tracker);
    }

    public EurekaTracker Tracker { get; }

    private EurekaTrackerConfig Config => plugin.Config.EurekaTracker;

    public string Id => "eureka-tracker";
    public string Name => "優雷卡NM追蹤";
    public string Description => "讀 Eureka Tracker 網站（波波露@巴哈姆特）的回報，有人回報 NM 出現、新島重置，或想打的 NM 冷卻快結束時通知。只讀不回報，回報請到網站上按。每次開遊戲都是關著的，要追蹤時再打開。";

    /// <summary>啟用就會連到網站的資料庫，新裝時預設關著。</summary>
    public bool OffByDefault => true;

    /// <summary>每次開遊戲都是關著的，要追蹤時才打開。</summary>
    public bool OffAtStartup => true;

    public void Enable(WindowSystem windows)
    {
        windows.AddWindow(window);
        lastTerritory = 0;
        Tracker.Start();
    }

    public void Disable(WindowSystem windows)
    {
        Tracker.Stop();
        window.IsOpen = false;
        windows.RemoveWindow(window);
    }

    public void OpenWindow() => window.IsOpen = true;

    public void BeforeWindows()
    {
        Tracker.Tick();

        // 進優雷卡時自動開視窗（只在剛進去那一次，關掉就不再開）
        var territory = Services.ClientState.TerritoryType;
        if (territory == lastTerritory) return;
        lastTerritory = territory;

        if (Config.OpenInEureka && EurekaTrackerData.Zones.Any(z => z.Territory == territory))
            window.IsOpen = true;
    }

    public void DrawHeader()
    {
        if (ModuleUi.Action("開啟追蹤視窗"))
            OpenWindow();
        ModuleUi.Command("/aetherkit eureka");
        ImGui.SameLine();
        if (ImGui.SmallButton("開啟網站"))
            Util.OpenLink(EurekaTracker.SiteUrl);

        ModuleUi.Status(Tracker.Status);
        if (Tracker.LastUpdate is { } last)
            ModuleUi.Detail("最後收到資料", last.ToString("HH:mm:ss"));

        if (Tracker.SoundPlaying && ImGui.SmallButton("停止提示音"))
            Tracker.StopSound();
    }

    public IEnumerable<ModuleTab> SettingsTabs
    {
        get
        {
            yield return new ModuleTab("設定", DrawSettings);
            yield return new ModuleTab("NM 列表", DrawList);
        }
    }

    private void DrawSettings()
    {
        ModuleUi.Section("通知");
        ModuleUi.Note($"要通知哪些 NM，在「NM 列表」分頁勾。目前：出現通知 {Config.NotifySpawnCount} 隻、冷卻提醒 {Config.WatchCooldown.Count} 隻。");

        var lead = Config.CooldownLeadMinutes;
        ImGui.SetNextItemWidth(160);
        if (ImGui.SliderInt("冷卻剩幾分鐘時提醒", ref lead, 1, 30))
        {
            Config.CooldownLeadMinutes = lead;
            plugin.Save();
        }

        var reset = Config.NotifyReset;
        if (ImGui.Checkbox("有人回報新島時通知", ref reset))
        {
            Config.NotifyReset = reset;
            plugin.Save();
        }

        ModuleUi.Section("提示音");

        var sound = Config.PlaySound;
        if (ImGui.Checkbox("NM 出現時播提示音", ref sound))
        {
            Config.PlaySound = sound;
            plugin.Save();
        }

        ImGui.SetNextItemWidth(90);
        if (ImGui.BeginCombo("##se", $"<se.{Config.SoundEffect}>"))
        {
            for (var i = 1; i <= 16; i++)
            {
                if (!ImGui.Selectable($"<se.{i}>", i == Config.SoundEffect)) continue;

                Config.SoundEffect = i;
                plugin.Save();
                var effect = i;
                Services.Framework.RunOnFrameworkThread(() => EurekaTracker.PlaySound(effect));
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("試聽"))
        {
            var effect = Config.SoundEffect;
            Services.Framework.RunOnFrameworkThread(() => EurekaTracker.PlaySound(effect));
        }

        ImGui.SameLine();
        var repeat = Config.SoundRepeat;
        ImGui.SetNextItemWidth(100);
        if (ImGui.SliderInt("次##se-repeat", ref repeat, 1, 10))
        {
            Config.SoundRepeat = repeat;
            plugin.Save();
        }

        ModuleUi.Note("跟聊天欄的 <se.1>～<se.16> 同一組聲音，音量照遊戲的系統音效設定。連續響的時候，在追蹤視窗上點一下、按「停止提示音」或關掉模組就停。");

        ModuleUi.Section("追蹤視窗");

        var open = Config.OpenInEureka;
        if (ImGui.Checkbox("進入優雷卡時自動開啟", ref open))
        {
            Config.OpenInEureka = open;
            plugin.Save();
        }

        ModuleUi.Note("跟網站上方一樣，列出「進行中」和「即將可觸發」的 NM。");
    }

    private void DrawList()
    {
        if (ImGui.SmallButton("設回預設"))
        {
            Config.ResetNmSelection();
            plugin.Save();
        }

        ImGui.SameLine();
        ModuleUi.Note("預設：主要 NM（掉寶、王級）出現時通知，不提醒冷卻。");

        var snapshot = Tracker.Current;
        if (snapshot == null)
            ModuleUi.Note("還沒拿到網站的資料，狀態一欄先空著。");

        foreach (var zone in EurekaTrackerData.Zones)
        {
            if (!ImGui.CollapsingHeader($"{EurekaTrackerData.ZoneName(zone.Key)}##list-{zone.Key}", ImGuiTreeNodeFlags.DefaultOpen))
                continue;

            if (!ImGui.BeginTable($"##eureka-{zone.Key}", 5, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit))
                continue;

            ImGui.TableSetupColumn("出現通知");
            ImGui.TableSetupColumn("冷卻提醒");
            ImGui.TableSetupColumn("等級");
            ImGui.TableSetupColumn("NM", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("狀態", ImGuiTableColumnFlags.WidthFixed, 140);
            ImGui.TableHeadersRow();

            // 主要 NM 在前，其它照等級
            foreach (var nm in EurekaTrackerData.Nms.Where(n => n.Zone == zone.Key).OrderBy(n => !n.Main).ThenBy(n => n.Level))
                Row(nm, snapshot);

            ImGui.EndTable();
        }
    }

    private void Row(EurekaTrackerData.Nm nm, EurekaTracker.Snapshot? snapshot)
    {
        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        var spawn = Config.NotifiesSpawn(nm.Id);
        if (ImGui.Checkbox($"##spawn-{nm.Id}", ref spawn))
        {
            Config.SetNotifySpawn(nm.Id, spawn);
            plugin.Save();
        }

        ImGui.TableNextColumn();
        var watch = Config.WatchCooldown.Contains(nm.Id);
        if (ImGui.Checkbox($"##watch-{nm.Id}", ref watch))
        {
            if (watch) Config.WatchCooldown.Add(nm.Id);
            else Config.WatchCooldown.Remove(nm.Id);
            plugin.Save();
        }

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(nm.Level.ToString());

        ImGui.TableNextColumn();
        if (nm.Main) ImGui.TextUnformatted(nm.Name);
        else ImGui.TextDisabled(nm.Name);

        ImGui.TableNextColumn();
        if (snapshot == null) return;

        var (state, left) = snapshot.StateOf(nm);
        switch (state)
        {
            case EurekaTracker.NmState.Active:
                ImGui.TextColored(Red, "出現中");
                break;
            case EurekaTracker.NmState.Cooldown:
                var time = TimeSpan.FromMilliseconds(left);
                ImGui.TextUnformatted($"冷卻 {(int)time.TotalMinutes}:{time.Seconds:00}");
                break;
            case EurekaTracker.NmState.Ready:
                ImGui.TextColored(Green, "冷卻結束");
                break;
            default:
                ImGui.TextDisabled("沒有紀錄");
                break;
        }
    }

    public bool HasSettings(Configuration config) => true;

    public void CopySettings(Configuration from, Configuration to) =>
        to.EurekaTracker = new EurekaTrackerConfig
        {
            NotifySpawn = from.EurekaTracker.NotifySpawn is { } spawn ? new List<string>(spawn) : null,
            WatchCooldown = new List<string>(from.EurekaTracker.WatchCooldown),
            CooldownLeadMinutes = from.EurekaTracker.CooldownLeadMinutes,
            NotifyReset = from.EurekaTracker.NotifyReset,
            PlaySound = from.EurekaTracker.PlaySound,
            SoundEffect = from.EurekaTracker.SoundEffect,
            SoundRepeat = from.EurekaTracker.SoundRepeat,
            OpenInEureka = from.EurekaTracker.OpenInEureka,
        };

    public void Dispose() => Tracker.Dispose();
}
