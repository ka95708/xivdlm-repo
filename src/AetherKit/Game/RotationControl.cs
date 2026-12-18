using System;
using System.Collections.Generic;
using System.Linq;
using AetherKit.Core;
using Dalamud.Plugin.Ipc;

namespace AetherKit.Game;

/// <summary>工具列「戰鬥」面板用的循環插件。</summary>
public enum RotationChoice
{
    None,
    Wrath,
    Rsr
}

/// <summary>
/// 工具列「戰鬥」面板背後的狀態與動作：Wrath／RSR 二選一、自動循環、BossMod AI、Wrath 的選目標方式。
///
/// 狀態在遊戲執行緒每 0.25 秒讀一次（插件有沒有載入、IPC），畫面直接讀記下來的值。
/// 動作都排進 CommandExecutor 用指令做，不借用插件的 IPC 寫入（Wrath 寫入要拿租約，會鎖住它自己的設定畫面）。
/// </summary>
public sealed class RotationControl
{
    private const string WrathName = "WrathCombo";
    private const string RsrName = "RotationSolver";

    /// <summary>切換插件時等卸載、載入最多等多久。</summary>
    private const double SwitchTimeoutSeconds = 20;

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(0.25);

    private readonly Plugin plugin;
    private readonly FeatureLog log = FeatureLog.For("toolbar");

    private readonly ICallGateSubscriber<bool> wrathAuto;
    private readonly ICallGateSubscriber<bool> bossModAi;

    private DateTime nextRefresh = DateTime.MinValue;
    private HashSet<string> loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>RSR 沒有讀自動循環狀態的 IPC，只能自己記按過什麼；剛載入時是關的。</summary>
    private bool rsrAuto;

    /// <summary>切換中：等這些插件卸載，再啟用 enable（null = 只是全部關掉）。</summary>
    private (List<string> WaitUnload, string? Enable, bool Enabling, DateTime Deadline)? switching;

    public RotationControl(Plugin plugin)
    {
        this.plugin = plugin;
        wrathAuto = Services.PluginInterface.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState");
        bossModAi = Services.PluginInterface.GetIpcSubscriber<bool>("BossMod.AI.IsActive");
    }

    /// <summary>目前用哪個循環插件。兩個都載入時算 Wrath（BothLoaded 會是 true）。</summary>
    public RotationChoice Active { get; private set; }

    public bool BothLoaded { get; private set; }

    /// <summary>自動循環開著沒；沒有循環插件或讀不到是 null。</summary>
    public bool? AutoOn { get; private set; }

    /// <summary>BossMod AI 開著沒；BossMod 沒載入（IPC 叫不到）是 null。</summary>
    public bool? AiOn { get; private set; }

    /// <summary>Wrath 傷害職的選目標方式：0 = 最近、1 = 手動、-1 = 其他或讀不到。</summary>
    public int Targeting { get; private set; } = -1;

    /// <summary>正在切換循環插件。</summary>
    public bool Switching => switching != null;

    /// <summary>Wrath 的選目標模式名稱，順序對應 Targeting。</summary>
    private static readonly string[] TargetModes = { "Nearest", "Manual" };

    public void Update()
    {
        var now = DateTime.Now;
        if (now < nextRefresh) return;
        nextRefresh = now + RefreshInterval;

        loaded = Services.PluginInterface.InstalledPlugins
            .Where(p => p.IsLoaded)
            .Select(p => p.InternalName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var wrath = loaded.Contains(WrathName);
        var rsr = loaded.Contains(RsrName);

        if (Active != RotationChoice.Rsr && rsr && !wrath)
            rsrAuto = false;

        Active = wrath ? RotationChoice.Wrath : rsr ? RotationChoice.Rsr : RotationChoice.None;
        BothLoaded = wrath && rsr;

        AutoOn = Active switch
        {
            RotationChoice.Wrath => Query(wrathAuto),
            RotationChoice.Rsr => rsrAuto,
            _ => null
        };

        AiOn = Query(bossModAi);

        Targeting = Active == RotationChoice.Wrath ? Array.IndexOf(TargetModes, WrathIpc.DamageTargeting) : -1;

        AdvanceSwitch(now);
    }

    private static bool? Query(ICallGateSubscriber<bool> subscriber)
    {
        try
        {
            return subscriber.InvokeFunc();
        }
        catch
        {
            return null;
        }
    }

    // ── 動作 ──────────────────────────────────────────────

    /// <summary>換循環插件：先停用另一個，等它真的卸載完才啟用這個，兩個不會同時在跑。</summary>
    public void Choose(RotationChoice target)
    {
        if (Switching || (target == Active && !BothLoaded)) return;

        var enable = target switch
        {
            RotationChoice.Wrath => WrathName,
            RotationChoice.Rsr => RsrName,
            _ => null
        };

        var unload = new[] { WrathName, RsrName }.Where(n => n != enable && loaded.Contains(n)).ToList();

        foreach (var name in unload)
            plugin.Executor.Enqueue($"/xldisablecollection {name}");

        log.Write($"切換循環插件：停用 {(unload.Count == 0 ? "（無）" : string.Join("、", unload))}，啟用 {enable ?? "（無）"}");
        switching = (unload, enable, false, DateTime.Now.AddSeconds(SwitchTimeoutSeconds));
    }

    private void AdvanceSwitch(DateTime now)
    {
        if (switching is not { } s) return;

        if (now > s.Deadline)
        {
            var waiting = s.Enabling ? s.Enable : string.Join("、", s.WaitUnload.Where(loaded.Contains));
            log.Write($"切換循環插件逾時：{waiting} 一直沒有{(s.Enabling ? "載入" : "卸載")}");
            Notify.Error("工具列", $"切換循環插件逾時：{waiting} 一直沒有{(s.Enabling ? "載入" : "卸載")}");
            switching = null;
            return;
        }

        if (!s.Enabling)
        {
            if (s.WaitUnload.Any(loaded.Contains)) return;

            if (s.Enable == null)
            {
                switching = null;
                return;
            }

            plugin.Executor.Enqueue($"/xlenablecollection {s.Enable}");
            switching = (s.WaitUnload, s.Enable, true, now.AddSeconds(SwitchTimeoutSeconds));
            return;
        }

        if (s.Enable != null && loaded.Contains(s.Enable))
        {
            log.Write($"切換循環插件完成：{s.Enable}");
            switching = null;
        }
    }

    public void SetAuto(bool on)
    {
        switch (Active)
        {
            case RotationChoice.Wrath:
                plugin.Executor.Enqueue(on ? "/wrath auto on" : "/wrath auto off");
                break;

            case RotationChoice.Rsr:
                plugin.Executor.Enqueue(on ? "/rotation auto" : "/rotation off");
                rsrAuto = on;
                AutoOn = on;
                break;
        }
    }

    public void ToggleAuto()
    {
        if (AutoOn is { } on && !Switching)
            SetAuto(!on);
    }

    public void SetAi(bool on) => plugin.Executor.Enqueue(on ? "/bmrai on" : "/bmrai off");

    /// <summary>
    /// 改 Wrath 傷害職的選目標方式。這個指令會順便關掉自動循環，
    /// 所以原本開著的話再補一個打開。
    /// </summary>
    public void SetTargeting(int index)
    {
        if (Active != RotationChoice.Wrath || index < 0 || index >= TargetModes.Length) return;

        var commands = $"/wrath auto target damage {TargetModes[index]}";
        if (AutoOn == true)
            commands += "\n/wrath auto on";

        plugin.Executor.Enqueue(commands);
        log.Write($"Wrath 選目標：{TargetModes[index]}（自動循環原本{(AutoOn == true ? "開著，補打開" : "關著")}）");
    }
}
