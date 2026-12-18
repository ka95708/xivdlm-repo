using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherKit.UI;

/// <summary>
/// 面板裡寫死的一格：指令、開關、選項。套裝與情感動作是從遊戲讀的，在 PanelSections 裡另外畫。
/// 一格的大小由面板決定（同一個面板一樣寬），Draw 時游標已經放在左上角。
/// </summary>
public abstract class Cell
{
    protected Cell(string label) => Label = label;

    public string Label { get; }

    /// <summary>剛好放得下內容要多寬。</summary>
    public abstract float NaturalWidth();

    public abstract void Draw(Vector2 size);

    protected static Theme Theme => Plugin.Instance.Config.Theme;
}

/// <summary>按下去執行指令（一行一個，跟巨集一樣可以用 /wait）。</summary>
public sealed class CommandCell : Cell
{
    private readonly ActionItem face;
    private readonly string command;

    public CommandCell(string label, string command, uint icon = 0) : base(label)
    {
        this.command = command;
        face = new ActionItem { Label = label, IconId = icon };
    }

    public override float NaturalWidth() => Paint.ItemWidth(face);

    public override void Draw(Vector2 size)
    {
        if (Paint.Item("cmd", face, size, ItemStyle.IconAndText) && !Paint.WasDragged())
            Plugin.Instance.Executor.Enqueue(command);
    }
}

/// <summary>
/// 開關：左邊名稱、右邊一個 switch，整列都可以點。
/// get 回 null = 讀不到狀態（不能按）；blocked 回原因 = 現在不能按（變灰，滑過寫原因）。
/// </summary>
public sealed class SwitchCell : Cell
{
    private readonly Func<bool?> get;
    private readonly Action<bool> set;
    private readonly Func<string?>? blocked;

    public SwitchCell(string label, Func<bool?> get, Action<bool> set, Func<string?>? blocked = null, Hotkey? hotkey = null)
        : base(label)
    {
        this.get = get;
        this.set = set;
        this.blocked = blocked;
        Hotkey = hotkey;
    }

    public Hotkey? Hotkey { get; }

    /// <summary>不能按的原因；可以按是 null。</summary>
    public string? BlockedReason() => blocked?.Invoke() ?? (get() == null ? "讀不到狀態" : null);

    /// <summary>點一下、按快捷鍵都走這裡。</summary>
    public void Toggle()
    {
        if (BlockedReason() == null && get() is { } on)
            set(!on);
    }

    public override float NaturalWidth()
    {
        var theme = Theme;
        return theme.Padding * 2 + ImGui.CalcTextSize(Label).X + theme.Gap * 3 + Paint.SwitchWidth;
    }

    public override void Draw(Vector2 size)
    {
        var theme = Theme;
        var reason = BlockedReason();
        var enabled = reason == null;

        var clicked = ImGui.InvisibleButton("switch", size);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();

        draw.AddRectFilled(min, max, Paint.Color(theme.RowBackground), theme.Rounding);
        if (enabled && (hovered || ImGui.IsItemActive()))
            draw.AddRectFilled(min, max, Paint.Color(ImGui.IsItemActive() ? theme.RowActive : theme.RowHover), theme.Rounding);

        var textY = min.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
        draw.AddText(new Vector2(min.X + theme.Padding, textY), Paint.Color(enabled ? theme.TextPrimary : theme.TextSecondary), Label);

        var switchMin = new Vector2(max.X - theme.Padding - Paint.SwitchWidth, min.Y + (size.Y - Paint.SwitchHeight) / 2f);
        Paint.Switch(draw, switchMin, get() == true, enabled);

        if (hovered)
        {
            var tip = reason != null ? $"不能按：{reason}" : get() == true ? "開著：按一下關掉" : "關著：按一下打開";
            if (Hotkey is { IsSet: true } key)
                tip += $"\n快捷鍵：{Game.HotkeyManager.Describe(key)}";
            ImGui.SetTooltip(tip);
        }

        if (clicked && enabled && !Paint.WasDragged())
            Toggle();
    }
}

/// <summary>
/// 幾個選項選一個：左邊名稱、右邊一排分段按鈕（名稱空白時分段撐滿整列）。
/// get 回 -1 = 目前不是其中任何一個，都不亮。
/// </summary>
public sealed class ChoiceCell : Cell
{
    private const float SegmentPadding = 8f;

    private readonly string[] options;
    private readonly Func<int> get;
    private readonly Action<int> set;
    private readonly Func<string?>? blocked;

    public ChoiceCell(string label, string[] options, Func<int> get, Action<int> set, Func<string?>? blocked = null) : base(label)
    {
        this.options = options;
        this.get = get;
        this.set = set;
        this.blocked = blocked;
    }

    private float SegmentsWidth()
    {
        var width = 0f;
        foreach (var option in options)
            width += ImGui.CalcTextSize(option).X + SegmentPadding * 2;
        return width;
    }

    public override float NaturalWidth()
    {
        var theme = Theme;
        var label = Label.Length > 0 ? ImGui.CalcTextSize(Label).X + theme.Gap * 3 : 0f;
        return theme.Padding * 2 + label + SegmentsWidth();
    }

    public override void Draw(Vector2 size)
    {
        var theme = Theme;
        var reason = blocked?.Invoke();
        var enabled = reason == null;
        var current = get();

        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        var draw = ImGui.GetWindowDrawList();

        draw.AddRectFilled(min, max, Paint.Color(theme.RowBackground), theme.Rounding);

        var textY = min.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
        if (Label.Length > 0)
            draw.AddText(new Vector2(min.X + theme.Padding, textY), Paint.Color(enabled ? theme.TextPrimary : theme.TextSecondary), Label);

        // 有名稱：分段靠右、照字寬；沒有名稱：撐滿整列、平均分
        var height = size.Y - theme.Gap * 2;
        var stretch = Label.Length == 0;
        var available = size.X - theme.Padding * 2;
        var x = stretch ? min.X + theme.Padding : max.X - theme.Padding - SegmentsWidth();
        var y = min.Y + theme.Gap;
        var rounding = theme.Rounding * 0.75f;

        for (var i = 0; i < options.Length; i++)
        {
            var width = stretch ? available / options.Length : ImGui.CalcTextSize(options[i]).X + SegmentPadding * 2;
            var segMin = new Vector2(x, y);
            var segMax = segMin + new Vector2(width, height);

            ImGui.SetCursorScreenPos(segMin);
            var clicked = ImGui.InvisibleButton($"seg{i}", segMax - segMin);
            var hovered = ImGui.IsItemHovered();
            var selected = i == current;

            var flags = options.Length == 1 ? ImDrawFlags.RoundCornersAll
                : i == 0 ? ImDrawFlags.RoundCornersLeft
                : i == options.Length - 1 ? ImDrawFlags.RoundCornersRight
                : ImDrawFlags.RoundCornersNone;

            if (selected)
                draw.AddRectFilled(segMin, segMax, Paint.Color(enabled ? theme.Accent with { W = 0.55f } : theme.RowActive), rounding, flags);
            else if (enabled && hovered)
                draw.AddRectFilled(segMin, segMax, Paint.Color(theme.RowHover), rounding, flags);

            draw.AddRect(segMin, segMax, Paint.Color(theme.ChipBorder), rounding, flags);

            var text = ImGui.CalcTextSize(options[i]);
            var color = !enabled ? theme.TextMuted : selected ? theme.TextPrimary : theme.TextSecondary;
            draw.AddText(segMin + (segMax - segMin - text) / 2f, Paint.Color(color), options[i]);

            if (hovered && reason != null)
                ImGui.SetTooltip($"不能按：{reason}");

            if (clicked && enabled && !selected && !Paint.WasDragged())
                set(i);

            x += width;
        }
    }
}
