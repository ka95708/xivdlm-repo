using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace AetherKit.UI;

/// <summary>工具列：橫向一排卡片，滑過展開面板、點一下釘住；右鍵按住拖曳移動整條。</summary>
public sealed class TopBarWindow : Window
{
    private readonly Plugin plugin;
    private readonly Func<Card[]> cards;

    private bool rightHeld;
    private bool rightMoved;

    /// <summary>剛被點一下收起來的卡片：滑鼠離開前不要再滑過展開。</summary>
    private Card? closedByClick;

    public TopBarWindow(Plugin plugin, Func<Card[]> cards) : base("AetherKit##TopBar", ImGuiWindowFlags.None, true)
    {
        this.plugin = plugin;
        this.cards = cards;
        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
    }

    private Theme Theme => plugin.Config.Theme;
    private TopBarConfig Bar => plugin.Config.TopBar;
    private PanelWindow Panels => plugin.Toolbar.Panels;

    public override bool DrawConditions() => Services.ClientState.IsLoggedIn;

    public override void PreDraw()
    {
        Flags = ImGuiWindowFlags.NoTitleBar
                | ImGuiWindowFlags.NoScrollbar
                | ImGuiWindowFlags.NoScrollWithMouse
                | ImGuiWindowFlags.AlwaysAutoResize
                | ImGuiWindowFlags.NoFocusOnAppearing
                | ImGuiWindowFlags.NoNav
                | ImGuiWindowFlags.NoBackground
                | ImGuiWindowFlags.NoMove;

        Position = Bar.Position;
        PositionCondition = ImGuiCond.Always;

        // 卡片貼齊整條的邊，不留內距
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(Theme.Gap, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
    }

    public override void PostDraw() => ImGui.PopStyleVar(2);

    public override void Draw()
    {
        var all = cards();

        // draw list 是依序疊上去的，整條的底必須先畫，所以寬度要先算
        var width = 0f;
        foreach (var card in all)
            width += Paint.ChipWidth(card.Face, ItemStyle.IconAndText, true);
        width += Theme.Gap * Math.Max(0, all.Length - 1);

        var start = ImGui.GetCursorScreenPos();
        Paint.Surface(start, start + new Vector2(width, Theme.BarHeight), Theme.BarBackground);

        for (var i = 0; i < all.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            DrawCard(all[i], i);
        }

        // 卡片之間與四周都有留白，滑過那些地方不該讓面板收起來
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows
                                  | ImGuiHoveredFlags.AllowWhenBlockedByPopup
                                  | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
            Panels.KeepAlive();

        HandleRightDrag();
    }

    private void DrawCard(Card card, int index)
    {
        var open = Panels.IsShowing(card);

        ImGui.PushID(index);
        var clicked = Paint.Chip("card", card.Face, ItemStyle.IconAndText, true, open);
        ImGui.PopID();

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var hovered = ImGui.IsItemHovered();

        // 點一下：釘住不收，再點一次才收
        if (clicked)
        {
            // 點一下收起來時滑鼠還在卡片上，要等滑鼠離開，不然下一幀又滑過展開了
            if (!Panels.TogglePin(card, min, max))
                closedByClick = card;
            return;
        }

        if (!hovered && ReferenceEquals(closedByClick, card))
            closedByClick = null;

        // hover 就展開，不做延遲；有面板被點住時不換
        if (hovered && !Panels.PinnedByClick && !ReferenceEquals(closedByClick, card))
            Panels.Open(card, min, max);
    }

    /// <summary>右鍵按住拖曳移動整條。超過拖曳門檻才算在移動，手按右鍵時免不了抖一兩個像素。</summary>
    private void HandleRightDrag()
    {
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows
                                            | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem
                                            | ImGuiHoveredFlags.AllowWhenBlockedByPopup);

        if (!rightHeld)
        {
            if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                rightHeld = true;
                rightMoved = false;
            }

            return;
        }

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Right))
        {
            rightHeld = false;
            return;
        }

        if (!rightMoved && ImGui.IsMouseDragging(ImGuiMouseButton.Right))
        {
            rightMoved = true;
            MoveBy(ImGui.GetMouseDragDelta(ImGuiMouseButton.Right));
        }
        else if (rightMoved)
        {
            MoveBy(ImGui.GetIO().MouseDelta);
        }
    }

    private void MoveBy(Vector2 delta)
    {
        var viewport = ImGui.GetMainViewport();
        var size = ImGui.GetWindowSize();
        var target = Bar.Position + delta;

        var min = viewport.WorkPos;
        var max = viewport.WorkPos + viewport.WorkSize - size;

        Bar.Position = new Vector2(
            Math.Clamp(target.X, min.X, Math.Max(min.X, max.X)),
            Math.Clamp(target.Y, min.Y, Math.Max(min.Y, max.Y)));

        plugin.Save();
    }
}
