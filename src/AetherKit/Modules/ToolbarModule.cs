using System;
using System.Collections.Generic;
using AetherKit.Game;
using AetherKit.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace AetherKit.Modules;

/// <summary>
/// 工具列模組：畫面上一條工具列、滑過展開的面板、快捷鍵、自動循環開著時的游標提示。
/// 內容寫死在 UI/ToolbarLayout.cs；設定檔只存位置與拖進自訂區的套裝、情感動作。
///
/// 物件在插件載入時就建好，啟用與否只決定要不要加視窗、聽按鍵；
/// 其他地方拿 plugin.Toolbar 的東西永遠不會是 null。
/// </summary>
public sealed class ToolbarModule : IModule
{
    private readonly Plugin plugin;
    private readonly TopBarWindow topBar;
    private readonly Card[] cards;

    public ToolbarModule(Plugin plugin)
    {
        this.plugin = plugin;
        Rotation = new RotationControl(plugin);
        cards = ToolbarLayout.Build(plugin, Rotation);
        Hotkeys = new HotkeyManager(ToolbarLayout.HotkeyCells(cards));
        Panels = new PanelWindow(plugin);
        topBar = new TopBarWindow(plugin, () => cards);
    }

    public string Id => "toolbar";
    public string Name => "工具列";
    public string Description => "畫面上一條工具列，滑過展開面板：插件、戰鬥開關、套裝、情感動作。";

    public RotationControl Rotation { get; }
    public HotkeyManager Hotkeys { get; }
    public PanelWindow Panels { get; }

    public void Enable(WindowSystem windows)
    {
        windows.AddWindow(topBar);
        windows.AddWindow(Panels);
        Services.Framework.Update += OnUpdate;
    }

    public void Disable(WindowSystem windows)
    {
        Panels.Close();
        windows.RemoveWindow(topBar);
        windows.RemoveWindow(Panels);
        Services.Framework.Update -= OnUpdate;
        Hotkeys.Reset();
    }

    private void OnUpdate(IFramework framework)
    {
        Rotation.Update();
        Hotkeys.Update();
    }

    /// <summary>ImGui 是否在打字只能在繪製執行緒問，快照起來給在遊戲迴圈裡跑的快捷鍵用。</summary>
    public void BeforeWindows()
    {
        var io = ImGui.GetIO();
        Hotkeys.ImGuiWantsKeyboard = io.WantCaptureKeyboard || io.WantTextInput;
    }

    /// <summary>
    /// 視窗畫完之後：面板要不要收起來，等所有視窗都回報過「有沒有被滑過」才判斷；
    /// 游標提示畫在最上層，不會被視窗蓋住。
    /// </summary>
    public void AfterWindows()
    {
        Panels.Tick();

        if (Services.ClientState.IsLoggedIn)
            CursorOverlay.Draw(plugin);
    }

    public Action? DrawPage => DrawHelp;

    private void DrawHelp()
    {
        ModuleUi.Section("使用方式");
        ModuleUi.Note("滑過卡片展開面板，點一下卡片釘住不收。右鍵按住工具列拖曳移動位置。");
        ModuleUi.Note("套裝、情感動作可以拖進「自訂」區，在自訂區裡拖曳調整順序，拖回原處移出。");

        ModuleUi.Section("快捷鍵");
        foreach (var cell in ToolbarLayout.HotkeyCells(cards))
            ModuleUi.Detail(cell.Label, HotkeyManager.Describe(cell.Hotkey!));
    }

    public bool HasSettings(Configuration config) =>
        config.TopBar.GearsetPins.Count > 0 || config.TopBar.EmotePins is { Count: > 0 };

    public void CopySettings(Configuration from, Configuration to) => to.TopBar = from.TopBar;

    public void Dispose() => Services.Framework.Update -= OnUpdate;
}
