using System;
using System.Collections.Generic;
using System.Numerics;
using AetherKit.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace AetherKit.UI;

/// <summary>
/// 優雷卡NM追蹤視窗：跟網站上方一樣的「進行中」和「即將可觸發」，一個清單一個頁籤，頁籤上帶數量。
/// 為了窄：地區縮成一個字、沒有表頭，回報者、出現時間、條件這些細節放在滑鼠提示。
/// 在視窗上點一下（或按「停止提示音」）就停掉還沒響完的提示音。
/// </summary>
public class EurekaTrackerWindow : Window
{
    private static readonly Vector4 Red = new(1f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 Gold = new(0.95f, 0.78f, 0.4f, 1f);
    private static readonly Vector4 Green = new(0.5f, 0.9f, 0.5f, 1f);

    private static readonly Dictionary<string, Vector4> zoneColors = new()
    {
        ["anemos"] = new(0.6f, 0.9f, 0.6f, 1f),
        ["pagos"] = new(0.7f, 0.9f, 1f, 1f),
        ["pyros"] = new(1f, 0.6f, 0.4f, 1f),
        ["hydatos"] = new(0.45f, 0.65f, 1f, 1f),
    };

    private readonly EurekaTracker tracker;

    public EurekaTrackerWindow(EurekaTracker tracker) : base("優雷卡NM追蹤##AetherKitEureka")
    {
        this.tracker = tracker;
        Size = new Vector2(260, 220);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        // 在視窗上點任何地方都算「聽到了」，停掉還沒響完的提示音
        if (tracker.SoundPlaying && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            tracker.StopSound();

        if (tracker.SoundPlaying && ImGui.SmallButton("停止提示音"))
            tracker.StopSound();

        var snapshot = tracker.Current;
        if (snapshot == null)
        {
            ImGui.TextDisabled($"狀態：{tracker.Status}");
            return;
        }

        var active = snapshot.ActiveList();
        var upcoming = snapshot.UpcomingList();

        if (!ImGui.BeginTabBar("##eureka-tabs")) return;

        // ### 後面是固定的 Id：數字變了頁籤不會被當成新的一個、跳回第一頁
        if (ImGui.BeginTabItem($"進行（{active.Count}）###active"))
        {
            DrawActive(active);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem($"觸發（{upcoming.Count}）###upcoming"))
        {
            DrawUpcoming(upcoming);
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private static void DrawActive(List<EurekaTracker.ActiveEvent> list)
    {
        if (list.Count == 0)
        {
            ImGui.TextDisabled("目前無進行中事件");
            return;
        }

        if (!ImGui.BeginTable("##eureka-active", 3, ImGuiTableFlags.SizingFixedFit))
            return;

        ImGui.TableSetupColumn("##zone");
        ImGui.TableSetupColumn("##nm", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##pull");

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var ev in list)
        {
            var nm = EurekaTrackerData.Find(ev.NmId)!;
            ImGui.TableNextRow();

            var hovered = ZoneCell(nm.Zone, ev.Old ? $"{ev.NmId}-old" : ev.NmId);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(nm.Name);
            if (ev.Old)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("舊島");
            }

            ImGui.TableNextColumn();
            var untilPull = ev.SecondsUntilPull(now);
            if (untilPull > 0) ImGui.TextColored(Gold, $"開打 {MmSs(untilPull)}");
            else ImGui.TextColored(Red, $"已開 {MmSs(-untilPull)}");

            if (!hovered) continue;

            var spawned = DateTimeOffset.FromUnixTimeMilliseconds(ev.SpawnedAt).LocalDateTime;
            var lines = new List<string>
            {
                $"{EurekaTrackerData.ZoneName(nm.Zone)}・{nm.Name}（{nm.Nickname}）",
                $"出現 {spawned:HH:mm}" + (ev.Reporter != null ? $"・{ev.Reporter} 回報" : ""),
                $"開打時間：NM 剩 {MmSs(ev.PullSecondsLeft)}（{(ev.Manual ? "已調整" : "預設")}）",
            };
            if (ev.Old) lines.Add("舊島：有人回報新島前出現的，在舊的島上");
            ImGui.SetTooltip(string.Join("\n", lines));
        }

        ImGui.EndTable();
    }

    private static void DrawUpcoming(List<EurekaTracker.Upcoming> list)
    {
        if (list.Count == 0)
        {
            ImGui.TextDisabled("無即將可觸發 NM");
            return;
        }

        if (!ImGui.BeginTable("##eureka-upcoming", 3, ImGuiTableFlags.SizingFixedFit))
            return;

        ImGui.TableSetupColumn("##zone");
        ImGui.TableSetupColumn("##nm", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##time");

        foreach (var item in list)
        {
            ImGui.TableNextRow();

            var hovered = ZoneCell(item.Nm.Zone, item.Nm.Id);

            ImGui.TableNextColumn();
            ImGui.TextColored(item.InMs <= 0 ? Green : Gold, item.Nm.Name);

            ImGui.TableNextColumn();
            if (item.InMs <= 0) ImGui.TextColored(Green, "現在");
            else ImGui.TextUnformatted(Short(item.InMs / 1000.0));

            if (!hovered) continue;

            var lines = new List<string>
            {
                $"{EurekaTrackerData.ZoneName(item.Nm.Zone)}・{item.Nm.Name}（{item.Nm.Nickname}）",
                $"原因：{item.Reason}",
            };
            if (item.ConditionLeft is > 0 and var left) lines.Add($"條件還能維持 {Short(left)}");
            lines.Add($"觸發小怪等級 = NM 等級 +5（此怪需打 Lv{item.Nm.Level + 5} 小怪）");
            ImGui.SetTooltip(string.Join("\n", lines));
        }

        ImGui.EndTable();
    }

    /// <summary>
    /// 第一欄：一個字的地區。底下墊一個橫跨整列的 Selectable，回傳滑鼠是不是在這一列上（整列共用一個提示）。
    /// </summary>
    private static bool ZoneCell(string zone, string id)
    {
        ImGui.TableNextColumn();
        ImGui.Selectable($"##row-{id}", false, ImGuiSelectableFlags.SpanAllColumns);
        var hovered = ImGui.IsItemHovered();

        ImGui.SameLine(0, 0);
        ImGui.TextColored(zoneColors.GetValueOrDefault(zone, Vector4.One), EurekaTrackerData.ZoneShort(zone));
        return hovered;
    }

    private static string MmSs(double seconds)
    {
        var s = (int)Math.Floor(Math.Max(0, seconds));
        return $"{s / 60:00}:{s % 60:00}";
    }

    /// <summary>跟網站一樣：不到 1 分顯示秒，不到 10 分顯示分秒，再多只顯示分。</summary>
    private static string Short(double seconds)
    {
        var s = (int)Math.Ceiling(Math.Max(0, seconds));
        if (s < 60) return $"{s}s";
        var m = s / 60;
        return m < 10 ? $"{m}m {s % 60:00}s" : $"{m}m";
    }
}
