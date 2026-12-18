using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace AetherKit.UI;

/// <summary>
/// 由工具列卡片展開的面板。同一時間只會有一個，所以用一個視窗輪流顯示不同卡片的內容。
/// 大小照內容自動算：分區排在欄裡（欄由左到右、欄裡由上到下），整個面板放不下螢幕時才捲動。
/// </summary>
public sealed class PanelWindow : Window
{
    private const float MinItemWidth = 80f;
    private const float MaxItemWidth = 320f;

    private readonly Plugin plugin;

    private Card? card;
    private Vector2 openerMin;
    private Vector2 openerMax;
    private int lastHoveredFrame = -10;

    /// <summary>上一幀面板多寬，決定要不要往左推（寬度要畫的時候才算得出來）。</summary>
    private float shownWidth;

    /// <summary>點卡片打開的面板：一直開著，直到再點同一張卡片才收。釘住時滑過別的卡片不會換面板。</summary>
    private bool pinnedByClick;

    public PanelWindow(Plugin plugin) : base("AetherKit##Panel", ImGuiWindowFlags.None, true)
    {
        this.plugin = plugin;
        IsOpen = false;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
    }

    private Theme Theme => plugin.Config.Theme;

    public bool PinnedByClick => IsOpen && pinnedByClick;

    public void Open(Card target, Vector2 itemMin, Vector2 itemMax)
    {
        if (!ReferenceEquals(target, card))
            PanelDrag.Cancel();

        card = target;
        openerMin = itemMin;
        openerMax = itemMax;
        lastHoveredFrame = plugin.FrameCount;
        pinnedByClick = false;
        IsOpen = true;
    }

    /// <summary>點了卡片：沒釘住就打開並釘住，已經釘住的是這個就收起來。回傳現在是不是開著。</summary>
    public bool TogglePin(Card target, Vector2 itemMin, Vector2 itemMax)
    {
        if (IsShowing(target) && pinnedByClick)
        {
            Close();
            return false;
        }

        Open(target, itemMin, itemMax);
        pinnedByClick = true;
        return true;
    }

    /// <summary>
    /// 滑鼠還在工具列上（可能只是在卡片之間的留白），不要關。
    /// 沒有這個的話，從卡片滑到旁邊的空隙就會把面板收掉。
    /// </summary>
    public void KeepAlive() => lastHoveredFrame = plugin.FrameCount;

    public bool IsShowing(Card target) => IsOpen && ReferenceEquals(target, card);

    public void Close()
    {
        IsOpen = false;
        pinnedByClick = false;
        PanelDrag.Cancel();
    }

    /// <summary>每幀所有視窗畫完後呼叫：滑鼠離開就收（拖曳中、點住的不收）。</summary>
    public void Tick()
    {
        if (!IsOpen || pinnedByClick) return;

        if (PanelDrag.Active)
        {
            KeepAlive();
            return;
        }

        if (plugin.FrameCount - lastHoveredFrame > 1)
            Close();
    }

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

        // 貼齊卡片左緣、開在正下方；太寬就往左推回畫面內。太高不往上推（會蓋住工具列），而是捲動
        var viewport = ImGui.GetMainViewport();
        var maxX = viewport.WorkPos.X + viewport.WorkSize.X - shownWidth;
        Position = new Vector2(Math.Clamp(openerMin.X, viewport.WorkPos.X, Math.Max(viewport.WorkPos.X, maxX)), openerMax.Y);
        PositionCondition = ImGuiCond.Always;

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(Theme.Gap));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
    }

    public override void PostDraw() => ImGui.PopStyleVar(2);

    /// <summary>一個分區排好的位置。</summary>
    private readonly record struct Placed(Section Section, SectionLayout Layout, Vector2 Offset);

    public override void Draw()
    {
        if (card == null)
        {
            Close();
            return;
        }

        // AllowWhenBlockedByActiveItem 不能少：按住一格的那一刻，那一格變成「作用中」，
        // 沒有這個旗標的話 ImGui 會說視窗沒被滑過，面板在按下時就收起來，點擊永遠不會成立
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows
                                  | ImGuiHoveredFlags.AllowWhenBlockedByPopup
                                  | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
            lastHoveredFrame = plugin.FrameCount;

        var theme = Theme;
        var frame = new PanelFrame(plugin);
        var (placed, content) = Layout(frame, card);

        // 透明橋接：佔住卡片與面板之間的間隙，hover 才不會中斷，但不畫任何東西
        ImGui.Dummy(new Vector2(1, theme.Bridge));

        var origin = ImGui.GetCursorScreenPos();
        var size = Vector2.Min(content, MaxPanelSize());

        shownWidth = size.X;

        Paint.Surface(origin, origin + size, theme.PanelBackground);

        if (ImGui.BeginChild("body", size, false, ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.HorizontalScrollbar))
        {
            var body = ImGui.GetCursorScreenPos();

            foreach (var item in placed)
            {
                ImGui.PushID(item.Section.GetHashCode());
                DrawSection(item.Layout, body + item.Offset);
                ImGui.PopID();
            }

            // 絕對定位的內容不會自己撐開捲動範圍，在右下角補一個元件把寬高都撐出來
            ImGui.SetCursorScreenPos(body + Vector2.Max(Vector2.Zero, content - Vector2.One));
            ImGui.Dummy(Vector2.One);
        }

        ImGui.EndChild();

        PanelDrag.Finish();
    }

    /// <summary>
    /// 排版：整個面板用同一個格寬（照最寬的一格），格子才對齊；
    /// 欄寬取那一欄最寬的分區，欄裡的分區由上到下。回傳含四周內距的內容大小。
    /// </summary>
    private (List<Placed> Placed, Vector2 Size) Layout(PanelFrame frame, Card target)
    {
        var theme = Theme;

        var itemWidth = MinItemWidth;
        foreach (var section in target.Sections)
            itemWidth = MathF.Max(itemWidth, section.ItemWidth(frame));
        itemWidth = MathF.Min(itemWidth, MaxItemWidth);

        var placed = new List<Placed>();
        var x = theme.Padding;
        var bottom = 0f;

        foreach (var column in target.Columns)
        {
            var y = theme.Padding;
            var width = 0f;

            foreach (var section in column)
            {
                var layout = section.Layout(frame, itemWidth);
                placed.Add(new Placed(section, layout, new Vector2(x, y)));

                width = MathF.Max(width, layout.Size.X);
                y += layout.Size.Y + theme.BlockGap;
            }

            bottom = MathF.Max(bottom, y - theme.BlockGap);
            x += width + theme.BlockGap;
        }

        return (placed, new Vector2(x - theme.BlockGap + theme.Padding, bottom + theme.Padding));
    }

    private static void DrawSection(SectionLayout layout, Vector2 origin)
    {
        foreach (var (offset, text, line) in layout.Titles)
        {
            if (line is { } width)
                Paint.GroupTitle(origin + offset, text, width);
            else
                Paint.TitleText(origin + offset, text);
        }

        foreach (var (offset, text) in layout.Hints)
            Paint.Hint(origin + offset, text);

        for (var i = 0; i < layout.Cells.Count; i++)
        {
            var (offset, size, draw) = layout.Cells[i];
            ImGui.SetCursorScreenPos(origin + offset);
            ImGui.PushID(i);
            draw(size);
            ImGui.PopID();
        }

        layout.Targets?.Invoke(origin);
    }

    /// <summary>從卡片下方到螢幕右下角放得下多大。</summary>
    private Vector2 MaxPanelSize()
    {
        var viewport = ImGui.GetMainViewport();
        var bottom = viewport.WorkPos.Y + viewport.WorkSize.Y;
        var top = openerMax.Y + Theme.Bridge;

        return new Vector2(MathF.Max(160f, viewport.WorkSize.X), MathF.Max(80f, bottom - top));
    }
}
